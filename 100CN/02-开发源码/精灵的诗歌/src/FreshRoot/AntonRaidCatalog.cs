using System;
using System.Collections.Generic;

namespace FreshRoot;

// Anton raid static data, transcribed from the client Script.pvf
// (etc/raid/anton.etc, dungeon/anton/phase1+2/*.dgn, stackable/*.stk).
// See diag20261130/anton-flow-20261207.md for the full flow report.
// S100 (serve100-decompile) is the protocol-behavior reference only;
// the values below come from the PVF files themselves.
public static class AntonRaidCatalog
{
    public const long TicketItemId = 490014758L;
    public const int TicketCount = 1;
    public const int WaitingTown = 19;
    public const int WaitingArea = 2;
    public const int WaitingX = 400;
    public const int WaitingY = 300;
    public const int WeeklyClearLimit = 2;
    public const int StartDelaySeconds = 3;
    public const int ReconnectSeconds = 300;
    public const int MinimumLevel = 100;
    public const int MemberMax = 20;
    public const int StartMinimumMember = 15;

    public static readonly int[] PhaseSeconds = { 2400, 2400 };
    public const int PhaseBreakSeconds = 600;
    public static readonly int[] ShieldChargeRates = { 17, 34 };
    public static readonly int[] HatcheryDungeonIds = { 221, 222, 223, 224 };
    public const int HatcheryOpenCount = 3;

    // Dungeon id -> required clears ([N DGN HP] in anton.etc).
    public static readonly IReadOnlyDictionary<int, int> RequiredClears =
        new Dictionary<int, int>
        {
            [210] = 4, [211] = 1, [212] = 1, [213] = 2, [214] = 1, [215] = 2, [216] = 1,
            [218] = 1, [219] = 1, [220] = 5, [221] = 1, [222] = 1, [223] = 1, [224] = 1,
        };

    public static readonly IReadOnlyDictionary<int, string> DungeonNames =
        new Dictionary<int, string>
        {
            [210] = "黑雾之源", [211] = "黑雾之源", [212] = "震颤的大地 A战区",
            [213] = "擎天之柱 A战区", [214] = "震颤的大地 B战区", [215] = "擎天之柱 B战区",
            [216] = "舰炮防御战", [218] = "能量阻截战", [219] = "黑色火山",
            [220] = "安徒恩的心脏", [221] = "第一孵化中心", [222] = "第二孵化中心",
            [223] = "第三孵化中心", [224] = "第四孵化中心",
        };

    public static bool IsAntonRaidDungeon(int id)
        => RequiredClears.ContainsKey(id);

    public static bool InPhase(int phase, int dungeon)
        => phase == 0 ? dungeon is >= 210 and <= 216 : dungeon is >= 218 and <= 224;

    // (phase, dungeon, timer kind) -> seconds, from anton.etc [SET TIMER] directives.
    // Kind 1 = fail/reset timer, 2 = reopen timer, 3 = hatchery-open timer,
    // 4 = shield charge (internal, 1s), 5 = reserved open.
    // NOTE: S100 models only these; the etc also has kind-3 smoke/meteo passive
    // timers (211: 240s, 216: 120s) and a kind-1 480s timer for 211 that S100
    // does not model — the symbols are set/cleared directly on Clear instead.
    public static readonly IReadOnlyDictionary<(int Phase, int Dungeon, int Kind), int> TimerSeconds =
        new Dictionary<(int, int, int), int>
        {
            [(0, 211, 2)] = 300, [(0, 211, 1)] = 480,
            [(0, 216, 2)] = 150, [(0, 216, 1)] = 360,
            [(0, 212, 1)] = 300, [(0, 212, 2)] = 150,
            [(0, 214, 1)] = 300, [(0, 214, 2)] = 150,
            [(0, 216, 5)] = 20,
            [(1, 219, 3)] = 180,
            [(1, 221, 2)] = 240, [(1, 221, 1)] = 120,
            [(1, 222, 2)] = 240, [(1, 222, 1)] = 120,
            [(1, 223, 2)] = 240, [(1, 223, 1)] = 120,
            [(1, 224, 2)] = 240, [(1, 224, 1)] = 120,
        };

    public static int Timer(int phase, int dungeon, int kind)
        => TimerSeconds.TryGetValue((phase, dungeon, kind), out int s) ? s : 0;

