using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Security.Cryptography;
using System.Text.Json;

namespace FreshRoot;

public sealed class MiangCatalog
{
    public sealed record CompassDef(int ItemId, int DungeonId, int Floor, bool Party, bool Damaged, int DamagedItemId, bool Special, bool Trade, int MinLevel, byte Difficulty, int EntryFatigue, int MinFatigue);
    public sealed record FloorDef(int Floor, int OptionCount, int AlterCount, int RequiredPower, byte NormalCount, byte FollowerCount, CompassDef[] Compasses);
    public sealed record OddDef(int ItemId, bool Real, int Rarity, int Grade, string[] Mounts, string Attach);
    public sealed record OddOptionDef(byte Id, string Name, string Mount, int Minimum, int Maximum, int MinimumPower, int MaximumPower);
    public sealed record OptionWeight(byte Option, int Weight);
    public sealed record CompassOptionGroup(int Weight, OptionWeight[] Options);
    public sealed record WeightedOddOption(byte Type, int Minimum, int Maximum, int Weight);
    public sealed record EffectComponent(string Type, int Value);
    public sealed record InstanceEffect(byte Id, string Type, int Value, EffectComponent[] Components);
    public sealed record DropItemEntry(int Item, int Weight);
    public sealed record DropGroup(DropItemEntry[] Items);
    public sealed record CraftCost(int Material, int Count, int Gold);
    public sealed record DisjointCost(int Material, int Count);
    public sealed record OddTemplate(int ItemId, string Attach, int Rank, string[] Mounts);
    public sealed record VirtualAlgorithm(int Weight, string Grade, string Options);
    public sealed record SealTable(int Material, Dictionary<int, int> Grades, Dictionary<string, int> Exceptions);
    public sealed record ShopMaterial(uint Item, long Amount, bool AccountCommon);
    public sealed record ShopLimit(string Owner, string Period, int Maximum);
    public sealed record ShopOffer(uint NpcId, uint ShopId, long ItemId, string DisplayName, long Gold, ShopMaterial[] Materials, ShopLimit[] Limits, bool SinglePurchase, int MinimumPurchaseLevel);

    public sealed record CatalogData(
        int ChannelTown,
        int Gate,
        int PowerSeparation,
        uint[] DisassemblyNpcs,
        FloorDef[] Floors,
        Dictionary<long, OddDef> OddDefinitions,
        OddOptionDef[] RealOddOptions,
        OddOptionDef[] VirtualOddOptions,
        Dictionary<int, CompassOptionGroup[]> OptionGroupsByFloor,
        Dictionary<string, WeightedOddOption[]> OddPools,
        Dictionary<byte, InstanceEffect> Effects,
        Dictionary<string, DropGroup[]> Drops,
        Dictionary<string, CraftCost> CompoundCosts,
        Dictionary<string, int[]> CompoundRates,
        OddTemplate[] RealOddTemplates,
        OddTemplate[] VirtualOddTemplates,
        VirtualAlgorithm[] VirtualAlgorithms,
        SealTable SealReal,
        SealTable SealVirtual,
        Dictionary<string, DisjointCost> DisjointCosts,
        int[] CompassUpgradeRates,
        byte[] FusionOptionsSingle,
        byte[] FusionOptionsParty,
        Dictionary<int, int> RealFusionRates,
        ShopOffer[] ShopOffers
    );

    public sealed record DungeonMonster(int Code, int Level, int X, int Y, int Type, bool Boss);
    public sealed record MapTemplate(int MapId, DungeonMonster[] Monsters, int[][] EventPos);
    public sealed record DungeonRoomRef(int Index, int X, int Y, int MapId, int Gates);
    public sealed record DungeonTemplate(int DungeonId, int BasisLevel, int Width, int Height, int StartX, int StartY, int BossX, int BossY, int[] Common, int[] Follower, int[] Villain, int[] Boss, DungeonRoomRef[] Rooms);
    public sealed record DungeonData(Dictionary<int, DungeonTemplate> Dungeons, Dictionary<int, MapTemplate> Maps);

    public static readonly Lazy<MiangCatalog> Instance = new(() => new MiangCatalog());
    public static MiangCatalog Current => Instance.Value;

