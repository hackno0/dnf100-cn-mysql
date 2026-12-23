using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;

namespace FreshRoot;

public static partial class DungeonRewards
{
    public sealed record WisdomPlan(byte NativeType, byte PillarType, List<(long Item, long Count)> Rewards);
    public sealed record WisdomPoolItem(long Id, int Weight);
    private static readonly Lazy<Dictionary<string, WisdomPoolItem[]>> WisdomPools = new(() =>
    {
        using var stream = typeof(DungeonRewards).Assembly.GetManifestResourceStream("FreshRoot.wisdom-pools.json")!;
        var pools = JsonSerializer.Deserialize<Dictionary<string, WisdomPoolItem[]>>(stream)!;
        foreach (var key in new[] { "1", "2", "3" })
        {
            var rows = pools[key];
            if (rows.Length == 0 || rows.Any(r => r.Id <= 0 || r.Weight <= 0) || rows.Select(r => r.Id).Distinct().Count() != rows.Length)
                throw new InvalidDataException("Invalid Wisdom pool " + key);
        }
        return pools;
    });
    private static readonly Lazy<JsonDocument> WisdomRules = new(() =>
    {
        using var stream = typeof(DungeonRewards).Assembly.GetManifestResourceStream("FreshRoot.wisdom-drops.json")!;
        return JsonDocument.Parse(stream);
    });

