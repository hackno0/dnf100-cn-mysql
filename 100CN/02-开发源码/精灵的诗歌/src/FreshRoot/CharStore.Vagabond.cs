using System;
using System.Collections.Generic;
using System.Text.Json;

namespace FreshRoot;

public sealed partial class CharStore
{
    // Wire 24 is the Vagabond light saber. Internal 24 already represents avatar wire 11.
    public const int OffHandSlot = 25;
    private static readonly Lazy<HashSet<long>> VagabondLightsabers = new(() =>
    {
        using var input = typeof(CharStore).Assembly.GetManifestResourceStream("FreshRoot.vagabond-lightsabers.json")!;
        return JsonSerializer.Deserialize<HashSet<long>>(input)!;
    });

    internal static bool FitsOffHand(CharRow row, long item)
        => row.Job == 11 && (GetGrowType(row) & 15) == 4
           && VagabondLightsabers.Value.Contains(item);

    public static bool CanUseOffHand(CharRow row, long item)
        => FitsOffHand(row,item) && EquipmentMetadata.Level(item) <= row.Level;

    // 本版光剑 [required job skill]。只决定初次发包顺序，不赋技能，不代替换装检查。
    internal static bool WearsLearnedLightSword(CharRow row)
    {
        int skill=(row.Job,GetGrowType(row)&15) switch { (0,1)=>33, (11,4)=>95, _=>0 };
        if(skill==0 || !GetSkills(row).TryGetValue(skill,out var learned) || learned.Level<=0)return false;
        foreach(var (slot,id) in GetEquipment(row))
            if((slot==11 || slot==OffHandSlot) && VagabondLightsabers.Value.Contains(id))return true;
        return false;
    }
}