    public CatalogData Data { get; }
    public DungeonData Dungeons { get; }
    public Dictionary<int, FloorDef> FloorsById { get; }
    public Dictionary<long, CompassDef> CompassesByItemId { get; }
    public Dictionary<int, CompassDef> CompassesByDungeonId { get; }
    public Dictionary<(uint Npc, uint Shop, long Item), ShopOffer> ShopOffersByKey { get; }

    // Official 1~18重未央幻境宝箱 item IDs (account-bound clear chests, from PVF)
    // We also fall back to drop tables if needed.
    public const uint MaterialRealSoul = 490015887u; // 辟邪玉魂
    public const uint MaterialVirtualEssence = 490015886u; // 玉荣精华

    private MiangCatalog()
    {
        using (var s = typeof(MiangCatalog).Assembly.GetManifestResourceStream("FreshRoot.miang-catalog.json.gz")!)
        using (var gz = new GZipStream(s, CompressionMode.Decompress))
            Data = JsonSerializer.Deserialize<CatalogData>(gz)!;

        using (var s = typeof(MiangCatalog).Assembly.GetManifestResourceStream("FreshRoot.miang-dungeons.json.gz")!)
        using (var gz = new GZipStream(s, CompressionMode.Decompress))
            Dungeons = JsonSerializer.Deserialize<DungeonData>(gz)!;

        FloorsById = Data.Floors.ToDictionary(f => f.Floor);
        CompassesByItemId = Data.Floors.SelectMany(f => f.Compasses).ToDictionary(c => (long)c.ItemId);
        CompassesByDungeonId = Data.Floors.SelectMany(f => f.Compasses).GroupBy(c => c.DungeonId).ToDictionary(g => g.Key, g => g.First());
        ShopOffersByKey = Data.ShopOffers.ToDictionary(o => (o.NpcId, o.ShopId, o.ItemId));
    }

    public bool IsOdd(long itemId) => Data.OddDefinitions.ContainsKey(itemId);
    public OddDef? FindOdd(long itemId) => Data.OddDefinitions.GetValueOrDefault(itemId);
    public bool IsCompass(long itemId) => CompassesByItemId.ContainsKey(itemId);
    public CompassDef? FindCompass(long itemId) => CompassesByItemId.GetValueOrDefault(itemId);
    public bool IsMiangDungeon(uint dungeonId) => Dungeons.Dungeons.ContainsKey((int)dungeonId);
    public DungeonTemplate? FindDungeon(uint dungeonId) => Dungeons.Dungeons.GetValueOrDefault((int)dungeonId);
    public MapTemplate? FindMap(int mapId) => Dungeons.Maps.GetValueOrDefault(mapId);

    public static int RarityRank(int rarity) => rarity switch
    {
        2 => 1, // rare
        3 => 2, // unique
        6 => 3, // legendary
        4 => 4, // epic
        _ => 1
    };

    public static string RarityName(int rarity) => rarity switch
    {
        2 => "rare",
        3 => "unique",
        6 => "legendary",
        4 => "epic",
        _ => "rare"
    };

    public static int PickWeight(IReadOnlyList<int> weights, Random? rng = null)
    {
        int total = 0;
        for (int i = 0; i < weights.Count; i++) total += weights[i];
        if (total <= 0) return 0;
        int roll = rng?.Next(total) ?? RandomNumberGenerator.GetInt32(total);
        for (int i = 0; i < weights.Count; i++)
        {
            if ((roll -= weights[i]) < 0) return i;
        }
        return weights.Count - 1;
    }

    // A real jade has exactly one signed roll per rarity rank. Check
    // actual rolls, not the cached score. Old zero rolls remain removable.
    internal bool CompleteOdd(ReadOnlySpan<byte> raw)
    {
        if (raw.Length!=153 || FindOdd(BitConverter.ToUInt32(raw[2..])) is not {} odd) return false;
        if (!odd.Real) return VirtualOddPower(raw)>0;
        int rank=RarityRank(odd.Rarity);
        for (int i=0;i<4;i++)
        {
            int id=raw[128+i], value=(sbyte)raw[132+i];
            if (i>=rank)
            {
                if (id!=0 || value!=0) return false;
                continue;
            }
            if (id==0 || id>Data.RealOddOptions.Length) return false;
            var opt=Data.RealOddOptions[id-1];
            if (opt.Id!=id || value<opt.Minimum || value>opt.Maximum) return false;
        }
        return true;
    }

