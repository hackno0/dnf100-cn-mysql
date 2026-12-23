#nullable enable annotations
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json.Nodes;

namespace FreshRoot;

internal static partial class WatcherDungeons
{
    internal sealed record Route(int Weight, SirocoQuestChain.Layout Layout);
    internal sealed record Run(int Character, Guid Token, SirocoQuestChain.Layout Layout)
    {
        internal WatcherPursuit? Pursuit { get; set; }
        internal int PursuitLeft { get; set; }
    }

    internal static bool Handles(uint dungeon) => dungeon is CharStore.WatcherDungeon or CharStore.EndDungeon;

    internal static Run? Plan(CharRow row, uint dungeon, int difficulty, Random random, bool privilege=false, ActivityControl? activities=null, bool ringStone=false)
    {
        if (!Handles(dungeon) || !CharStore.CanEnterWatcher(row, dungeon, difficulty, privilege,activities,ringStone)) return null;
        var routes = Routes.Where(r => r.Layout.Dungeon == dungeon).ToArray();
        int roll = random.Next(routes.Sum(r => r.Weight));
        foreach (var route in routes)
        {
            if (roll < route.Weight) return new Run(row.Id, Guid.NewGuid(), route.Layout);
            roll -= route.Weight;
        }
        return null;
    }

    internal static bool Matches(CharRow row, Run? run)
    {
        if (run == null || run.Character != row.Id || run.Token == Guid.Empty) return false;
        var active = JsonNode.Parse(row.StateJson)!["watcher_visit"] as JsonObject;
        return active?["token"]?.GetValue<string>() == run.Token.ToString("N") &&
            active["dungeon"]?.GetValue<uint>() == run.Layout.Dungeon &&
            active["maze"]?.GetValue<byte>() == run.Layout.Maze;
    }

    internal static bool InRoom(GameSession s) =>
        s.Selected != null && s.Selected.AccountId == s.Account && s.WatcherRun is { } run &&
        run.Layout == s.ActiveDungeonRoute && run.Layout.Dungeon == s.DungeonId &&
        run.Layout.Rooms.Any(r => r.Id == s.MapId) && Matches(s.Selected, run);

    // Each nonempty cell in these twelve PVF layouts connects to its
    // orthogonal neighbours. No phase change jumps across unvisited rooms.
    internal static bool CanMove(GameSession s, SirocoQuestChain.Room target)
    {
        if (!InRoom(s) || s.SettlementStarted) return false;
        var here = s.WatcherRun!.Layout.Rooms.Single(m => m.Id == s.MapId);
        if (Math.Abs(here.X - target.X) + Math.Abs(here.Y - target.Y) != 1 ||
            !s.WatcherRun.Layout.Rooms.Contains(target)) return false;
        int count = Packets.RoomMonsterCount(here.Id);
        return count == 0 || s.KilledByMap.TryGetValue(here.Id, out var kills) &&
            Packets.ClearedEnemyCount(here.Id, kills) == count;
    }

    internal static bool Won(GameSession s)
    {
        if (!InRoom(s) || s.MapId != s.WatcherRun!.Layout.Boss ||
            !s.KilledByMap.TryGetValue(s.MapId, out var kills)) return false;
        int count = Packets.RoomMonsterCount(s.MapId);
        if (count == 0 || Packets.ClearedEnemyCount(s.MapId, kills) != count) return false;
        uint enemy = s.MapId switch
        {
            100003443 or 100003444 or 100003445 => 109013264,
            100003452 => 109013263,
            100003473 or 100003503 => 109013262,
            _ => 0
        };
        return enemy != 0 && kills.Any(a => a <= ushort.MaxValue &&
            Packets.TryGetRoomMonster(s.MapId, (ushort)a, out var id, out _, out _) && id == enemy);
    }

    internal static bool GuaranteedEpic(uint map, uint monster) =>
        map is 100003473 or 100003503 && monster == 109013262;

