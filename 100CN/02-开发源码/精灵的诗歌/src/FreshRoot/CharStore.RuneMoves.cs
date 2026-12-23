#nullable enable
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace FreshRoot;

public sealed partial class CharStore
{
    private static bool InRuneBag(TalismanItem item) => item.Slot switch
    {
        >=0 and <80 => IsTalisman(item.Item),
        >=80 and <=328 => IsRune(item.Item),
        _ => false
    };

    private static bool SameRune(TalismanItem? a,TalismanItem? b) =>
        a==b || a!=null && b!=null && a.Item==b.Item &&
        (a.Sockets??[]).SequenceEqual(b.Sockets??[]);

    // Both list 46 and the three equipped stones can contain equal item IDs
    // with different sockets. A move or sort must conserve each separate copy.
    private static IEnumerable<(uint,string)> StoneCopies(IEnumerable<TalismanItem> items) =>
        items.Select(t=>(t.Item,Convert.ToHexString(t.Sockets??[]))).OrderBy(t=>t.Item).ThenBy(t=>t.Item2);

    private static bool MayWearStone(CharRow row,List<TalismanItem> worn,TalismanItem item)
    {
        var rule=RuneBook.Find(item.Item);
        if(rule==null || rule.Family==0 || !rule.CanWear(row) ||
           item.Sockets is not { Length:3 } || item.Sockets.Any(c=>c is <1 or >5) ||
           item.Sockets.Distinct().Count()!=3)return false;
        // inventory_rune_04, 06, 07. Check worn gear only, never the buff list.
        if(GetEquipment(row).Any(e=>e.EquipSlot is >=11 and <=23 && EquipmentMetadata.Rarity(e.ItemId)==5))
            return false;
        return !worn.Any(t=>t.Slot!=item.Slot && RuneBook.Find(t.Item) is { } other &&
            other.Job==rule.Job && other.Grow==rule.Grow && other.Skill==rule.Skill);
    }

    private static bool MaySetRune(CharRow row,List<TalismanItem> bag,List<TalismanItem> worn,TalismanItem rune)
    {
        var entry=RuneBook.Find(rune.Item);
        if(entry==null || entry.Family!=0 || !entry.CanWear(row))return false;
        int group=(rune.Slot-320)/3;
        var parent=worn.FirstOrDefault(t=>t.Slot==34+group);
        if(parent==null || !MayWearStone(row,worn,parent))return false;
        // 490706211 prohibits the same organization and skill in one stone,
        // even across rarities. Matching the three socket colors activates a
        // bonus; inventory_rune_05 does not require it just to place the rune.
        return !bag.Any(t=>t.Slot!=rune.Slot && t.Slot>=320 && (t.Slot-320)/3==group &&
            RuneBook.Find(t.Item) is { } other && other.Job==entry.Job && other.Grow==entry.Grow &&
            other.Skill==entry.Skill && other.Camp==entry.Camp);
    }

    public CharRow? CommitTalismanMove(CharRow expected,List<TalismanItem> bag,List<TalismanItem> worn)
    {
        var old=GetTalismanItems(expected);
        var equipped=GetWornTalismans(expected);
        static bool Unique(List<TalismanItem> list)=>list.Select(t=>t.Slot).Distinct().Count()==list.Count;
        if(!Unique(old) || !Unique(equipped) || !Unique(bag) || !Unique(worn) ||
           bag.Any(t=>!InRuneBag(t)) || worn.Any(t=>t.Slot is <34 or >36 || !IsTalisman(t.Item)) ||
           !StoneCopies(old.Concat(equipped)).SequenceEqual(StoneCopies(bag.Concat(worn))))return null;
        foreach(var stone in worn)
            if(!SameRune(stone,equipped.FirstOrDefault(t=>t.Slot==stone.Slot)) &&
               !MayWearStone(expected,worn,stone))return null;
        foreach(var rune in bag.Where(t=>t.Slot>=320))
            if((!SameRune(rune,old.FirstOrDefault(t=>t.Slot==rune.Slot)) ||
                !SameRune(equipped.FirstOrDefault(t=>t.Slot==34+(rune.Slot-320)/3),
                          worn.FirstOrDefault(t=>t.Slot==34+(rune.Slot-320)/3))) &&
               !MaySetRune(expected,bag,worn,rune))return null;
        var root=JsonNode.Parse(expected.StateJson)!.AsObject();
        root["talisman_inventory"]=JsonSerializer.SerializeToNode(bag);
        root["worn_talisman"]=JsonSerializer.SerializeToNode(worn);
        return CommitCharacterState(expected,root.ToJsonString());
    }

