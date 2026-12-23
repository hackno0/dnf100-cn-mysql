#nullable enable
using System;
using System.Collections.Generic;
using System.IO.Compression;
using System.Text.Json;

namespace FreshRoot;

// [grade], then three [limit upgradable level] entries; -1 means
// [impossible contents]. Last two columns mark enchant and special rules.
// Source: Script_CN100 equipment.lst, weapon rows. No fallback grade for
// a custom weapon. Only apply the existing-item prohibitions to matched IDs.
internal static class WeaponCraftCN
{
    private static readonly Lazy<Dictionary<long,int[]>> Data=new(()=>
    {
        using var raw=typeof(WeaponCraftCN).Assembly.GetManifestResourceStream(
            "FreshRoot.weapon-craft-cn.json.gz")!;
        using var gzip=new GZipStream(raw,CompressionMode.Decompress);
        return JsonSerializer.Deserialize<Dictionary<long,int[]>>(gzip)!;
    });

    // The other eleven upgradeable slots have no explicit per-action
    // level table in this version. Bits 0/1/2 are the separate ordinary,
    // amplification and enchanting prohibitions from their EQU scripts.
    private static readonly Lazy<Dictionary<long,int[]>> Armor=new(()=>
    {
        using var raw=typeof(WeaponCraftCN).Assembly.GetManifestResourceStream(
            "FreshRoot.armor-craft-cn.json.gz")!;
        using var gzip=new GZipStream(raw,CompressionMode.Decompress);
        return JsonSerializer.Deserialize<Dictionary<long,int[]>>(gzip)!;
    });

    private static bool Allowed(CharRow row,long item,int rule)
    {
        if (RemodelCN.Group(item)!=0) return false;
        if (EquipmentMetadata.WornSlot(item)!=11)
            return !Armor.Value.TryGetValue(item,out var other) || (other[1]&(1<<(rule-2)))==0;
        return !Data.Value.TryGetValue(item,out var meta) || (meta[rule]>=0 && row.Level>=meta[rule]);
    }
    internal static bool AllowUpgrade(CharRow row,long item) => Allowed(row,item,2);
    internal static bool AllowAmp(CharRow row,long item) => Allowed(row,item,3);
    internal static bool AllowEnchant(long item) =>
        (!Data.Value.TryGetValue(item,out var meta) || meta[4]==0) &&
        (!Armor.Value.TryGetValue(item,out var other) || (other[1]&4)==0);

    // A paid action needs the actual grade even when the item has no
    // durability (accessories and special equipment have no repair row).
    internal static int UpgradeGrade(long item)
    {
        if (Data.Value.TryGetValue(item,out var meta)) return meta[5]==0 ? meta[0] : -1;
        return Armor.Value.TryGetValue(item,out var other) ? other[0] : -1;
    }

    internal const long Energy=3326;
    internal static bool Furnace(long item) => item is 490021327 or 490022563 or 490023513 or 490025668 or 490025777 or
        490026229 or 490026299 or 490710295 or 490710908;

    // CN100 etc/upgrade_separate.etc [table], third and fourth fields.
    internal static readonly int[] Success=[10000,5000,5000,3000,3000,1500,1500,750];
    private static readonly float[] StepWeight=[1f,1.11f,1.21f,1.32f,1.42f,1.53f,1.63f,1.74f];
    private static readonly float[] RarityWeight=[.4f,.7f,1f,1.25f,1.4f,1.1f,1.3f,1.4f];
    private static readonly float[] HighRarityWeight=[.4f,.7f,1f,1.4f,1.4f,1.1f,1.4f,1.4f];

    internal static int Cost(CharRow row,long item,byte forge,bool portable)
    {
        if (forge>=Success.Length || RemodelCN.Group(item)!=0 || EquipmentMetadata.WornSlot(item)!=11 ||
            !Data.Value.TryGetValue(item,out var info) || info[1]<0 ||
            row.Level<info[1] || info[5]!=0 || PcRoomRental.IsRental(item) || PrivilegeRentals.Contains(item)) return 0;
        int level=EquipmentMetadata.Level(item), rarity=EquipmentMetadata.Rarity(item);
        if (level is <1 or >100 || (uint)rarity>=RarityWeight.Length) return 0;
        // A portable furnace is the sole input. Never remove item 3326 as well.
        if (portable) return 1;
        bool high=level>=96;
        if (!high && info[0] is <1 or >101) return 0;
        // [item weights by grade 100lv] uses 51 throughout 96..100.
        // For the ordinary table the row at grade n is (n,3326,ceil(n/2)).
        int units=high ? 51 : (info[0]+1)/2;
        var rates=high ? HighRarityWeight : RarityWeight;
        float factor=rates[rarity]*StepWeight[forge]+1e-7f;
        return Math.Max(1,(int)(units*factor));
    }
}
