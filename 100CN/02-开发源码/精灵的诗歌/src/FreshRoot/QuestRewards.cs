using System;
using System.Collections.Generic;
using System.IO.Compression;
using System.Linq;
using System.Text.Json;

namespace FreshRoot;

public static class QuestRewards
{
    public sealed record QuestEntry(int Lv, uint Exp, long Diff, int Epic, int Ign, long Gold, long[][] Fix, long[][] Sel);
    private sealed record Payload(long[] ExpTable, int[] GoldTable, Dictionary<string, QuestEntry> Quests, Dictionary<string, int>? ItemCats = null);

    private static readonly Lazy<Payload> Data = new(() =>
    {
        var asm = typeof(QuestRewards).Assembly;
        using var raw = asm.GetManifestResourceStream("FreshRoot.quest-rewards.json.gz")!;
        using var gz = new GZipStream(raw, CompressionMode.Decompress);
        var data=JsonSerializer.Deserialize<Payload>(gz)!;
        // 03 至 05 与 17000 同为 Lv100、难度 M 的账号特别任务。物品和金币逐项取自各自 .qst。
        var level100=data.Quests["17000"];
        foreach (uint id in NeoDimensionCN.Quests)
            data.Quests.TryAdd(id.ToString(),level100 with {
                Gold=id==8893 ? -1 : 100, Fix=id==8893 ? [[NeoDimensionCN.BeginnerJar,1,-1,-1]] : [], Sel=[]
            });
        return data;
    });

    private static readonly Lazy<Dictionary<long, int>> ItemCatMap = new(() =>
    {
        var dict = new Dictionary<long, int>();
        var src = Data.Value.ItemCats;
        if (src != null)
        {
            foreach (var kv in src)
                if (long.TryParse(kv.Key, out long id))
                    dict[id] = kv.Value;
        }
        return dict;
    });

    public static bool IsEquipment(long itemId) =>
        ItemCatMap.Value.TryGetValue(itemId, out int cat) && cat == 1;

    public static (int Start, int End)? CategoryRange(long itemId)
    {
        if (itemId==4473) return (121,176); // invitation_drapyus2.stk, [material]
        if (!ItemCatMap.Value.TryGetValue(itemId, out int cat)) return null;
        return cat switch
        {
            1 => (9, 64),
            2 => (65, 120),
            3 => (121, 176),
            4 => (177, 232),
            5 => (233, 288),
            6 => (289, 344),
            _ => null
        };
    }

    public static (uint Exp, uint Gold, List<(long Item, long Count)> Items)? Resolve(CharRow? row, uint questId, ushort selection)
    {
        var items = new List<(long, long)>();
        if (row == null || !Data.Value.Quests.TryGetValue(questId.ToString(), out var q))
            return (0u, 0u, items);

        int playerLv = Math.Clamp(row.Level, 1, 100);
        uint exp = 0u;
        if (EpicQuests.ClearObjective(questId) is { Percent: > 0 } auto)
        {
            if (playerLv < 100)
            {
                ulong perLevel = CharStore.TotalExpForLevel(playerLv + 1) - CharStore.TotalExpForLevel(playerLv);
                exp = (uint)Math.Min(uint.MaxValue, perLevel * (ulong)auto.Percent / 100);
            }
        }
        else if (q.Exp > 0)
        {
            if (q.Ign != 0 && playerLv - 1 < Data.Value.ExpTable.Length)
            {
                long baseExp = Data.Value.ExpTable[playerLv - 1];
                exp = (uint)Math.Max(0L, baseExp * (1000L + q.Diff) / 1000L);
            }
            else
            {
                exp = q.Exp;
            }
            // At the cap, only the original award counts towards the account.
            if (playerLv < 100 && q.Epic != 0 && exp > 0)
            {
                ulong mult = q.Lv <= 10 ? 6uL : 4uL;
                exp = (uint)Math.Min(uint.MaxValue, (ulong)exp * mult);
            }
        }

        uint gold = 0u;
        if (q.Gold > 0 && q.Gold <= 2000000)
        {
            gold = (uint)q.Gold;
        }
        else if (q.Gold == 0)
        {
            int idx = q.Ign != 0 ? playerLv : q.Lv;
            if (idx >= 0 && idx < Data.Value.GoldTable.Length)
                gold = (uint)Math.Max(0, Data.Value.GoldTable[idx]);
        }

        int job = row.Job;
        int branch = CharStore.GetGrowType(row) & 15;
        bool Matches(long[] r) => r.Length >= 4
            && (r[2] < 0 || r[2] == job)
            && (r[3] < 0 || r[3] == branch);

        if (q.Fix != null)
        {
            foreach (var r in q.Fix)
            {
                if (Matches(r) && r[0] > 0 && r[1] > 0)
                    items.Add((r[0], r[1]));
            }
        }

        if (q.Sel != null && q.Sel.Length > 0)
        {
            var candidates = q.Sel.Where(Matches).ToArray();
            if (candidates.Length == 0)
            {
                // 6405 gives the fixed branch reward to a promoted
                // character. Its selectable items are for branch zero.
                if (items.Count == 0) return null;
            }
            else
            {
                // Keep the existing zero-based filtered selection. A raw
                // PVF index is usable only when eligible for this character.
                var chosen = selection < candidates.Length ? candidates[selection]
                    : selection < q.Sel.Length && Matches(q.Sel[selection]) ? q.Sel[selection] : null;
                if (chosen == null || chosen[0] <= 0 || chosen[1] <= 0) return null;
                items.Add((chosen[0], chosen[1]));
            }
        }

        return (exp, gold, items);
    }
}
