#nullable enable
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace FreshRoot;

// Store references only. CN100 equips missing parts from the actual actor
// when the player casts the selected skill. Never copy or create gear here.
internal static partial class SkillSwitchCN
{
    internal const string Key="skill_switch_cn";
    internal sealed record Part(byte Target,byte List,ushort Slot,long Item,long Mark=0,int Period=0,int Ability=0);
    internal sealed record Loadout(ushort Skill,Part[] Parts);
    internal static readonly Loadout Empty=new(0,[]);
    internal static bool Has(CharRow? row)=>row!=null && row.StateJson.Contains("\""+Key+"\"",StringComparison.Ordinal);
    // 11 avatar parts, 13 equipment parts and one pet. A full list
    // written by SetSwitch must also be readable after the next login.
    internal static Loadout? Read(CharRow row)
    {
        if (!Has(row)) return Empty;
        try
        {
            using var doc=JsonDocument.Parse(row.StateJson);
            if (!doc.RootElement.TryGetProperty(Key,out var v)) return Empty;
            var data=v.Deserialize<Loadout>();
            if (data?.Parts==null || data.Parts.Length>25 ||
                data.Parts.Any(p=>p==null || p.Item<=0 || p.Item>=uint.MaxValue) ||
                data.Parts.Select(p=>p.Target).Distinct().Count()!=data.Parts.Length) return null;
            return data;
        }
        catch(JsonException){return null;}
    }

    internal static string Write(string state,Loadout next)
    {
        var root=JsonNode.Parse(state)!.AsObject();
        if (next is {Skill:0,Parts.Length:0}) root.Remove(Key);
        else root[Key]=JsonSerializer.SerializeToNode(next);
        return root.ToJsonString();
    }

    // Carry both sides of the confirmed swap, including identical templates.
    // Old stacked avatar rows can send the outgoing item to a third slot.
    internal static string Move(string state,byte from,int first,byte to,int second,int returned=-1)
    {
        if (!state.Contains("\""+Key+"\"",StringComparison.Ordinal)) return state;
        var root=JsonNode.Parse(state)!.AsObject();
        Loadout? data;
        try {data=root[Key]?.Deserialize<Loadout>();}
        catch(JsonException){return state;}
        if (data?.Parts==null || data.Parts.Any(v=>v==null)) return state;
        for(int i=0;i<data.Parts.Length;i++)
        {
            var p=data.Parts[i];
            if (p.List==from && p.Slot==first)
                data.Parts[i]=p with {List=to,Slot=checked((ushort)second)};
            else if (p.List==to && p.Slot==second)
                data.Parts[i]=p with {List=from,Slot=checked((ushort)(returned<0 ? first : returned))};
        }
        root[Key]=JsonSerializer.SerializeToNode(data);
        return root.ToJsonString();
    }
}

public sealed partial class CharStore
{
    private static bool SwitchSkillKnown(CharRow row,ushort id)
    {
        if(id==0) return true;
        int branch=GetGrowType(row)&15;
        return SkillSwitchCN.Supports(row.Job,branch,id) &&
            GetSkills(row).TryGetValue(id,out var level) && level.Level>0;
    }

    private SkillSwitchCN.Part? SwitchPart(CharRow row,byte target,byte list,ushort slot)
    {
        if (list==3 && target!=slot) return null;
        if (target is >=12 and <=23 or 25)
        {
            int equip=InternalSlotForActorSlot(target);
            if (equip is <11 or >23) return null;
            long item;
            if (list==0)
            {
                var cell=GetInventory(row).FirstOrDefault(i=>i.Slot==slot);
                if (cell.ItemId<=0 || cell.Count!=1 || !AllowedBagPosition(row,cell.ItemId,slot)) return null;
                item=cell.ItemId;
            }
            else if (list==3)
                item=GetEquipment(row).FirstOrDefault(i=>i.EquipSlot==equip).ItemId;
            else return null;
            if (item<=0 || WornSlotForEquipment(item)!=equip || !CanPutOn(row,item,equip)) return null;
            return new(target,list,slot,item);
        }

        if (target<=10)
        {
            (long Item,int Period,long Start,int Ability) value;
            if (list==1)
            {
                if (slot>LastAvatarSlot(row)) return null;
                var a=GetAvatarInventory(row).FirstOrDefault(i=>i.Slot==slot);
                if (a.Count!=1) return null;
                value=(a.ItemId,a.Period,a.PurchasedAt,a.Ability);
            }
            else if(list==3)
            {
                var a=GetWornAvatars(row).FirstOrDefault(i=>i.Slot==target);
                if (!GetEquipment(row).Any(i=>i.EquipSlot==target && i.ItemId==a.ItemId)) return null;
                value=(a.ItemId,a.Period,a.PurchasedAt,a.Ability);
            }
            else return null;
            if (value.Item<=0 || AvatarWornSlot(value.Item)!=target ||
                !AvatarOptionRules.CanWear(row,value.Item,value.Ability) ||
                Packets.AvatarExpiry(value.Period,value.Start,DateTimeOffset.UtcNow.ToUnixTimeSeconds()).AvatarValue==uint.MaxValue)
                return null;
            return new(target,list,slot,value.Item,value.Start,value.Period,value.Ability);
        }

        if (target==26 && (list==3 || list==7 && slot<160))
        {
            var pet=PetInventory.Read(row).FirstOrDefault(i=>i.Slot==(list==3 ? 1000 : slot));
            if (pet==null || pet.Serial==0 || pet.Item==0 || PetProgress.Definition(pet.Item) is { Egg:true }) return null;
            return new(target,list,slot,pet.Item,pet.Serial);
        }
        return null;
    }