    internal static List<DungeonGroundDrop> GroundDrops(GameSession s, ushort actor)
    {
        var result = new List<DungeonGroundDrop>();
        if (!InRoom(s) || !Packets.TryGetRoomMonster(s.MapId, actor, out uint code, out _, out _))
            return result;
        void Add(long item, int count)
        {
            ushort scene = checked((ushort)(500 + s.GroundDrops.Count));
            uint key = 10000u + scene;
            var drop = new DungeonGroundDrop(key, scene, item, count, s.MapId);
            s.GroundDrops.Add(key, drop);
            result.Add(drop);
        }
        if (GuaranteedEpic(s.MapId, code)) Add(DungeonRewards.RollWisdomEquipment(mythic: false), 1);
        // Three distinct guardian codes have the same 100% independent row.
        if (code is 109013262 or 109013263 or 109013264) Add(CharStore.SpiritStone, 3);
        if (code == 109013274)
        {
            // independent_drop.etc has five independent rows for this object.
            int count = 7;
            foreach (int rate in new[] { 700000, 300000, 100000, 100000 })
                if (Random.Shared.Next(1000000) < rate) count++;
            Add(10312874, count);
        }
        return result;
    }
}

public sealed partial class CharStore
{
    private const uint WatcherQuest = 12483;
    internal static bool CanEnterWatcher(CharRow row, uint dungeon, int difficulty, bool privilege=false, ActivityControl? activities=null, bool ringStone=false) =>
        row != null && WatcherDungeons.Handles(dungeon) && difficulty == 0 && row.Level >= 100 &&
        GetCompletedQuests(row).Contains(WatcherQuest) && (GmPanelRates.FreeFatigue || GetFatigue(row) >= 1) &&
        PlanGuideCost(row, dungeon, privilege,activities,ringStone) != null;

    internal CharRow? EnterWatcher(CharRow row, WatcherDungeons.Run run, int difficulty, bool privilege=false,
        ActivityControl? activities=null, bool ringStone=false,bool allowPursuit=false)
    {
        if (run == null || run.Token == Guid.Empty || row.Id != run.Character ||
            !WatcherDungeons.Routes.Any(r => r.Layout == run.Layout)) return null;
        var now = DateTimeOffset.UtcNow;
        var current = row with { StateJson = NormalizeFatigueState(row.StateJson, now) };
        if (!CanEnterWatcher(current, run.Layout.Dungeon, difficulty, privilege,activities,ringStone)) return null;
        string? paid = PlanGuideCost(current, run.Layout.Dungeon, privilege,activities,ringStone);
        if (paid == null) return null;
        var root = JsonNode.Parse(ChargeFatigueInState(paid, WisdomFatigue, now).State)!.AsObject();
        string token = run.Token.ToString("N");
        if (root["watcher_visit"]?["token"]?.GetValue<string>() == token) return null;
        root["watcher_visit"] = new JsonObject
        {
            ["token"] = token,
            ["dungeon"] = run.Layout.Dungeon,
            ["maze"] = run.Layout.Maze,
            ["credited"] = new JsonObject()
        };
        var boost=allowPursuit ? PlanWatcherCharge(root,run.Layout.Dungeon,now,activities) : default;
        var saved=CommitCharacterState(row,root.ToJsonString());
        if (saved!=null)
        {
            run.Pursuit=boost.Potion;
            run.PursuitLeft=boost.Left;
        }
        return saved;
    }

    // A room slot is unique only within a map. A replayed report cannot
    // award points a second time, even after a state reload.
    internal CharRow? CreditWatcherKill(CharRow row, WatcherDungeons.Run run, uint map, ushort actor)
    {
        if (!WatcherDungeons.Matches(row, run) || !run.Layout.Rooms.Any(r => r.Id == map) ||
            !Packets.TryGetRoomMonster(map, actor, out uint monster, out _, out _) ||
            Packets.IsExtendedFriend(map, actor)) return null;
        int points = run.Layout.Dungeon == WatcherDungeon ? WatcherDungeons.Points(monster) : 0;
        if (points == 0 && monster != 109013274 && !WatcherDungeons.GuaranteedEpic(map, monster)) return row;
        var root = JsonNode.Parse(row.StateJson)!.AsObject();
        if (root["watcher_visit"]?["credited"] is not JsonObject credited) return null;
        string key = map + "/" + actor;
        if (credited.ContainsKey(key)) return null;
        int before = ReadWatcherGauge(root);
        if (before < 0) return null;
        if (points != 0) root["watcher_gauge"] = Math.Min(WatcherCap, before + points);
        credited[key] = true;
        return CommitCharacterState(row, root.ToJsonString());
    }
}
