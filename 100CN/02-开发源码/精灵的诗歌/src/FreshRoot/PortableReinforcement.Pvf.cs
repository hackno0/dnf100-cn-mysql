#nullable enable
using System;
using System.Collections.Generic;
using System.Linq;
using System.Security.Cryptography;
using System.Text.Json.Nodes;

namespace FreshRoot;

internal static class PortableReinforcement
{
    // CN100 etc/upgrade.etc "normal" 24-column rows. Rates are failure
    // numerators on the same 100000 scale used by the amplification table.
    internal sealed record Step(int WeaponFail,int OtherFail,
        int WeaponPenalty,int WeaponLoss,int OtherPenalty,int OtherLoss);
    internal static readonly Step[] Steps =
    [
        new(0,0,1,0,1,0), // +0 to +1
        new(0,0,1,0,1,0), // +1 to +2
        new(0,0,1,0,1,0), // +2 to +3
        new(0,0,1,0,1,0), // +3 to +4
        new(20000,20000,1,0,1,0), // +4 to +5
        new(30000,30000,1,0,1,0), // +5 to +6
        new(40000,40000,1,0,1,0), // +6 to +7
        new(50000,50000,1,0,1,0), // +7 to +8
        new(60000,60000,1,0,1,0), // +8 to +9
        new(70000,70000,1,0,1,0), // +9 to +10
        new(75000,75000,2,3,3,0), // +10 to +11
        new(85000,85000,2,3,3,0), // +11 to +12
        new(86000,86000,3,0,3,0), // +12 to +13
        new(87000,87000,3,0,3,0), // +13 to +14
        new(88000,88000,3,0,3,0), // +14 to +15
        new(89000,89000,3,0,3,0), // +15 to +16
        new(90000,90000,3,0,3,0), // +16 to +17
        new(90000,88000,3,0,3,0), // +17 to +18
        new(90000,90000,3,0,3,0), // +18 to +19
        new(90000,90000,3,0,3,0), // +19 to +20
        new(90000,90000,3,0,3,0), // +20 to +21
        new(90000,90000,3,0,3,0), // +21 to +22
        new(90000,90000,3,0,3,0), // +22 to +23
        new(90000,90000,3,0,3,0), // +23 to +24
        new(90000,90000,3,0,3,0), // +24 to +25
        new(90000,90000,3,0,3,0), // +25 to +26
        new(90000,90000,3,0,3,0), // +26 to +27
        new(90000,90000,3,0,3,0), // +27 to +28
        new(90000,90000,3,0,3,0), // +28 to +29
        new(90000,90000,3,0,3,0), // +29 to +30
        new(90000,90000,3,0,3,0), // +30 to +31
    ];

    internal static bool Machine(long id) => LostLandCN.Machine(id) ||
        id is 490021325 or 490023511 or 490025666 or 490025775 or 490026227 or 490026297 or 490710149 or 490710161 or 490710298 or 490710876 or 490711026;
    internal const long Protection=490711037;
    internal const int Correction=1000;
}

public sealed partial class CharStore
{
    // The two weekly tools come from the Monday cash bags. Re-check the
    // inventory week on the actual equipment action, even if the selection
    // window was open across 06:00. They have no festival dependency.
    internal static bool WeeklyMachineCurrent(CharRow row)
    {
        using var doc=System.Text.Json.JsonDocument.Parse(row.StateJson);
        return !OldMondayBag(doc.RootElement);
    }

    // The result table is shared. The payment paths are intentionally
    // separate, so a stale slot from a tool cannot fall back to gold.
    internal CraftOutcome? PortableUpgrade(CharRow row,byte list,int targetSlot,uint item,
        int toolSlot,int guardSlot) =>
        ReinforceOrdinary(row,list,targetSlot,item,toolSlot,guardSlot,false,false);

    internal CraftOutcome? KiriReinforce(CharRow row,byte list,int targetSlot,uint item,
        int materialSlot,int guardSlot,bool discount) =>
        ReinforceOrdinary(row,list,targetSlot,item,materialSlot,guardSlot,true,discount);

