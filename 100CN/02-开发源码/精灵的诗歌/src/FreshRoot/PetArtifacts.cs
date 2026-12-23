#nullable enable
using System;
using System.Collections.Generic;
using System.Linq;

namespace FreshRoot;

internal static partial class PetArtifacts
{
    internal enum Color { Red, Blue, Green }
    internal sealed record Rule(Color Group, int OwnerLevel, int PetLevel, int Fame,
        int ExperienceRate, int First=0, int Second=0)
    {
        internal bool Allows(CharRow row,PetItem? pet) =>
            row.Level>=OwnerLevel && pet is {Slot:1000,Serial:>0} && pet.Level>=PetLevel &&
            // amy2.cre and pinkbobo.cre explicitly declare empty artifact slots.
            PetProgress.Definition(pet.Item) is {Egg:false, Kind:not (178 or 377)} form &&
            (First==0 || First==form.Kind || Second!=0 && Second==form.Kind);
    }

    // Keep the explicit container-3 destination supplied by C19. No implied
    // position for a color, and no automatic destination for a first equip.
    internal static bool Wire(int slot) => slot is >=27 and <=29;
    internal static bool Worn(int slot) => Wire(slot-1000);
    internal static IEnumerable<Rule> Active(CharRow row,IReadOnlyList<PetItem> pets)
    {
        var pet=pets.SingleOrDefault(p=>p.Slot==1000);
        var seen=new HashSet<Color>();
        foreach (var item in pets.Where(p=>Worn(p.Slot)))
            if (Items.TryGetValue(item.Item,out var rule) && rule.Allows(row,pet) && seen.Add(rule.Group))
                yield return rule;
    }
}

public sealed partial class CharStore
{
    private PetMove? MovePetArtifact(CharRow row,byte src,ushort from,uint srcCode,
        byte dst,ushort to,uint dstCode,uint count)
    {
        if (count>1 || !(src==3 && dst==7 || src==7 && dst==3)) return null;
        var pets=PetInventory.Read(row);
        if (pets.Select(p=>p.Slot).Distinct().Count()!=pets.Count) return null;
        bool equip=dst==3;
        int bag=equip ? from : to;
        if (!equip && bag==ushort.MaxValue)
            bag=FirstFreeSlot(pets.Select(p=>p.Slot).ToHashSet(),160,215);
        if (!PetInventory.IsArtifactSlot(bag)) return null;
        var incoming=pets.SingleOrDefault(p=>p.Slot==bag);
        var added=incoming==null ? null : PetArtifacts.Items.GetValueOrDefault(incoming.Item);
        if (incoming!=null && added==null) return null;
        int wire=equip ? to : from;
        if (wire==ushort.MaxValue && added!=null)
        {
            var previous=pets.FirstOrDefault(p=>PetArtifacts.Worn(p.Slot) &&
                PetArtifacts.Items.GetValueOrDefault(p.Item)?.Group==added.Group);
            if (previous==null) return null;
            wire=previous.Slot-1000;
        }
        if (!PetArtifacts.Wire(wire)) return null;
        int key=1000+wire;
        var worn=pets.SingleOrDefault(p=>p.Slot==key);
        static bool Matches(uint code,PetItem? item) =>
            item is null ? code is 0 or uint.MaxValue : code==item.Item;
        var source=equip ? incoming : worn;
        if (source==null || !Matches(srcCode,source) ||
            to!=ushort.MaxValue && !Matches(dstCode,equip ? worn : incoming)) return null;
        if (added!=null)
        {
            if (!added.Allows(row,pets.SingleOrDefault(p=>p.Slot==1000)) ||
                worn!=null && PetArtifacts.Items.GetValueOrDefault(worn.Item)?.Group!=added.Group ||
                pets.Any(p=>PetArtifacts.Worn(p.Slot) && p.Slot!=key &&
                    PetArtifacts.Items.GetValueOrDefault(p.Item)?.Group==added.Group)) return null;
        }
        pets.RemoveAll(p=>p.Slot==key || p.Slot==bag);
        if (worn!=null) pets.Add(worn with { Slot=bag });
        if (incoming!=null) pets.Add(incoming with { Slot=key });
        var saved=CommitPets(row,pets);
        return saved==null ? null : new PetMove(saved,source.Item,(ushort)(equip?wire:bag));
    }
}
