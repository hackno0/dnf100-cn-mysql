#nullable enable
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json.Nodes;

namespace FreshRoot;

internal static partial class PetProgress
{
    internal sealed record Form(int Kind, bool Egg, byte Start, byte Max, uint Output, int At, bool Quest);
    internal sealed record Step(int Kind, int Level, int Next, int Dungeon = 0, int Material = 0, int Amount = 0);
    internal static readonly Dictionary<uint,Step> Steps = new()
    {
        [2102] = new(2,32,3,153),
        [2104] = new(5,36,6,42),
        [2105] = new(7,15,8,7),
        [2108] = new(10,35,11,153),
        [2109] = new(13,35,0),
        [2110] = new(13,35,0),
        [2111] = new(13,35,14,21),
        [2112] = new(23,30,24,Material:1065,Amount:5),
        [20624] = new(151,10,152,Material:2749454,Amount:100),
        [20625] = new(152,15,154,Material:2749454,Amount:70),
        [20626] = new(152,15,156,Material:2749454,Amount:70),
        [20627] = new(152,15,153,Material:2749454,Amount:40),
        [20628] = new(152,15,155,Material:2749454,Amount:40)
    };
    private static readonly Dictionary<uint,Form> Forms = Load();
    private static Dictionary<uint,Form> Load()
    {
        var map = new Dictionary<uint,Form>();
        var data = Source;
        for (int i=0;i<data.Length;i+=8)
            map[(uint)data[i]] = new(data[i+1],data[i+2]!=0,(byte)data[i+3],(byte)data[i+4],
                (uint)data[i+5],data[i+6],data[i+7]!=0);
        ResolveNativeEggs(map);
        foreach(var (item,pet) in ModCatalog.Data.Pets)
            map.TryAdd(item,new(pet.Species,false,pet.Start,pet.Max,0,0,false));
        return map;
    }

    internal static bool Known(long item) => item is > 0 and <= uint.MaxValue && Forms.ContainsKey((uint)item);
    internal static Form? Definition(uint item) => Forms.GetValueOrDefault(item);
    private static uint Floor(int level) => level <= 1 ? 0 : Thresholds[Math.Min(level-2,Thresholds.Length-1)];
    internal static PetItem New(int slot,uint item,uint serial)
    {
        int level = Definition(item) is {Egg:false, Max:>0} f ? f.Start : 1;
        return new PetItem(slot,item,serial,Level:(byte)level,Exp:Floor(level));
    }

    internal static PetItem? Equipped(CharRow? row)
    {
        if (row == null || !row.StateJson.Contains("\"pet_inventory\"",StringComparison.Ordinal)) return null;
        var pet = PetInventory.Read(row).SingleOrDefault(p => p.Slot == 1000);
        return pet != null && Definition(pet.Item) is { Egg:true } ? null : pet;
    }

    internal static bool Eligible(CharRow row, uint id)
    {
        if (!Steps.TryGetValue(id,out var step) || Equipped(row) is not {Serial:>0} pet ||
            Definition(pet.Item) is not {Egg:false, Quest:true} form ||
            form.Kind != step.Kind || pet.Level < step.Level) return false;
        // A second pet with the same template cannot inherit this pet's clears.
        uint serial = JsonNode.Parse(row.StateJson)?["pet_quest_serial"]?[id.ToString()]?.GetValue<uint>() ?? 0;
        return serial == 0 || serial == pet.Serial;
    }

    internal static bool Bind(CharRow row,uint id,JsonObject root)
    {
        if (!Eligible(row,id) || Equipped(row) is not { } pet) return false;
        root["pet_quest_serial"] ??= new JsonObject();
        root["pet_quest_serial"]![id.ToString()] = pet.Serial;
        return true;
    }

    internal static uint Remaining(CharRow row,uint id)
    {
        var step = Steps[id];
        if (!Eligible(row,id)) return 1;
        if (step.Material != 0)
            return QuestCollectionDrops.Held(row,step.Material) >= step.Amount ? 0u : 1u;
        if (EpicQuests.ClearObjective(id) is { } clear) return EpicQuests.ClearRemaining(row,clear);
        return NpcQuests.Handles(id) ? NpcQuests.Remaining(row,id) : 1;
    }

    internal static int[]? Cost(uint id) => Steps.GetValueOrDefault(id) is { Material: > 0 } step ?
        [step.Material,step.Amount] : null;
    internal static bool Evolves(uint id) => Steps.GetValueOrDefault(id) is { Next: > 0 };

    private static PetItem ChangeForm(PetItem pet,uint next)
    {
        var form = Forms[next];
        byte level = Math.Max(pet.Level,form.Start);
        return pet with { Item=next,Level=level,Exp=Math.Max(pet.Exp,Floor(level)) };
    }

    internal static PetItem? Hatch(PetItem egg)
    {
        if (egg.Slot is <0 or >=160 || egg.Serial == 0 ||
            Definition(egg.Item) is not { Egg:true, Max:>0, Output:>0 } source ||
            Definition(source.Output) is not { Egg:false, Max:>0 } target ||
            source.Kind != target.Kind) return null;
        return ChangeForm(egg,source.Output);
    }

    internal static string? Evolve(CharRow row,string state,uint id)
    {
        if (!Eligible(row,id) || !Steps.TryGetValue(id,out var step) || step.Next == 0) return null;
        var pets = PetInventory.Read(row);
        int index = pets.FindIndex(p => p.Slot == 1000);
        if (index < 0) return null;
        var pet = pets[index];
        // The four tree endings are selected by the quest, not by output index.
        uint next = step.Next switch {153=>63191u,154=>63193u,155=>63192u,156=>63194u,_=>Forms[pet.Item].Output};
        if (Definition(next) is not {Egg:false,Max:>0} form || form.Kind!=step.Next) return null;
        pets[index] = ChangeForm(pet,next);
        return PetInventory.Write(state,pets);
    }

    // Award once at settlement to the same pet that paid the entry cost.
    // CN100 provides cumulative thresholds; the local fallback rate is 1:1.
    internal static string Grow(CharRow row,string state,uint serial,int fatigue)
    {
        if (serial==0 || fatigue<=0) return state;
        var pets=PetInventory.Read(row);
        int i=pets.FindIndex(p=>p.Slot==1000 && p.Serial==serial);
        if (i<0) return state;
        var pet=pets[i];
        if (pet.Satiety==0 || Definition(pet.Item) is not { Egg:false, Max:>0 } f) return state;
        int max=f.Max;
        if (pet.Level>max) return state;
        int level=Math.Max(pet.Level,f.Start);
        uint exp=Math.Max(pet.Exp,Floor(level));
        byte remainder=0;
        if (level<max)
        {
            int rate=PetArtifacts.Active(row,pets).Sum(r=>r.ExperienceRate);
            // A +10% artifact also grants a point over ten short clears.
            // Count only the current pet's earned fraction, never a new pet's.
            long amount=(long)fatigue*(100+rate)+(pet.ExpHundredths<100 ? pet.ExpHundredths : 0);
            exp=Math.Max(exp,(uint)Math.Min((long)Floor(max),(long)exp+amount/100));
            if (exp<Floor(max)) remainder=(byte)(amount%100);
        }
        while(level<max && exp>=Thresholds[level-1]) ++level;
        var after=pet with { Level=(byte)level,Exp=exp,ExpHundredths=remainder };
        if (!f.Quest && f.At>0 && level>=f.At && f.Output>0 && Definition(f.Output) is {Egg:false,Max:>0})
            after=ChangeForm(after,f.Output);
        if (after==pet) return state;
        pets[i]=after;
        return PetInventory.Write(state,pets);
    }
}
