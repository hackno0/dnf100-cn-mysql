#nullable enable
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json.Nodes;

namespace FreshRoot;

public sealed partial class CharStore
{
    internal sealed record FusionResult(CharRow Row,ushort Slot,uint Item,ushort Other,uint Material,int Group);

    private static bool MarkWornBinding(JsonObject root,int key,uint item)
    {
        if ((root["equipment_craft"]??=new JsonObject()) is not JsonObject all) return false;
        if ((all[key.ToString()]??=new JsonObject { [nameof(CraftState.Item)]=(long)item }) is not JsonObject gear ||
            gear[nameof(CraftState.Item)]?.ToString()!=item.ToString()) return false;
        gear[nameof(CraftState.BoundByWear)]=true;
        return true;
    }

    private static bool FusionCandidate(CharRow row,int slot,long item,CraftState state)
    {
        return item==state.Item && state.Fusion==null && state.GrowthUntil==0 && state.PrivilegeLease==0 &&
            !PcRoomRental.IsRental(item) && !PrivilegeRentals.Contains(item) &&
            (!AmalgamationCN.NeedsBinding(item) || state.BoundByWear || GetUnsealed(row).ContainsKey(slot));
    }

    // Source and host must both be in the unlocked, ordinary backpack. The new
    // host state, removed material and both costs are committed in a single write.
    internal FusionResult? CombineEquipment(CharRow row,ushort slot,uint item,ushort other,uint material,
        bool ozma,out string reason)
    {
        reason="请检查装备部位、材质、封装状态和背包位置。";
        int group=AmalgamationCN.Group(material);
        if (PostgresUp || slot==other || slot is <9 or >64 || ozma!=(group==4) ||
            !AmalgamationCN.Match(item,material)) return null;
        var root=JsonNode.Parse(row.StateJson)!.AsObject();
        var bag=GetInventory(row);
        var craft=GetCraftState(row);
        var host=craft.GetValueOrDefault(slot) ?? new CraftState(item);
        if (!CraftBagRow(row,root,bag,slot,item) || !CraftBagRow(row,root,bag,other,material) ||
            !bag.Any(i=>i.Slot==slot && i.Count==1) || !FusionCandidate(row,slot,item,host) ||
            !string.IsNullOrEmpty(host.Myth) && host.Myth!="0000000000") return null;
        FusionPart link;
        if (group is 1 or 3)
        {
            if (CategoryRange(material).Start!=121 || craft.ContainsKey(other)) return null;
            link=new(material,null,null,null,AmalgamationCN.Roll(group));
        }
        else
        {
            var original=craft.GetValueOrDefault(other);
            if (other is <9 or >64 || !bag.Any(i=>i.Slot==other && i.Count==1) ||
                GetChangeAbility(row).ContainsKey(other) ||
                !FusionCandidate(row,other,material,original ?? new CraftState(material))) return null;
            string? opt=original?.Myth;
            if (group==4 && string.IsNullOrEmpty(opt)) opt=EpicChoiceCN.OzmaOption(material,false);
            if (group==4 && string.IsNullOrEmpty(opt)) return null;
            if (group==4 && original?.Myth!=opt) original=(original ?? new CraftState(material)) with { Myth=opt! };
            int? durability=GetDurability(row).TryGetValue(other,out int d) ? d : null;
            link=new(material,original,durability,root["unsealed"]?[other.ToString()]?.ToJsonString(),
                string.IsNullOrEmpty(opt)?"0000000000":opt);
        }
        if (!AmalgamationCN.Valid(link)) return null;
        reason="融合需要50个堇青石和10个灵魂之源，请检查材料和道具锁。";
        var lines=new List<(uint,int,long,long)> { (0,other,material,1) };
        if (!PlanLandMaterial(row,10312876,50,lines) || !PlanLandMaterial(row,10309021,10,lines) ||
            PrepareBagRemoval(row,lines,out bag) is not {} plan) return null;
        craft.Remove(other);
        craft[slot]=host with { Fusion=link };
        string state=WithCraftState(WithInventory(plan.ToJsonString(),bag),craft);
        var check=row with { StateJson=state };
        if (GetCraftState(check).GetValueOrDefault(slot)?.Fusion?.Item!=material ||
            !GetInventory(check).OrderBy(i=>i.Slot).SequenceEqual(bag.OrderBy(i=>i.Slot))) return null;
        var saved=CommitCharacterState(row,state);
        return saved==null ? null : new(saved,slot,item,other,material,group);
    }