    // Deaths -> rank ([CONDITION FOR RANK] in anton.etc).
    public static int ResolveRank(int deaths)
        => deaths <= 1 ? 0 : deaths <= 5 ? 1 : deaths <= 9 ? 2 : 3;

    public sealed record RewardEntry(long ItemId, int Weight, int Flags);
    public sealed record BoxRow(long ItemId, int Weight, int Count);

    // [CLEAR REWARD ITEM] [STATE REWARD] per phase: (type, weight, box item, flags).
    // type 0 = gold row (no entries in anton.etc -> empty loot), 1 = party_card,
    // 3 = squad_item (auto-granted after both cards are picked).
    public static readonly IReadOnlyDictionary<int, IReadOnlyDictionary<string, RewardEntry[]>> PhaseRewards =
        new Dictionary<int, IReadOnlyDictionary<string, RewardEntry[]>>
        {
            [0] = new Dictionary<string, RewardEntry[]>
            {
                ["party_card"] = new[] { new RewardEntry(490014781L, 100, 0) },
                ["squad_item"] = new[]
                {
                    new RewardEntry(490014772L, 950, 0),
                    new RewardEntry(490014773L, 50, 1),
                },
            },
            [1] = new Dictionary<string, RewardEntry[]>
            {
                ["party_card"] = new[] { new RewardEntry(490014782L, 100, 0) },
                ["squad_item"] = new[]
                {
                    new RewardEntry(490014774L, 885, 0),
                    new RewardEntry(490014775L, 25, 1),
                    new RewardEntry(490014776L, 25, 1),
                    new RewardEntry(490014777L, 25, 1),
                    new RewardEntry(490016280L, 25, 1),
                    new RewardEntry(490016352L, 15, 1),
                },
            },
        };