    public int VirtualOddPower(ReadOnlySpan<byte> raw)
    {
        if(raw.Length!=153 || FindOdd(BitConverter.ToUInt32(raw[2..])) is not {Real:false} odd ||
           odd.Mounts.Length==0)return 0;
        var opts=Data.VirtualOddOptions;
        // The compound table can order the same two colours differently from
        // the equipment definition. Match each available colour once.
        var colours=new List<string>(odd.Mounts);
        if(colours.Count==1 && RarityRank(odd.Rarity)==2)colours.Add(odd.Mounts[0]);
        int sum=0;
        for(int i=0;i<4;i++)
        {
            int id=raw[128+i],value=raw[132+i];
            if(id==0 && value==0)continue;
            if(id==0 || id>opts.Length)return 0;
            var option=opts[id-1];
            if(option.Id!=id || !colours.Remove(option.Mount) ||
               value<option.Minimum || value>option.Maximum || option.Maximum<=0)return 0;
            int power=(int)((long)option.MaximumPower*value/option.Maximum);
            sum+=Math.Clamp(power,option.MinimumPower,option.MaximumPower);
        }
        return colours.Count==0 ? sum : 0;
    }

    public int OddGrade(OddOptionDef option, int value)
    {
        int result = 0;
        int cur = option.Minimum;
        int sep = Data.PowerSeparation;
        for (int i = 1; i <= sep; i++)
        {
            int lo, hi;
            if (option.Minimum >= 0)
            {
                lo = option.Minimum == option.Maximum ? option.Minimum : (option.Maximum * (i - 1) / sep + option.Minimum);
                hi = option.Minimum == option.Maximum ? option.Maximum : (option.Maximum * i / sep);
            }
            else
            {
                lo = cur == 0 ? 1 : cur;
                hi = lo + (option.Maximum - option.Minimum) / sep - 1;
                cur = hi + 1;
            }
            if (value >= lo && value <= hi) result = i;
        }
        return result;
    }

    public CraftCost SealCost(OddDef odd, ReadOnlySpan<byte> raw)
    {
        var table = odd.Real ? Data.SealReal : Data.SealVirtual;
        var opts = odd.Real ? Data.RealOddOptions : Data.VirtualOddOptions;
        int total = 0;
        for (int i = 0; i < 4; i++)
        {
            int id = raw[128 + i];
            if (id == 0 || id > opts.Length) continue;
            var opt = opts[id - 1];
            int val = odd.Real ? (sbyte)raw[132 + i] : raw[132 + i];
            int grade = OddGrade(opt, val);
            total += table.Exceptions.TryGetValue(opt.Name, out int exc) ? exc : table.Grades.GetValueOrDefault(grade);
        }
        return new CraftCost(table.Material, total, 0);
    }

    public CraftCost? GetCompoundCost(OddDef odd, bool materialOnly)
        => Data.CompoundCosts.GetValueOrDefault($"{(odd.Real ? 1 : 0)}:{odd.Rarity}:{(materialOnly ? 1 : 0)}");

    public DisjointCost? GetDisjointCost(OddDef odd)
        => Data.DisjointCosts.GetValueOrDefault($"{(odd.Real ? 1 : 0)}:{odd.Rarity}");

    public int[] GetCompoundRates(bool real, string type, string a, string b)
    {
        if (Data.CompoundRates.TryGetValue($"{(real ? 1 : 0)}:{type}:{a}:{b}", out var r)) return r;
        if (Data.CompoundRates.TryGetValue($"{(real ? 1 : 0)}:{type}:{b}:{a}", out r)) return r;
        return new[] { 0, 0, 100 };
    }

