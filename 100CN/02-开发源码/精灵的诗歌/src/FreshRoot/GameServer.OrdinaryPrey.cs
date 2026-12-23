using System;
using System.Collections.Generic;
using System.Linq;

namespace FreshRoot;

// CN100 亚瑟的普通普雷 WDM 203。复用原 15 张图和首领，不创建团队攻坚局。
internal static class OrdinaryPrey
{
    internal const uint Town = 118;
    internal static bool Access(CharRow row)
    {
        if (row.Level < 95) return false;
        var done = QuestCatalog.EffectiveCompleted(row);
        return done.Contains(6211u) || done.Contains(6219u);
    }

    internal static EpicQuests.Entry Entry(uint id)
    {
        var map = SpecialDungeons.PreyFiendWarLayouts.Value.Single(d => d.Id == id);
        var cells = map.Rooms.Select(m => new SirocoQuestChain.Room(m.Id, m.X, m.Y, false)).ToArray();
        return new(id, 95, 2, 10, [], [new(0, id, map.First, map.Boss, 0, cells, 0)]);
    }

    internal static bool OnRoute(GameSession s) =>
        s.SpecialRunKind == 0 && s.Prey == null && s.PreDungeonTown == Town && s.PreDungeonArea == 0 &&
        PreyRun.PathFor(s.DungeonId) == PreyRun.Route.Normal &&
        s.ActiveDungeonRoute?.Dungeon == s.DungeonId;

    internal static bool CanMove(GameSession s, byte[] body)
    {
        if (body.Length is not (64 or 100) || body[10] != 0 || s.Phase != "Dungeon" ||
            s.PlayerDead || s.SettlementStarted || s.SettlementPublished ||
            SirocoQuestChain.CurrentRoom(s.ActiveDungeonRoute, s) is not {} here ||
            Math.Abs(here.X - body[0]) + Math.Abs(here.Y - body[1]) != 1) return false;
        s.KilledByMap.TryGetValue(s.MapId, out var dead);
        return Packets.BaseRoomMonsters(s.MapId)
            .All(m => PreyRun.IsScenery(m.Item2) || dead?.Contains(m.Item1) == true);
    }
}

public sealed partial class GameServer
{
    private bool AtOrdinaryPrey(GameSession s, uint id) =>
        PreyRun.PathFor(id) == PreyRun.Route.Normal && s.Phase == "Town" &&
        s.Town == OrdinaryPrey.Town && s.Area == 0 && s.SpecialRunKind == 0 && s.PartyId == 0 &&
        s.SpecialRunPartyId == 0 && s.Prey == null && !IsSpecialChannel(s, 114) &&
        CurrentPlayer(s) && OrdinaryPrey.Access(s.Selected);
}