    // Box item -> (item, weight, count) rows from each .stk [booster info]/[etc].
    // All Anton reward boxes are boosters: [etc] starts with 1, then triples.
    public static readonly IReadOnlyDictionary<long, BoxRow[]> BoxContents =
        new Dictionary<long, BoxRow[]>
        {
            [490014772L] = new[]
            {
                new BoxRow(490014778L, 50, 29), new BoxRow(490014778L, 650, 30),
                new BoxRow(490014778L, 100, 31), new BoxRow(490014778L, 50, 32),
                new BoxRow(490014778L, 50, 33), new BoxRow(490014778L, 50, 34),
                new BoxRow(490014778L, 50, 35),
            },
            [490014773L] = new[] { new BoxRow(490014778L, 1000, 50) },
            [490014774L] = new[]
            {
                new BoxRow(490014778L, 700, 30), new BoxRow(490014778L, 200, 31),
                new BoxRow(490014778L, 30, 32), new BoxRow(490014778L, 30, 33),
                new BoxRow(490014778L, 20, 34), new BoxRow(490014778L, 20, 35),
            },
            [490014775L] = new[] { new BoxRow(490014778L, 1000, 75) },
            [490014776L] = new[] { new BoxRow(490014779L, 1000, 1) },
            [490014777L] = new[] { new BoxRow(490014780L, 1000, 1) },
            [490014781L] = new[] { new BoxRow(490017157L, 1000, 1) },
            [490014782L] = new[] { new BoxRow(10308807L, 1000, 150) },
            [490016280L] = new[] { new BoxRow(490014765L, 1000, 1) },
            [490016352L] = new[]
            {
                // 74 Lv100 epic weapons, uniform weight 10000, x1.
                new BoxRow(101000860L, 10000, 1), new BoxRow(101011025L, 10000, 1),
                new BoxRow(101020806L, 10000, 1), new BoxRow(101030890L, 10000, 1),
                new BoxRow(101040587L, 10000, 1), new BoxRow(101000861L, 10000, 1),
                new BoxRow(101011026L, 10000, 1), new BoxRow(101020807L, 10000, 1),
                new BoxRow(101030891L, 10000, 1), new BoxRow(101040588L, 10000, 1),
                new BoxRow(102000626L, 10000, 1), new BoxRow(102010681L, 10000, 1),
                new BoxRow(102020583L, 10000, 1), new BoxRow(102030575L, 10000, 1),
                new BoxRow(102040638L, 10000, 1), new BoxRow(102000627L, 10000, 1),
                new BoxRow(102010682L, 10000, 1), new BoxRow(102020584L, 10000, 1),
                new BoxRow(102030576L, 10000, 1), new BoxRow(102040639L, 10000, 1),
                new BoxRow(104000656L, 10000, 1), new BoxRow(104010639L, 10000, 1),
                new BoxRow(104020626L, 10000, 1), new BoxRow(104030639L, 10000, 1),
                new BoxRow(104040650L, 10000, 1), new BoxRow(104000657L, 10000, 1),
                new BoxRow(104010640L, 10000, 1), new BoxRow(104020627L, 10000, 1),
                new BoxRow(104030640L, 10000, 1), new BoxRow(104040651L, 10000, 1),
                new BoxRow(106000606L, 10000, 1), new BoxRow(106010631L, 10000, 1),
                new BoxRow(106020675L, 10000, 1), new BoxRow(106030707L, 10000, 1),
                new BoxRow(106040579L, 10000, 1), new BoxRow(106000607L, 10000, 1),
                new BoxRow(106010632L, 10000, 1), new BoxRow(106020676L, 10000, 1),
                new BoxRow(106030708L, 10000, 1), new BoxRow(106040580L, 10000, 1),
                new BoxRow(108000599L, 10000, 1), new BoxRow(108010588L, 10000, 1),
                new BoxRow(108020498L, 10000, 1), new BoxRow(108030612L, 10000, 1),
                new BoxRow(108040562L, 10000, 1), new BoxRow(108000600L, 10000, 1),
                new BoxRow(108010589L, 10000, 1), new BoxRow(108020499L, 10000, 1),
                new BoxRow(108030613L, 10000, 1), new BoxRow(108040563L, 10000, 1),
                new BoxRow(109000565L, 10000, 1), new BoxRow(109010517L, 10000, 1),
                new BoxRow(109030492L, 10000, 1), new BoxRow(109040373L, 10000, 1),
                new BoxRow(109000566L, 10000, 1), new BoxRow(109010518L, 10000, 1),
                new BoxRow(109030493L, 10000, 1), new BoxRow(109040374L, 10000, 1),
                new BoxRow(114000304L, 10000, 1), new BoxRow(114010285L, 10000, 1),
                new BoxRow(114020187L, 10000, 1), new BoxRow(114030187L, 10000, 1),
                new BoxRow(114000305L, 10000, 1), new BoxRow(114010286L, 10000, 1),
                new BoxRow(114020188L, 10000, 1), new BoxRow(114030188L, 10000, 1),
                new BoxRow(116000206L, 10000, 1), new BoxRow(116010180L, 10000, 1),
                new BoxRow(116020182L, 10000, 1), new BoxRow(116030220L, 10000, 1),
                new BoxRow(116000207L, 10000, 1), new BoxRow(116010181L, 10000, 1),
                new BoxRow(116020183L, 10000, 1), new BoxRow(116030221L, 10000, 1),
            },
        };

    // Weighted pick of one row; roll is Random.Shared.Next(total).
    private static T PickWeighted<T>(IReadOnlyList<T> rows, Func<T, int> weight, int roll)
    {
        foreach (T row in rows)
        {
            roll -= weight(row);
            if (roll < 0) return row;
        }
        return rows[rows.Count - 1];
    }

    // Roll one reward row for a phase: pick the box by weight, then open it.
    // Gold has no entries in anton.etc -> empty loot (item 0, count 0).
    public static AntonLoot RollReward(int phase, string type, Random rng)
    {
        if (!PhaseRewards.TryGetValue(phase, out var byType)
            || !byType.TryGetValue(type, out var entries) || entries.Length == 0)
            return new AntonLoot(0, 0, 0);
        int total = 0;
        foreach (var e in entries) total += e.Weight;
        RewardEntry picked = PickWeighted(entries, e => e.Weight, rng.Next(total));
        if (!BoxContents.TryGetValue(picked.ItemId, out var rows) || rows.Length == 0)
            return new AntonLoot(picked.ItemId, 1, picked.Flags);
        int boxTotal = 0;
        foreach (var r in rows) boxTotal += r.Weight;
        BoxRow won = PickWeighted(rows, r => r.Weight, rng.Next(boxTotal));
        return new AntonLoot(won.ItemId, won.Count, picked.Flags);
    }
}