    public byte[] CreateOddRaw(long itemId, int floor = 1, Random? rng = null)
    {
        var odd = FindOdd(itemId) ?? throw new ArgumentOutOfRangeException(nameof(itemId));
        var raw = new byte[153];
        BitConverter.GetBytes((uint)itemId).CopyTo(raw, 2);
        BitConverter.GetBytes(999999998u).CopyTo(raw, 6);
        raw[13] = (byte)(odd.Attach == "sealing" ? 1 : 0);

        int count = RarityRank(odd.Rarity);
        var used = new HashSet<byte>();
        int power = 0;
        int f = Math.Clamp(floor, 1, 18);
        for (int i = 0; i < count; i++)
        {
            string mount = odd.Mounts[Math.Min(i, odd.Mounts.Length - 1)];
            if (!Data.OddPools.TryGetValue($"{(odd.Real ? 1 : 0)}:{mount}:{f}", out var pool)) continue;
            var filtered = pool.Where(o => o.Weight > 0 && (odd.Real || !used.Contains(o.Type))).ToArray();
            if (filtered.Length == 0) continue;
            var chosen = filtered[PickWeight(filtered.Select(o => o.Weight).ToArray(), rng)];
            int lo = Math.Min(chosen.Minimum, chosen.Maximum);
            int hi = Math.Max(chosen.Minimum, chosen.Maximum);
            // OddGrade skips zero between the negative and positive grades.
            // Draw over that same domain once, retaining the PVF pool weight.
            bool signedGap=odd.Real && lo<0 && hi>0;
            int end=signedGap ? hi : hi+1;
            int val=rng?.Next(lo,end) ?? RandomNumberGenerator.GetInt32(lo,end);
            if (signedGap && val>=0) val++;
            raw[128 + i] = chosen.Type;
            raw[132 + i] = odd.Real ? unchecked((byte)(sbyte)Math.Clamp(val, -128, 127)) : (byte)Math.Clamp(val, 0, 255);
            if (!odd.Real) used.Add(chosen.Type);
            power += Math.Abs(val) * Data.PowerSeparation;
        }
        if (!odd.Real) power = VirtualOddPower(raw);
        BinaryPrimitives.WriteUInt16LittleEndian(raw.AsSpan(136), (ushort)Math.Min(power, 65535));
        return raw;
    }

    // The two historical JSON fields in FloorDef are [upgrade info] (extra
    // common monster cap, power per monster). The base counts come from the
    // 620 regular .dgn files, [miang devil palace monster count].
    private static readonly (byte Common,byte Followers)[] SpawnCounts =
    [
        (0,0),(21,0),(25,0),(28,0),(31,0),(31,0),(31,0),(34,0),(34,1),(36,1),
        (38,1),(39,1),(39,2),(39,2),(40,2),(40,3),(41,3),(41,3),(100,4)
    ];

    internal static int FusionLimit(FloorDef floor) => floor.NormalCount * floor.FollowerCount;

    internal static void WriteSpawnCounts(CompassDef compass, FloorDef floor, byte[] raw, int power)
    {
        if (compass.Special) return;
        var counts=SpawnCounts[compass.Floor];
        int fused=Math.Clamp(power,0,FusionLimit(floor));
        // 38.9.12.0 reads byte +9 of the twelve-byte compass block for
        // total common monsters and +10 for the accumulated power.
        raw[136]=counts.Followers;
        raw[137]=checked((byte)(counts.Common + fused/floor.FollowerCount));
        BinaryPrimitives.WriteUInt16LittleEndian(raw.AsSpan(138), (ushort)fused);
    }

    // Replace one existing line. The ordinary option groups are mutually
    // exclusive. Bonus lines 173..178 can occur more than once.
    internal bool RerollLine(CompassDef compass, byte[] raw, int rarity)
    {
        if (!Data.RealFusionRates.TryGetValue(rarity,out int rate)) return false;
        int count=FloorsById[compass.Floor].OptionCount;
        if(count is <=0 or >8 || raw.AsSpan(128,count).Contains((byte)0))return false;
        int slot=RandomNumberGenerator.GetInt32(count);
        if (RandomNumberGenerator.GetInt32(1_000_000)<rate)
        {
            var options=compass.Party ? Data.FusionOptionsParty : Data.FusionOptionsSingle;
            if (options.Length==0) return false;
            raw[128+slot]=options[RandomNumberGenerator.GetInt32(options.Length)];
        }
        else
        {
            var reserved=raw.AsSpan(128,count).ToArray();
            reserved[slot]=0;
            var groups=Data.OptionGroupsByFloor[compass.Floor].Where(g=>g.Weight>0 &&
                !g.Options.Any(x=>reserved.Contains(x.Option))).ToArray();
            if (groups.Length==0) return false;
            var choices=groups[PickWeight(groups.Select(g=>g.Weight).ToArray())].Options;
            raw[128+slot]=choices[PickWeight(choices.Select(o=>o.Weight).ToArray())].Option;
        }
        return true;
    }

