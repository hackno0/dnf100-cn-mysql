#nullable enable
using System.IO;
using System.Linq;
using System.Threading.Tasks;

namespace FreshRoot;

// CN100 centerofnightsskyscraper.dgn. The hidden actor is team 0,
// not a combat kill. The two quests use different mazes and placements.
internal static class PreyStoryTower
{
    internal const uint Dungeon = 291100374;
    internal const uint Fight = 292106195;
    internal const uint Hidden = 107009977;

    private static bool Removed(GameSession s,uint map,uint actor) =>
        s.KilledByMap.TryGetValue(map,out var dead) && dead.Contains(actor);

    internal static bool FightFinished(GameSession s) =>
        Removed(s,Fight,429) && Packets.BaseRoomMonsters(Fight).Any(m =>
            m.Item1 == 429 && m.Item2 == 107009966 && m.Item4 == 3);

    internal static bool AtEnding(GameSession s) =>
        s.DungeonId == Dungeon && s.SpecialRunKind == 0 &&
        (s.SirocoChainQuest,s.MapId) switch
        {
            (6209,292106194) => FightFinished(s) && Removed(s,292106194,425),
            (6210,292106200) => Removed(s,292106200,419) &&
                s.Selected != null && EpicQuests.HuntRemaining(s.Selected,6210) == 0,
            _ => false
        };
}

public sealed partial class GameServer
{
    // Called after the normal C39 actor lookup and duplicate check, before
    // recording death, so a failed write leaves the report retryable.
    private async Task<bool> AllowTowerRemovalAsync(Stream stream,GameSession s,uint actor,byte[] body)
    {
        if ((s.MapId,actor) is not ((292106194,425) or (292106200,419))) return true;
        uint quest = s.MapId == 292106194 ? 6209u : 6210u;
        if (body.Length < 6 || !CurrentPlayer(s) || s.Phase != "Dungeon" || s.SpecialRunKind != 0 ||
            s.SettlementStarted || s.SettlementPublished || s.DungeonId != PreyStoryTower.Dungeon ||
            s.ActiveDungeonRoute is not { } route || route.Quest != quest || s.SirocoChainQuest != quest ||
            route.Dungeon != s.DungeonId || !s.AcceptedQuests.Contains(quest) ||
            !Packets.IsExtendedFriend(s.MapId,actor) ||
            !Packets.BaseRoomMonsters(s.MapId).Any(m =>
                m.Item1 == actor && m.Item2 == PreyStoryTower.Hidden && m.Item4 == 3)) return false;

        // 109034912 sets 'die' once 107009966 is gone. On returning to
        // (3,0), 109034911 runs CMT 3110 which removes 107009977.
        if (quest == 6209) return PreyStoryTower.FightFinished(s);

        // 109034929 -> 3112.act -> rooftopout.cmt, monster slot 0.
        // [IS REWARD] 0: apply only 6210's own objective. Do not credit
        // ordinary hunts, collections, character XP, ground drops or events.
        var result = _store.RecordEpicHuntKill(s.Selected,s.DungeonId,PreyStoryTower.Hidden,
            s.DungeonDifficulty,1,true,onlyQuest:6210);
        if (result.Row == null || EpicQuests.HuntRemaining(result.Row,6210) != 0) return false;
        if (result.Changed)
        {
            ApplyTicketRow(s,result.Row);
            await SendAsync(stream,s,0,561,Packets.ActiveQuestList(
                QuestCatalog.EffectiveAccepted(result.Row,s.AcceptedQuests),result.Row),"tower-hunt561");
        }
        return true;
    }
}