    internal FusionResult? SplitEquipment(CharRow row,ushort slot,uint item,bool ozma,out string reason)
    {
        reason="请确认装备已融合，位置未变且未锁定，并选择对应的融合分离窗口。";
        var root=JsonNode.Parse(row.StateJson)!.AsObject();
        var bag=GetInventory(row);
        var craft=GetCraftState(row);
        if (PostgresUp || slot is <9 or >64 || !CraftBagRow(row,root,bag,slot,item) ||
            !bag.Any(i=>i.Slot==slot && i.Count==1) ||
            !craft.TryGetValue(slot,out var host) || host.Item!=item || host.Fusion is not {} link ||
            !AmalgamationCN.Valid(link) || !AmalgamationCN.Match(item,link.Item)) return null;
        int group=AmalgamationCN.Group(link.Item);
        if (ozma!=(group==4))return null;
        bool gear=group is 2 or 4;
        reason=gear?"请先在装备栏预留一个未锁定的空格。":"请检查材料栏剩余空间和道具锁。";
        if (!PlaceInBag(row,bag,link.Item,1,out var place,gear:gear) || LockedForCraft(root,place.Slot) ||
            gear && (!place.IsNew || place.Slot is <9 or >64 || craft.ContainsKey(place.Slot)) ||
            WriteReceivedItems(row,row.StateJson,bag) is not {} state) return null;
        craft[slot]=host with { Fusion=null };
        if (gear)
        {
            if (link.Source!=null) craft.Add(place.Slot,link.Source);
            if (link.Durability is int d) state=WithDurability(state,place.Slot,d);
            if (link.Unsealed is string seal)
            {
                var parsed=JsonNode.Parse(state)!.AsObject();
                (parsed["unsealed"]??=new JsonObject())[place.Slot.ToString()]=JsonNode.Parse(seal);
                state=parsed.ToJsonString();
            }
        }
        state=WithCraftState(state,craft);
        var check=row with {StateJson=state};
        if (GetCraftState(check).GetValueOrDefault(slot)?.Fusion!=null ||
            !GetInventory(check).OrderBy(i=>i.Slot).SequenceEqual(bag.OrderBy(i=>i.Slot)))return null;
        var saved=CommitCharacterState(row,state);
        return saved==null ? null : new(saved,slot,item,(ushort)place.Slot,link.Item,group);
    }

    internal FusionResult? RerollResidue(CharRow row,ushort slot,byte useBox,ushort pay,out string reason)
    {
        reason="请确认残香武器和选中的材料格。每次需要8个紫英花瓣或1个装备品级调整箱。";
        if (PostgresUp || slot is <9 or >64 || useBox>1 || pay==slot) return null;
        var root=JsonNode.Parse(row.StateJson)!.AsObject();
        var bag=GetInventory(row);
        var craft=GetCraftState(row);
        var payment=bag.FirstOrDefault(i=>i.Slot==pay);
        if ((useBox==1 ? payment.ItemId is not (15 or 897) : payment.ItemId!=10316031) ||
            !CraftBagRow(row,root,bag,pay,payment.ItemId) ||
            !craft.TryGetValue(slot,out var host) || host.Fusion is not {} link ||
            !AmalgamationCN.Valid(link) || !AmalgamationCN.Match(host.Item,link.Item) ||
            !CraftBagRow(row,root,bag,slot,host.Item) || !bag.Any(i=>i.Slot==slot && i.Count==1)) return null;
        int group=AmalgamationCN.Group(link.Item);
        if (group is not (1 or 3) || PrepareBagRemoval(row,[(0u,pay,payment.ItemId,useBox==1?1L:8L)],out bag) is not {} plan)
            return null;
        craft[slot]=host with { Fusion=link with { Options=AmalgamationCN.Roll(group) } };
        string state=WithCraftState(WithInventory(plan.ToJsonString(),bag),craft);
        var saved=CommitCharacterState(row,state);
        return saved==null ? null : new(saved,slot,(uint)host.Item,pay,link.Item,group);
    }
}
