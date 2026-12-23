#nullable enable
using System;
using System.Collections.Generic;
using System.Linq;
using System.Security.Cryptography;
using System.Text.Json.Nodes;

namespace FreshRoot;

internal static partial class RemodelCN
{
    // CN100 upgrade_remodel.etc describes the failure roll and the
    // conditional outcome weights separately, both on the 100000 scale.
    internal readonly record struct Step(int Fail,int Required,int Break,int Drop,int Stay);
    internal static bool CanRemodel(long item) => item!=400340428 && Group(item)!=0;
    internal static int FameRank(int n) => (uint)n<FameLevels.Length ? FameLevels[n] : 0;
    internal static Step Rule(int from) => (uint)from<Limit
        ? Steps[Math.Min(Steps.Length-1,from)] : throw new ArgumentOutOfRangeException(nameof(from));

    internal static int Price(long item,int from)
    {
        if (!CanRemodel(item) || (uint)from>=Limit ||
            EquipmentMetadata.Level(item)!=100 || EquipmentMetadata.Rarity(item)!=4) return 0;
        int slot=EquipmentMetadata.WornSlot(item);
        if (slot is <11 or 17 or >23) return 0;
        // Every eligible slot has the same 1.2 weight. Round after each
        // multiplication just as the CN100 client does for the Kiri quote.
        static int Round(float value) => (int)(value+0.5f);
        return Round(Round(Round(73875*1.2f)*8f)*Fees[Math.Min(Fees.Length-1,from)]);
    }

    internal static (byte Code,int Level) Resolve(int from,int roll,int onFailure)
    {
        var row=Rule(from);
        if ((uint)roll>=100000 || (uint)onFailure>=100000)
            throw new ArgumentOutOfRangeException();
        if (roll>=row.Fail) return (0,from+1);
        if (onFailure<row.Break) return (3,0);
        if (onFailure<row.Break+row.Drop) return (2,from-1);
        return (1,from);
    }
}

public sealed partial class CharStore
{
    // Keep the upgrade field on the real item. The client uses its item group
    // to display that byte as a remodel level, independent of ordinary tickets.
    internal CraftOutcome? RemodelProduct(CharRow row,byte list,ushort slot,uint item,ushort material,out string reason)
    {
        reason="请选择背包或身上可改造的智慧的产物、堕落的遗影。";
        if (PostgresUp || list is not (0 or 3) ||
            !RemodelCN.CanRemodel(item) || PcRoomRental.IsRental(item) || PrivilegeRentals.Contains(item))
            return null;
        var root=JsonNode.Parse(row.StateJson)!.AsObject();
        var bag=GetInventory(row);
        int key=slot, part=EquipmentMetadata.WornSlot(item);
        reason="请检查装备栏位和锁定状态。";
        if (list==3)
        {
            if (InternalSlotForActorSlot(slot)!=part || ActorSlotForEquipSlot(part)!=slot) return null;
            key=65536+part;
            var gear=GetEquipment(row).Where(x=>x.EquipSlot==part).ToArray();
            if (gear.Length!=1 || gear[0].ItemId!=item || LockedForCraft(root,key)) return null;
        }
        else if (slot is <9 or >64 || slot==material || !CraftBagRow(row,root,bag,slot,item) ||
                 !bag.Any(i=>i.Slot==slot && i.Count==1)) return null;
        var state=GetCraftState(row).GetValueOrDefault(key) ?? new CraftState(item);
        if (state.Item!=item || state.Type!=0 || state.Forge!=0 || state.PrivilegeLease!=0 ||
            state.Value!=0 || state.GrowthUntil!=0 || state.PurifiedSoul ||
            (uint)state.Upgrade>=RemodelCN.Limit) return null;
        reason="请先分离融合装备，避免损失融合件。";
        if (state.Fusion!=null) return null;
        int level=state.Upgrade;
        var rule=RemodelCN.Rule(level);
        int price=RemodelCN.Price(item,level);
        reason=$"本次改造需要远古智慧的残骸 {rule.Required} 个、金币 {price:N0}。请确认材料栏位、数量和锁定状态。";
        if (price<=0 || GetGold(row)<price || !CraftBagRow(row,root,bag,material,RemodelCN.Remains) ||
            !ConsumeCraft(bag,material,RemodelCN.Remains,rule.Required)) return null;
        long left=bag.FirstOrDefault(i=>i.ItemId==RemodelCN.Remains && i.Slot==material).Count;
        if (left<0 || left>uint.MaxValue) return null;

        List<(int Slot,long ItemId,long Count)>? broken=null;
        var returns=new List<(ushort Slot,uint Item,uint Count)>();
        if (rule.Break>0)
        {
            // Prepare the break branch before drawing, so a full bag cannot
            // discard a loss. A break may use the same stack as the payment.
            reason="此阶段失败可能破碎，请先取消该件的登记并留出返还材料的空间。";
            var support=SkillSwitchCN.Read(row);
            if (state.NoDisassembly || support==null ||
                support.Parts.Any(i=>i.List==list && i.Slot==slot)) return null;
            broken=new(bag);
            if (list==0 && broken.RemoveAll(x=>x.Slot==slot && x.ItemId==item)!=1) return null;
            if (!PlaceInBag(row,broken,RemodelCN.Remains,RemodelCN.BreakBonus,out var grant) ||
                LockedForCraft(root,grant.Slot)) return null;
            returns.Add(((ushort)grant.Slot,RemodelCN.Remains,RemodelCN.BreakBonus));
        }
        var (result,rank)=RemodelCN.Resolve(level,RandomNumberGenerator.GetInt32(100000),
            RandomNumberGenerator.GetInt32(100000));
        if (result==3) bag=broken!;
        else returns.Clear();
        var after=state with {Upgrade=rank};
        reason="装备或余额有变化，请重新打开改造窗口。";
        var updated=SaveUpgrade(row,root,bag,key,after,destroyed:result==3,cost:price);
        return updated==null ? null : new(updated,material,left,slot,after,(byte)level,result,returns);
    }
}
