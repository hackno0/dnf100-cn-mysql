#nullable enable
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace FreshRoot;

public sealed partial class CharStore
{
    internal sealed record CarveResult(CharRow Row,ushort Slot,uint Item,int Ore,int Crystals,int Stones);

    // CN100 select start = 10/10/5. The 100 legendary upgrade price replaces
    // the complete 95 price, including the base stone and optional surcharges.
    internal static (int Level,byte Forge,int Stones) CarveCost(CraftState old,
        bool legendary,bool keepLevel,bool keepForge)
    {
        if (legendary) return (old.Upgrade,old.Forge,0);
        int level=keepLevel ? old.Upgrade : Math.Min(10,old.Upgrade);
        byte forge=keepForge ? old.Forge : (byte)Math.Min(5,(int)old.Forge);
        int stones=1+(level switch { <=10 => 0, 11 => 10, 12 => 13, 13 => 18, _ => 20 })
                    +(forge switch { <=5 => 0, 6 => 10, 7 => 13, _ => 18 });
        return (level,forge,stones);
    }

    internal CarveResult? CarveEquipment(CharRow row,bool upgrade,ushort from,uint material,
        ushort to,uint target,bool keepLevel,bool keepForge,out string reason)
    {
        reason=upgrade ? "请放入本版可升级的超界、普雷或100级传说装备。" :
            "请用95级材料装备向同部位的96至100级装备铭刻。武器须同类型。";
        if (PostgresUp || from is <9 or >64 || material==0 || target==0 || target==material) return null;
        int ore=50,crystals=0;
        bool legendary=false;
        if (upgrade)
        {
            var cost=CarvingCN.Upgrade(material);
            if (to!=ushort.MaxValue || cost.Item!=target || row.Level<100) return null;
            ore=cost.Ore;
            crystals=cost.Crystals;
            legendary=EquipmentMetadata.Level(material)==100;
            to=from;
        }
        else if (from==to || to is <9 or >64 || !CarvingCN.Pair(material,target)) return null;

        int part=EquipmentMetadata.WornSlot(material);
        if (part is <11 or 17 or >23 || part!=EquipmentMetadata.WornSlot(target) ||
            AmalgamationCN.Group(material)!=0 || AmalgamationCN.Group(target)!=0 ||
            RemodelCN.Group(target)!=0 || PcRoomRental.IsRental(target) || PrivilegeRentals.Contains(target))
            return null;
        var initial=JsonNode.Parse(row.StateJson)!.AsObject();
        var original=GetInventory(row);
        reason="装备已移动、锁定或不在普通装备栏，请重新选择。";
        if (!CraftBagRow(row,initial,original,from,material) ||
            (!upgrade && !CraftBagRow(row,initial,original,to,target)) ||
            original.Any(t=>(t.Slot==from || t.Slot==to) && t.Count!=1)) return null;
        var craft=GetCraftState(row);
        var donor=craft.GetValueOrDefault(from) ?? new CraftState(material);
        var receiver=upgrade ? donor : craft.GetValueOrDefault(to) ?? new CraftState(target);
        reason="请检查装备租期、改造、融合、净化和使用限制。";
        if (!CanInherit(donor,material) || donor.Forge>8 ||
            donor.Fusion!=null && (!upgrade || !AmalgamationCN.Match(target,donor.Fusion.Item)) ||
            GetChangeAbility(row).ContainsKey(from) ||
            !upgrade && !CanInherit(receiver,target)) return null;
        if (!upgrade && donor is {Type:0,Value:0,Upgrade:0,Forge:0,EnchantCard:0} &&
            donor.Emblems?.Any(t=>t!=0)!=true)
        {
            reason="材料装备没有可铭刻的强化、增幅、锻造、附魔或徽章。";
            return null;
        }
        var (level,forge,stones)=CarveCost(donor,legendary,keepLevel,keepForge);
        reason=$"本次需要堇青石 ×{ore}"+(crystals==0 ? "" : $"、暗魂水晶 ×{crystals}")+
            (stones==0 ? "" : $"、铭刻之石 ×{stones}")+"。请检查数量和材料锁。";
        var lines=new List<(uint,int,long,long)>();
        if (!PlanLandMaterial(row,10312876,ore,lines) ||
            crystals>0 && !PlanLandMaterial(row,10313058,crystals,lines) ||
            stones>0 && !PlanLandMaterial(row,10313617,stones,lines) ||
            PrepareBagRemoval(row,lines,out var bag) is not {} plan) return null;

        // Carving changes the two instances in place. Do not copy quality, texture,
        // myth abilities, fusion, Black Purgatory rolls or reinforcement blessings.
        // An upgrade instead converts the actual item in the original position.
        reason="装备信息有变化，请重新打开窗口。";
        if (upgrade)
        {
            int index=bag.FindIndex(i=>i.Slot==from && i.ItemId==material && i.Count==1);
            if (index<0) return null;
            bag[index]=(from,target,1);
        }
        else
        {
            craft[from]=donor with { Type=0,Value=0,Upgrade=0,Forge=0,EnchantCard=0,EnchantStage=0,
                Emblems=null,Inherited=false };
        }
        craft[to]=receiver with { Item=target,Type=donor.Type,Value=donor.Value,Upgrade=level,Forge=forge,
            Emblems=donor.Emblems,EnchantCard=donor.EnchantCard,EnchantStage=donor.EnchantStage,
            Reinforce11=upgrade ? donor.Reinforce11 : 0,Reinforce12=upgrade ? donor.Reinforce12 : 0,
            Inherited=!upgrade || donor.Inherited };
        // Change only the named fields on the two participating instances.
        // Re-serializing the complete craft dictionary drops fields unknown
        // to CraftState, including metadata on unrelated equipment.
        if ((plan["equipment_craft"]??=new JsonObject()) is not JsonObject records) return null;
        bool UpdateCarvingRecord(int slot)
        {
            string key=slot.ToString();
            var next=JsonSerializer.SerializeToNode(craft[slot])!.AsObject();
            if (records[key] is not JsonObject existing)
            {
                if (records.ContainsKey(key)) return false;
                records[key]=next;
                return true;
            }
            foreach (string field in new[]{nameof(CraftState.Item),nameof(CraftState.Type),nameof(CraftState.Value),
                nameof(CraftState.Upgrade),nameof(CraftState.Forge),nameof(CraftState.Emblems),
                nameof(CraftState.EnchantCard),nameof(CraftState.EnchantStage),nameof(CraftState.Reinforce11),
                nameof(CraftState.Reinforce12),nameof(CraftState.Inherited)})
            {
                existing.Remove(field);
                if (next[field] is {} value) existing[field]=value.DeepClone();
            }
            return true;
        }
        if ((!upgrade && !UpdateCarvingRecord(from)) || !UpdateCarvingRecord(to)) return null;
        string state=WithInventory(plan.ToJsonString(),bag);
        if (upgrade)
        {
            int max=RepairCatalog.MaxDurability((int)target);
            if (max>0 && GetDurability(row).TryGetValue(from,out int current) && current>max)
                state=WithDurability(state,from,max);
            if (SkillSwitchCN.Has(row))
            {
                var data=SkillSwitchCN.Read(row);
                if (data==null || data.Parts.Any(p=>p.List==0 && p.Slot==from && p.Item!=material)) return null;
                if (data.Parts.Any(p=>p.List==0 && p.Slot==from))
                {
                    var parts=data.Parts.Select(p=>p.List==0 && p.Slot==from ? p with {Item=target} : p).ToArray();
                    state=SkillSwitchCN.Write(state,data with {Parts=parts});
                }
            }
        }
        var check=row with {StateJson=state};
        var read=GetCraftState(check);
        if (!GetInventory(check).OrderBy(i=>i.Slot).SequenceEqual(bag.OrderBy(i=>i.Slot)) ||
            !read.TryGetValue(to,out var done) || done.Item!=target || done.Upgrade!=level || done.Forge!=forge ||
            done.EnchantCard!=donor.EnchantCard || done.Myth!=receiver.Myth ||
            (!upgrade && read.GetValueOrDefault(from)?.Item!=material)) return null;
        var saved=CommitCharacterState(row,state);
        return saved==null ? null : new(saved,to,target,ore,crystals,stones);
    }
}