    internal sealed record StoneMove(CharRow Row,int Destination,uint Item);

    internal StoneMove? SwapStone(CharRow row,bool takingOff,int source,int target,uint sourceCode,uint targetCode)
    {
        var bag=GetTalismanItems(row);
        var worn=GetWornTalismans(row);
        bool automatic=target==ushort.MaxValue;
        if(automatic)target=takingOff ? FirstFreeSlot(bag.Select(t=>t.Slot).ToHashSet(),0,79)
            : FirstFreeSlot(worn.Select(t=>t.Slot).ToHashSet(),34,36);
        int slot=takingOff?target:source,body=takingOff?source:target;
        if(slot is <0 or >79 || body is <34 or >36)return null;
        var incoming=bag.FirstOrDefault(t=>t.Slot==slot);
        var outgoing=worn.FirstOrDefault(t=>t.Slot==body);
        var first=takingOff?outgoing:incoming;
        var second=takingOff?incoming:outgoing;
        if(first==null || first.Item!=sourceCode ||
           (!automatic && (second?.Item??0)!=(targetCode==uint.MaxValue?0:targetCode)))return null;
        if(incoming!=null)bag.Remove(incoming);
        if(outgoing!=null)worn.Remove(outgoing);
        if(incoming!=null)worn.Add(incoming with{ Slot=body });
        if(outgoing!=null)bag.Add(outgoing with{ Slot=slot });
        if(incoming==null)
        {
            // No empty equipped slot may keep active runes. Return all of
            // them or leave the original stone and sockets untouched.
            var used=bag.Select(t=>t.Slot).ToHashSet();
            foreach(var rune in bag.Where(t=>t.Slot>=320 && (t.Slot-320)/3==body-34).ToList())
            {
                int free=FirstFreeSlot(used,80,319);
                if(free<0)return null;
                used.Add(free);
                bag.Remove(rune);
                bag.Add(rune with{ Slot=free });
            }
        }
        var saved=CommitTalismanMove(row,bag,worn);
        return saved==null?null:new(saved,target,first.Item);
    }

    internal StoneMove? SwapRuneSlots(CharRow row,int source,int target,uint? firstCode,uint? secondCode)
    {
        if(source is <0 or >328 || target==source)return null;
        var bag=GetTalismanItems(row);
        var first=bag.FirstOrDefault(t=>t.Slot==source);
        if(first==null || firstCode.HasValue && firstCode.Value!=first.Item)return null;
        bool automatic=target==ushort.MaxValue;
        if(automatic)target=FirstFreeSlot(bag.Select(t=>t.Slot).ToHashSet(),source<80?0:80,source<80?79:319);
        if(target is <0 or >328 || (target<80)!=(source<80))return null;
        var second=bag.FirstOrDefault(t=>t.Slot==target);
        if(!automatic && secondCode.HasValue && (second?.Item??0)!=(secondCode==uint.MaxValue?0:secondCode.Value))return null;
        bag.Remove(first);
        if(second!=null)
        {
            bag.Remove(second);
            bag.Add(second with{ Slot=source });
        }
        bag.Add(first with{ Slot=target });
        var saved=CommitTalismanMove(row,bag,GetWornTalismans(row));
        return saved==null?null:new(saved,target,first.Item);
    }
}