    public byte[] CreateCompassRaw(long itemId, Random? rng = null)
    {
        var compass = FindCompass(itemId) ?? throw new ArgumentOutOfRangeException(nameof(itemId));
        var floor = FloorsById[compass.Floor];
        var raw = new byte[153];
        BitConverter.GetBytes((uint)itemId).CopyTo(raw, 2);
        BitConverter.GetBytes(1u).CopyTo(raw, 6);
        var groups = Data.OptionGroupsByFloor[compass.Floor].Where(g => g.Weight > 0).ToList();
        for (int i = 0; i < floor.OptionCount && groups.Count > 0; i++)
        {
            int gIdx = PickWeight(groups.Select(g => g.Weight).ToArray(), rng);
            var opts = groups[gIdx].Options;
            raw[128 + i] = opts[PickWeight(opts.Select(o => o.Weight).ToArray(), rng)].Option;
            groups.RemoveAt(gIdx);
        }
        WriteSpawnCounts(compass,floor,raw,0);
        return raw;
    }

    // A preview reports the sum of percentages. Actual loot checks each
    // line separately; two +50% lines can pass twice or both fail.
    public int DropBonus(ReadOnlySpan<byte> options, long itemId) =>
        EvaluateDropLines(options, itemId, null);

    internal int AdditionalDropRolls(ReadOnlySpan<byte> options, long itemId, Random rng) =>
        EvaluateDropLines(options, itemId, rng);

    private int EvaluateDropLines(ReadOnlySpan<byte> options, long itemId, Random? rng)
    {
        string target;
        if (CompassesByItemId.ContainsKey(itemId))
            target = "CompassAdditionalDrop";
        else if (AradMaterials.IsCompassFragment(itemId))
            target = "PartyCompassAdditionalDrop";
        else if (IsOdd(itemId))
            target = "OddAdditionalDrop";
        else
            return 0;

        int result = 0;
        foreach (byte option in options)
        {
            if (option == 0 || !Data.Effects.TryGetValue(option, out var effect)) continue;
            int percent = effect.Type == target ? effect.Value : 0;
            foreach (var component in effect.Components)
                if (component.Type == target) percent += component.Value;
            if (percent <= 0) continue;
            if (rng == null) result += percent;
            else result += percent / 100 + (rng.Next(100) < percent % 100 ? 1 : 0);
        }
        return result;
    }

    public List<int> RollDropItems(int floor, string role, bool party, ReadOnlySpan<byte> options, Random rng)
    {
        var result = new List<int>();
        if (!Data.Drops.TryGetValue($"{Math.Clamp(floor, 1, 18)}:{role}:{(party ? 1 : 0)}", out var groups))
            return result;

        const int scale = 100000;
        foreach (var group in groups)
        {
            int total = 0;
            foreach (var entry in group.Items) total += entry.Weight;
            if (total <= 0) continue;
            int count = total / scale;
            if (rng.Next(scale) < total % scale) count++;
            for (int draw = 0; draw < count; draw++)
            {
                int item = PickDrop(group, rng.Next(total));
                if (item == 0) continue;
                result.Add(item);

                // Only a base drop can trigger extra attempts. Each uses
                // the same PVF group, including its no-drop range. Extras
                // never trigger more rolls or change other groups.
                int extra = AdditionalDropRolls(options, item, rng);
                for (int i = 0; i < extra; i++)
                {
                    int additional = PickDrop(group, rng.Next(Math.Max(total, scale)));
                    if (additional != 0) result.Add(additional);
                }
            }
        }
        return result;
    }

    private static int PickDrop(DropGroup group, int roll)
    {
        foreach (var entry in group.Items)
            if ((roll -= entry.Weight) < 0) return entry.Item;
        return 0;
    }
}