    // Use live item locations when projecting the native UI. A skill reset
    // temporarily disables that skill and never learns one on the user's behalf.
    internal SkillSwitchCN.Loadout ActiveSwitch(CharRow row)
    {
        var data=SkillSwitchCN.Read(row);
        if(data==null) return SkillSwitchCN.Empty;
        ushort skill=SwitchSkillKnown(row,data.Skill) ? data.Skill : (ushort)0;
        return new(skill,data.Parts.Where(p=>SwitchPart(row,p.Target,p.List,p.Slot)==p)
            .OrderBy(p=>p.Target).ToArray());
    }

    private static string DropMissingSwitchItems(CharRow before,string state)
    {
        if (!SkillSwitchCN.Has(before) || !state.Contains("\"skill_switch_cn\"",StringComparison.Ordinal)) return state;
        var next=before with {StateJson=state};
        var data=SkillSwitchCN.Read(next);
        if (data==null || data.Parts.Length==0) return state;
        var bag=GetInventory(next);
        var equip=GetEquipment(next);
        var outfits=GetAvatarInventory(next);
        var worn=GetWornAvatars(next);
        var pets=PetInventory.Read(next);
        bool Present(SkillSwitchCN.Part p) => p.List switch
        {
            0=>bag.Any(x=>x.Slot==p.Slot && x.ItemId==p.Item && x.Count==1),
            1=>outfits.Any(x=>x.Slot==p.Slot && x.ItemId==p.Item && x.PurchasedAt==p.Mark &&
                x.Period==p.Period && x.Ability==p.Ability && x.Count==1),
            3 when p.Target<=10=>worn.Any(x=>x.Slot==p.Slot && x.ItemId==p.Item &&
                x.PurchasedAt==p.Mark && x.Period==p.Period && x.Ability==p.Ability),
            3 when p.Target!=26=>equip.Any(x=>x.EquipSlot==InternalSlotForActorSlot(p.Slot) && x.ItemId==p.Item),
            7 or 3=>pets.Any(x=>x.Slot==(p.List==3 ? 1000 : p.Slot) && x.Serial==p.Mark && x.Item==p.Item),
            _=>false
        };
        var kept=data.Parts.Where(Present).ToArray();
        return kept.Length==data.Parts.Length ? state : SkillSwitchCN.Write(state,data with {Parts=kept});
    }

    internal CharRow? SetSwitch(CharRow row,ushort skill,byte target,byte list,ushort slot,out string error)
    {
        error="请选择已学习的本职业强化技能。";
        if (!SwitchSkillKnown(row,skill)) return null;
        error="强化登记数据不可用，已保留原设置。";
        if (SkillSwitchCN.Read(row)==null) return null;
        var old=ActiveSwitch(row);
        bool remove=list==49 && slot==ushort.MaxValue;
        var parts=old.Parts.ToList();
        if (target==38)
        {
            if (!remove) return null;
        }
        else
        {
            if (!(target<=10 || target is >=12 and <=23 or 25 or 26)) return null;
            if (remove) parts.RemoveAll(p=>p.Target==target);
            else
            {
                error="请先选择强化技能，再登记对应部位的可用装备、装扮或宠物。";
                if (skill==0 || old.Skill!=skill || SwitchPart(row,target,list,slot) is not {} part) return null;
                parts.RemoveAll(p=>p.Target==target);
                parts.Add(part);
            }
        }
        var next=new SkillSwitchCN.Loadout(skill,parts.OrderBy(p=>p.Target).ToArray());
        if (old.Skill==next.Skill && old.Parts.SequenceEqual(next.Parts) &&
            SkillSwitchCN.Read(row)?.Skill==skill) return row;
        error="物品或角色状态已变化，请重新打开强化窗口。";
        return CommitCharacterState(row,SkillSwitchCN.Write(row.StateJson,next));
    }
}