    private CraftOutcome? ReinforceOrdinary(CharRow row,byte list,int targetSlot,uint item,
        int toolSlot,int guardSlot,bool paid,bool discount)
    {
        if (list is not (0 or 3) || guardSlot < -1 ||
            (toolSlot<3 && !(paid && toolSlot==-1)) || !WeaponCraftCN.AllowUpgrade(row,item)) return null;
        var root=JsonNode.Parse(row.StateJson)!.AsObject();
        var bag=GetInventory(row);
        var machine=bag.FirstOrDefault(x=>x.Slot==toolSlot);
        if (!paid)
        {
            if (!PortableReinforcement.Machine(machine.ItemId) ||
                machine.ItemId==490710149 && !MonthlyMachineCurrent(row) ||
                machine.ItemId==490710161 && !WeeklyMachineCurrent(row) ||
                !CraftBagRow(row,root,bag,toolSlot,machine.ItemId)) return null;
        }
        else if (toolSlot>=0 && (machine.ItemId!=KiriUpgrade.ClearCube ||
            machine.Count<=0 || LockedForCraft(root,toolSlot) || bag.Count(x=>x.Slot==toolSlot)!=1))
            return null;
        int part=EquipmentMetadata.WornSlot(item);
        if (part is <11 or 17 or >23 || EquipmentMetadata.Level(item) is <1 or >100 ||
            EquipmentMetadata.Rarity(item) is <0 or >7) return null;
        int key=targetSlot;
        if (list==3)
        {
            if (InternalSlotForActorSlot(targetSlot)!=part || ActorSlotForEquipSlot(part)!=targetSlot)
                return null;
            key=65536+part;
            var worn=GetEquipment(row).Where(x=>x.EquipSlot==part).ToArray();
            if (worn.Length!=1 || worn[0].ItemId!=item || LockedForCraft(root,key)) return null;
        }
        else if (key==toolSlot || !CraftBagRow(row,root,bag,key,item) ||
            !bag.Any(x=>x.Slot==key && x.Count==1)) return null;
        var old=GetCraftState(row).GetValueOrDefault(key) ?? new CraftState(item);
        if (old.Item!=item || old.GrowthUntil!=0 || old.Type!=0 ||
            (uint)old.Upgrade>=PortableReinforcement.Steps.Length ||
            old.Reinforce11 is <0 or >100000 || old.Reinforce12 is <0 or >100000) return null;
        if (!paid && LostLandCN.Machine(machine.ItemId) &&
            !LostLandCN.CanUpgrade(machine.ItemId,row.Level,EquipmentMetadata.Level(item),old.Upgrade)) return null;
        var step=PortableReinforcement.Steps[old.Upgrade];
        bool weapon=part==11;
        int penalty=weapon ? step.WeaponPenalty : step.OtherPenalty;
        int loss=weapon ? step.WeaponLoss : step.OtherLoss;
        int failure=weapon ? step.WeaponFail : step.OtherFail;
        if (guardSlot>=0 && (penalty!=3 || guardSlot==toolSlot || guardSlot==key ||
            !CraftBagRow(row,root,bag,guardSlot,PortableReinforcement.Protection))) return null;
        int gold=0;
        if (paid)
        {
            gold=KiriUpgrade.Price(item,old.Upgrade,discount);
            if (gold<=0 || GetGold(row)<gold) return null;
            int need=KiriUpgrade.Cubes[old.Upgrade];
            int fixedSlot=FixedCubeSlot(KiriUpgrade.ClearCube);
            foreach (var cube in bag.Where(x=>x.ItemId==KiriUpgrade.ClearCube && x.Count>0)
                .OrderBy(x=>x.Slot==toolSlot ? 0 : x.Slot==fixedSlot ? 1 : 2)
                .ThenBy(x=>x.Slot).ToArray())
            {
                if (cube.Slot<3 || LockedForCraft(root,cube.Slot) || bag.Count(x=>x.Slot==cube.Slot)!=1)
                    continue;
                int take=(int)Math.Min(cube.Count,need);
                if (!ConsumeCraft(bag,cube.Slot,cube.ItemId,take)) return null;
                need-=take;
                if (need==0) break;
            }
            if (need!=0) return null;
        }
        else if (!ConsumeCraft(bag,toolSlot,machine.ItemId,1)) return null;
        int to=old.Upgrade+1;
        // CN100 upgrade.etc and amplifyupgrade.etc have matching [disjoint]
        // tables except for the bonus item. Use the local amplification
        // count convention, reserving the ordinary item before the draw.
        List<(int Slot,long ItemId,long Count)>? brokenBag=null;
        var returns=new List<(ushort Slot,uint Item,uint Count)>();
        if (penalty==3 && guardSlot<0)
        {
            int above=Math.Max(0,to-10);
            int quantity=(int)(above*above*rarityWeight(EquipmentMetadata.Rarity(item)));
            if (EquipmentMetadata.Level(item)<40 || quantity<=0 || old.NoDisassembly ||
                old.PrivilegeLease!=0 || PcRoomRental.IsRental(item) || PrivilegeRentals.Contains(item)) return null;
            brokenBag=new(bag);
            if (!PlaceInBag(row,brokenBag,3243,quantity,out var grant)) return null;
            returns.Add(((ushort)grant.Slot,3243,(uint)quantity));
        }
        int c11=old.Reinforce11,c12=old.Reinforce12;
        if (weapon && to==11) failure=Math.Max(0,failure-c11);
        if (weapon && to==12) failure=Math.Max(0,failure-c12);
        failure=MonthlyCraftFailure(row,false,failure);
        bool ok=RandomNumberGenerator.GetInt32(100000)>=failure;
        int nextLevel=old.Upgrade;
        byte result=0;
        if (ok)
        {
            nextLevel=to;
            if (weapon && to==11) c11=0;
            if (weapon && to==12) c12=0;
        }
        else
        {
            if (weapon && to==11) c11=Math.Min(100000,c11+PortableReinforcement.Correction);
            if (weapon && to==12) c12=Math.Min(100000,c12+PortableReinforcement.Correction);
            if (penalty==3)
            {
                if (brokenBag!=null)
                {
                    bag=brokenBag;
                    if (list==0 && bag.RemoveAll(x=>x.Slot==key && x.ItemId==item)!=1) return null;
                }
                else if (!ConsumeCraft(bag,guardSlot,PortableReinforcement.Protection,1)) return null;
                nextLevel=0;
            }
            else if (penalty==2) nextLevel=Math.Max(0,old.Upgrade-loss);
            result=brokenBag!=null ? (byte)3 : penalty==1 ? (byte)1 : (byte)2;
        }
        if (result!=3) returns.Clear();
        var next=old with {Upgrade=nextLevel,Reinforce11=c11,Reinforce12=c12};
        long remaining=toolSlot<0 ? 0 : bag.FirstOrDefault(x=>x.Slot==toolSlot && x.ItemId==machine.ItemId).Count;
        if (ok) TitleBook.Reinforced(row,root,item,old.Upgrade,nextLevel);
        // titlebook_1_specific100: actual destruction during ordinary reinforcement.
        else if (result==3 && EquipmentMetadata.Rarity(item) is 2 or 3 or 4 or 6 or 7)
            TitleBook.Advance(row,root,6589);
        var saved=SaveUpgrade(row,root,bag,key,next,destroyed:result==3,cost:gold,passType:16);
        return saved==null ? null : new(saved,toolSlot,remaining,targetSlot,next,
            checked((byte)old.Upgrade),result,returns);
    }
}

public sealed partial class GameServer
{
    private bool PortableUpgradeReady(GameSession s,long item) =>
        PortableReinforcement.Machine(item) && CurrentPlayer(s) && s.Phase=="Town" &&
        s.Selected is {Level:>=1} row && s.SpecialRunKind==0 && s.SpecialRunPartyId==0 &&
        !IsAnyRaidChannel(s) && SupplyAvailable(s,item) && LostLandCN.WithinLevel(item,row.Level) &&
        (item!=490710161 || CharStore.WeeklyMachineCurrent(row)) &&
        (item!=490710149 || CharStore.MonthlyMachineCurrent(row)) &&
        (item is not (490710149 or 490710161 or 490710298 or 490710876 or 490711026) || PortableCooldownReady(s,item));

    private static bool PortableCooldownReady(GameSession s,long item) =>
        !s.PotionReadyAt.TryGetValue(checked(-(int)item),out long ready) ||
        Environment.TickCount64>=ready;
}