    // These are the workspace's configured compatibility rates, not recovered official rates.
    // Freeze this complete plan at admission; rendering, death and settlement reuse it.
    public static WisdomPlan PrepareWisdom(byte difficulty, Func<long, long>? draw = null, bool jewelBonus = false, int epicFactor = 1)
    {
        var cfg = WisdomRules.Value.RootElement;
        int scale = cfg.GetProperty("scale").GetInt32();
        var rates = cfg.GetProperty("rates");
        int epic = rates.GetProperty("epicWeight").GetInt32();
        int mythic = rates.GetProperty("mythicWeight").GetInt32();
        int gold = rates.GetProperty("goldPillarWeight").GetInt32();
        int companion = rates.TryGetProperty("rainbowEpicWeight", out var companionValue) ? companionValue.GetInt32() : epic;
        // ABF / variousbufflist 1364: +50000 per million on this solo
        // Wisdom entry. Gold-pillar, rainbow and companion weights stay fixed.
        if ((jewelBonus || epicFactor==2) && scale>0 && epic>0 && epic<=scale && mythic>=0 && mythic<scale && companion>=0 && companion<=scale)
        {
            int maximum=scale-mythic+(int)((long)mythic*companion/scale);
            // 药剂只乘基础史诗命中率，再加宝戒独立的 5 个百分点，不放大神话率。
            epic=(int)Math.Min(maximum,epic*(epicFactor==2?2L:1L)+(jewelBonus?50000L*scale/1_000_000:0));
        }
        // The setting controls the chance of a hit, not the number of pieces
        // for a successful hit. Keep native defaults byte-for-byte at 100%.
        int quantityWeight=epic;
        bool adjusted=GmPanelRates.Epic!=100 || GmPanelRates.Mythic!=100;
        if (adjusted)
        {
            epic=GmPanelRates.Scale(epic,GmPanelRates.Epic,scale);
            mythic=GmPanelRates.Scale(mythic,GmPanelRates.Mythic,scale);
            companion=epic;
            // Gold is a guaranteed subset of the non-rainbow epics. Cap it
            // at that mass so neither 0% nor saturation creates a false pillar.
            gold=Math.Min(GmPanelRates.Scale(gold,GmPanelRates.Epic,scale),
                (int)((long)(scale-mythic)*epic/scale));
        }
        long normalEpic = (long)epic * scale - (long)gold * scale - (long)mythic * companion;
        long normalScale = (long)(scale - mythic - gold) * scale;
        if (scale <= 0 || epic < 0 || (!adjusted && epic==0) || epic > scale || mythic < 0 || gold < 0 || companion < 0 || companion > scale || normalScale < 0 || (!adjusted && normalScale==0) || normalEpic < 0 || normalEpic > normalScale)
            throw new InvalidDataException("Inconsistent Wisdom pillar and reward rates");
        long Next(long bound)
        {
            if (bound <= 0) throw new InvalidDataException("Empty Wisdom draw");
            long value = draw == null ? Random.Shared.NextInt64(bound) : draw(bound);
            return value >= 0 && value < bound ? value : throw new InvalidDataException("Wisdom draw outside bound");
        }
        long pillarRoll = Next(scale);
        bool rainbow = pillarRoll < mythic;
        byte pillar = rainbow ? (byte)6 : pillarRoll < mythic + gold ? (byte)3 : (byte)0;
        bool epicHit = rainbow ? Next(scale) < companion : pillar == 3 || Next(normalScale) < normalEpic;
        var rewards = new List<(long, long)>();
        void Pick(IEnumerable<WisdomPoolItem> rows)
        {
            var pool = rows.ToArray();
            long ticket = Next(pool.Sum(r => (long)r.Weight));
            foreach (var row in pool)
            {
                if (ticket < row.Weight) { rewards.Add((row.Id, 1)); return; }
                ticket -= row.Weight;
            }
            throw new InvalidDataException("Wisdom pool weight mismatch");
        }
        if (rainbow) Pick(WisdomPools.Value["3"]);
        if (epicHit)
        {
            var trials = cfg.GetProperty("epic").GetProperty("trials").EnumerateArray().ToArray();
            int total = trials.Sum(r => r.GetProperty("weight").GetInt32());
            long ticket = Next(total);
            int attempts = 0;
            foreach (var trial in trials)
            {
                int weight = trial.GetProperty("weight").GetInt32();
                if (ticket < weight) { attempts = trial.GetProperty("attempts").GetInt32(); break; }
                ticket -= weight;
            }
            int quantity = WisdomEpicCount(attempts, (double)quantityWeight / scale, Next(1L << 53) / (double)(1L << 53));
            // Existing policy includes the eight Wisdom products as separately weighted epic outcomes.
            var pool = WisdomPools.Value["2"].Concat(WisdomPools.Value["1"]).ToArray();
            for (int i = 0; i < quantity; i++) Pick(pool);
        }
        foreach (var material in cfg.GetProperty("materials").EnumerateArray())
        {
            if (material.TryGetProperty("condition", out var condition) && condition.GetString() != "always" && !rainbow) continue;
            if (Next(scale) >= material.GetProperty("weight").GetInt32()) continue;
            var range = material.GetProperty("quantities")[difficulty == 0 ? 0 : 1];
            int minimum = range.GetProperty("minimum").GetInt32(), maximum = range.GetProperty("maximum").GetInt32();
            rewards.Add((material.GetProperty("itemId").GetInt64(), minimum + Next(maximum - minimum + 1)));
        }
        return new WisdomPlan(rainbow ? (byte)6 : epicHit ? (byte)3 : (byte)0, pillar, rewards);
    }

    public static long RollWisdomEquipment(bool mythic)
    {
        // 100CN helldropepicitemtable.etc, area 78. Group 1 is the
        // separately weighted Wisdom products, 2 is epic and 3 is mythic.
        var pool = WisdomPools.Value[mythic ? "3" : "2"];
        long total = pool.Sum(r => (long)r.Weight);
        long ticket = Random.Shared.NextInt64(total);
        foreach (var row in pool)
        {
            if (ticket < row.Weight) return row.Id;
            ticket -= row.Weight;
        }
        return pool[^1].Id;
    }

    // A positive conditional binomial, calibrated so P(at least one epic) stays configured.
    public static int WisdomEpicCount(int attempts, double hitProbability, double roll)
    {
        if (attempts < 1 || attempts > 64 || hitProbability <= 0 || hitProbability > 1 || roll < 0 || roll >= 1)
            throw new ArgumentOutOfRangeException();
        if (hitProbability == 1) return attempts;
        double miss = Math.Pow(1 - hitProbability, 1.0 / attempts);
        double probability = 1 - hitProbability, target = roll * hitProbability;
        for (int count = 1; count < attempts; count++)
        {
            probability *= (attempts - count + 1.0) / count * (1 - miss) / miss;
            if (target < probability) return count;
            target -= probability;
        }
        return attempts;
    }
}
