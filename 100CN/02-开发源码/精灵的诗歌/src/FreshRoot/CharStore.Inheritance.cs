#nullable enable annotations
using System;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Collections.Generic;

namespace FreshRoot;

public sealed partial class CharStore
{
    private static readonly string[] InheritedFields =
    [
        nameof(CraftState.Type), nameof(CraftState.Value), nameof(CraftState.Upgrade),
        nameof(CraftState.Forge), nameof(CraftState.EnchantCard), nameof(CraftState.EnchantStage),
        nameof(CraftState.Emblems), nameof(CraftState.Reinforce11), nameof(CraftState.Reinforce12)
    ];

    private static bool CanInherit(CraftState state,long item) =>
        state.Item==item && RemodelCN.Group(item)==0 && state.Type is >=0 and <=4 && state.Upgrade is >=0 and <=31 &&
        state.GrowthUntil==0 && state.PrivilegeLease==0 && !state.PurifiedSoul &&
        !state.NoDisassembly && !state.NoEpicExchange && state.Emblems is not { Length: >2 } &&
        (state.Fusion==null || AmalgamationCN.Valid(state.Fusion) &&
            AmalgamationCN.Match(item,state.Fusion.Item)) &&
        (state.EnchantStage==0 || state.EnchantCard!=0) &&
        !PcRoomRental.IsRental(item) && !PrivilegeRentals.Contains(item);

    internal CharRow? InheritEquipment(CharRow row, int from, uint material, int to, uint receiver,
        int payment, long device, out string reason)
    {
        reason="请放入两件同部位的100级神器以上装备，武器要同类型。限期、改造和特殊装备暂不支持。";
        if (PostgresUp || from==to || !EquipmentInheritance.SamePart(material,receiver)) return null;
        var root=JsonNode.Parse(row.StateJson)!.AsObject();
        var bag=GetInventory(row);
        reason="装备位置已变化或被锁定，请重新选择。";
        if (!CraftBagRow(row,root,bag,from,material) || !CraftBagRow(row,root,bag,to,receiver) ||
            bag.Any(x=>(x.Slot==from || x.Slot==to) && x.Count!=1)) return null;

        var states=GetCraftState(row);
        reason="材料装备没有可继承的打造属性。";
        if (!states.TryGetValue(from,out var original) ||
            (original.Type==0 && original.Upgrade==0 && original.Forge==0 && original.EnchantCard==0 &&
             original.Emblems is not { Length: >0 } && original.Reinforce11==0 && original.Reinforce12==0)) return null;
        var receiving=states.GetValueOrDefault(to) ?? new CraftState(receiver);
        reason="请检查装备是否处于租赁、异界气息未净化或其他受限状态。";
        if (!CanInherit(original,material) || !CanInherit(receiving,receiver)) return null;

        if (device!=0)
        {
            reason="找不到所选的继承装置，请检查背包位置和道具锁。";
            if (!EquipmentInheritance.Device(device) || !CraftBagRow(row,root,bag,payment,device) ||
                !ConsumeCraft(bag,payment,device,1) ||
                (!bag.Any(i=>i.Slot==payment) && !ClearBagPosition(root,row,payment,false))) return null;
        }
        else
        {
            reason="在诺顿处继承需要50个未锁定的堇青石。";
            if (payment!=-1) return null;
            int due=EquipmentInheritance.Price;
            foreach (var i in bag.Where(i=>i.ItemId==EquipmentInheritance.Ore).OrderBy(i=>i.Slot).ToArray())
            {
                if (!CraftBagRow(row,root,bag,i.Slot,i.ItemId)) continue;
                int take=(int)Math.Min(i.Count,due);
                if (!ConsumeCraft(bag,i.Slot,i.ItemId,take) ||
                    (take==i.Count && !ClearBagPosition(root,row,i.Slot,false))) return null;
                due-=take;
                if (due==0) break;
            }
            if (due!=0) return null;
        }

        // Transfer just the attributes named by inherit_text_4. Each piece
        // keeps its own quality, myth options, conversions, durability,
        // fusion and Black Purgatory options. Same-ID rings still occupy
        // two independent bag positions.
        reason="装备记录已变化，请重新打开继承窗口。";
        if (root["equipment_craft"] is not JsonObject records ||
            records[from.ToString()] is not JsonObject source) return null;
        var target=records[to.ToString()] as JsonObject;
        if (target==null)
        {
            if (records.ContainsKey(to.ToString())) return null;
            target=JsonSerializer.SerializeToNode(receiving)!.AsObject();
            records[to.ToString()]=target;
        }
        foreach (string field in InheritedFields)
        {
            target.Remove(field);
            if (source[field] is {} value) target[field]=value.DeepClone();
            source.Remove(field);
        }
        source.Remove(nameof(CraftState.Inherited));
        target[nameof(CraftState.Inherited)]=true;
        // A repeated command cannot consume again. Its source is already
        // empty, or the stored character no longer matches this snapshot.
        var next=WithInventory(root.ToJsonString(),bag);
        return CommitCharacterState(row,next);
    }
}
