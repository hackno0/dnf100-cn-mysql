#nullable enable
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json.Nodes;

namespace FreshRoot;

// CN100 etc/itemdropinfo_clearreward.etc, [dungeon_index specific reward rate],
// type 72, dungeon 530, free slot 0. One selection across all seven rows.
// The account-bound booster is a real stack. Do not open it on behalf of the player.
internal static class DaybreakCard
{
    internal const uint Dungeon = 530;
    private static readonly (uint Item, int Weight, uint Count)[] Rows =
    [
        (10305892,  500, 50),
        (10305892, 1000, 55),
        (10305892, 1500, 60),
        (10305892, 2000, 65),
        (10305892, 2500, 70),
        (10305892, 1500, 75),
        (10309039, 1000,100)
    ];

    internal static bool OnRoute(GameSession s) =>
        s.DungeonId == Dungeon && s.SirocoChainQuest == 0 && s.SpecialRunKind == 0 &&
        s.ActiveDungeonRoute is { Dungeon: 530, Quest: 0, First: 41200, Boss: 41207, Target: 0, Maze: <= 6 } &&
        s.MiangRun == null && s.Hope == null && s.GrowthRun == null && s.AccelerationRun == null &&
        s.ForestRun == null && s.DarkRun == null && s.SanctuaryRun == null && s.WatcherRun == null &&
        s.SiroccoChallenge == null && s.SoulTournament == null;

    internal static bool Won(GameSession s) =>
        OnRoute(s) && s.MapId == 41207 && s.SettlementStarted &&
        s.KilledByMap.TryGetValue(s.MapId,out var killed) &&
        Packets.BaseRoomMonsters(s.MapId).Any(m => m.Item2 == 71030 && m.Item4 == 3 && killed.Contains(m.Item1));

    internal static bool Valid(long item,long count) =>
        Rows.Any(r => r.Item == item && r.Count == count);

    internal static void Prepare(SettlementCardRound round,int slot)
    {
        int roll = Random.Shared.Next(10000);
        foreach (var row in Rows)
            if ((roll -= row.Weight) < 0)
            {
                round.Rewards[slot] = round.Members[slot].CardEquipment = row.Item;
                round.DaybreakCounts.Add(slot,row.Count);
                return;
            }
        throw new InvalidOperationException("Incomplete CN100 Daybreak reward table.");
    }

    internal static Dictionary<int,(uint Item,uint Count)[]> Display(SettlementCardRound round) =>
        round.DaybreakCounts.ToDictionary(p => p.Key,
            p => new (uint Item,uint Count)[] { (round.Rewards[p.Key],p.Value) });

    internal static JsonObject Stack(uint item,uint count) =>
        new() { ["dungeon"] = Dungeon, ["item"] = item, ["count"] = count };

    internal static bool Read(JsonNode? node,out uint item,out uint count)
    {
        item = count = 0;
        return node is JsonObject o && o["dungeon"] is JsonValue d &&
            d.TryGetValue<uint>(out var n) && n == Dungeon &&
            o["item"] is JsonValue i && i.TryGetValue(out item) &&
            o["count"] is JsonValue c && c.TryGetValue(out count) && Valid(item,count);
    }
}
