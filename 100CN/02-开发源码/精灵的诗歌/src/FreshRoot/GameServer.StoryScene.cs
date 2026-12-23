#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using System.Threading.Tasks;

namespace FreshRoot;

// CN100 quest connection, .dgn clear condition, .map and final .act/.cmt.
// The scene room may be on a second layer of the same square. Neither a
// timer nor a persisted ready flag is evidence of a scene in this entry.
internal sealed record StoryScene(uint Quest, uint Dungeon, uint Map, uint Object,
    uint Cinematic = 0, uint Fight = 0, uint ExitLayer = 0,
    uint Terminal = 0, uint Trigger = 0)
{
    private static readonly Dictionary<uint,StoryScene> Scenes = new()
    {
        [3214] = new(3214,26,53536,80459),        // 224 -> custom 0 -> destroy
        [3260] = new(3260,153,70107,69291),       // dummy1.act, independent of the two hunts
        [3272] = new(3272,33,70147,69292,420),
        [3447] = new(3447,7156,70185,69292),      // dummy2.act ends 2001
        [3449] = new(3449,7157,70350,69292,Fight:70192), // 2002 changes map, 2003 ends
        [3599] = new(3599,96,76114,0,2406),
        [3858] = new(3858,193,70487,69292,2710,70484),
        [3984] = new(3984,312,76979,0,2843,ExitLayer:76989), // 74652 die cinematic
        [3987] = new(3987,312,76997,85194,2845),  // 2845 removes both actors, then 85194
        [3991] = new(3991,313,77037,0,2863,ExitLayer:77038), // last scene is CHANGE MAP
        [4861] = new(4861,5114,312203,0,2910),
        [4862] = new(4862,5114,312205,0,2911),
        [4863] = new(4863,5114,312207,0,2912),
        [6209] = new(6209,PreyStoryTower.Dungeon,292106194,0,Fight:PreyStoryTower.Fight),
        [6210] = new(6210,PreyStoryTower.Dungeon,292106200,0),
        // 12902 is only the opening. Jet's death starts 12903, which
        // removes the display dummy last. 12923 ends with the same code.
        [12384] = new(12384,100000618,100002276,0,Terminal:75099,Trigger:109012420),
        [12394] = new(12394,100000624,100002324,0,Terminal:75099),
        // 12969 changes layers at 100003309. Only 12998 on 347 clears.
        [12421] = new(12421,100002482,100003347,0,Terminal:75099)
    };

    internal static StoryScene? For(uint quest) => Scenes.GetValueOrDefault(quest);
    internal bool InScene(uint map) => map == Map || (ExitLayer != 0 && map == ExitLayer);

    private bool OnRoute(GameSession s) =>
        s.ActiveDungeonRoute is { } route && route.Quest == Quest && route.Dungeon == Dungeon &&
        s.SirocoChainQuest == Quest && s.DungeonId == Dungeon;

    private bool BattleFinished(GameSession s) =>
        Fight == 0 || GameServer.StoryRoomCleared(s,Fight);

    internal bool CanReportCinematic(GameSession s) =>
        Cinematic != 0 && OnRoute(s) && InScene(s.MapId) &&
        s.Phase is "Dungeon" or "DungeonSelect" && BattleFinished(s);

    internal bool IsObject(GameSession s, uint code) =>
        Object != 0 && Object == code && OnRoute(s) && s.MapId == Map;

    internal bool ActorRoom(GameSession s) =>
        Terminal != 0 && OnRoute(s) && (s.MapId == Map || (Quest == 12421 && s.MapId == 100003309));

    private bool TerminalRemoved(GameSession s)
    {
        if (Terminal == 0 || s.MapId != Map || !s.KilledByMap.TryGetValue(Map,out var removed)) return false;
        // The full CN100 room table replaces the old fallback on load.
        // Look up the real placement sent in N29, never an index from a CMT.
        bool terminal = false, trigger = Trigger == 0;
        foreach (var actor in Packets.BaseRoomMonsters(Map))
        {
            if (!removed.Contains(actor.Item1)) continue;
            if (actor.Item2 == Terminal) terminal = true;
            if (actor.Item2 == Trigger) trigger = true;
        }
        return terminal && trigger;
    }

    private bool Ended(GameSession s) =>
        OnRoute(s) && (InScene(s.MapId) || (Fight != 0 && s.MapId == Fight)) && BattleFinished(s) &&
        (TerminalRemoved(s) ||
         (Object != 0 && s.DestroyedQuestObjects.ContainsKey((Map,Object))) ||
         (Cinematic != 0 && s.StoryCinematicQuest == Quest) ||
         (Quest is 6209 or 6210 && PreyStoryTower.AtEnding(s)) ||
         // 312203/5/7.act removes exactly 70216 at the end of 2910/11/12.
         (Quest is 4861 or 4862 or 4863 && StoryBoss.Defeated(s,Map)));

    internal static bool EndConfirmed(GameSession s) =>
        For(s.SirocoChainQuest) is { } scene ? scene.Ended(s) :
        QuestObjects.AllowsClear(s) && GameServer.StoryRoomCleared(s,s.MapId) && StoryFullClear.CanSettle(s);
}

public sealed partial class GameServer
{
    // On a skipped scene, C39 may precede C37. Record only the actual
    // removal for this visit. RecordStoryRoomAsync runs again on C37.
    private async Task<bool> HandleStorySceneActorAsync(Stream stream, GameSession s, byte[] body)
    {
        if (StoryScene.For(s.SirocoChainQuest) is not { Terminal: > 0 } scene ||
            !scene.ActorRoom(s) || body.Length < 4) return false;
        uint actor = BitConverter.ToUInt32(body,0);
        if (actor > ushort.MaxValue ||
            !Packets.TryGetRoomMonster(s.MapId,(ushort)actor,out uint code,out _,out _)) return false;
        if (!CurrentPlayer(s) || s.SpecialRunKind!=0 || s.Phase is not ("Dungeon" or "DungeonSelect") ||
            s.PlayerDead || !s.AcceptedQuests.Contains(scene.Quest) ||
            SirocoQuestChain.CurrentRoom(s.ActiveDungeonRoute!,s)==null ||
            !AwakeningTrial.DeathFrame(body)) return true;
        byte reason = body[68+14*body[30]];
        bool prop = code == scene.Terminal || scene.Quest == 12421 || Packets.IsExtendedFriend(s.MapId,actor);
        // Real enemies in the fight retain ordinary combat credit. An
        // actor removed by the scene cannot grant a kill, drops or XP.
        if (!prop && reason == 0) return s.SettlementStarted || s.SettlementPublished;
        if (reason is not (0 or 7)) return true;
        if (!s.KilledByMap.TryGetValue(s.MapId,out var removed))
            s.KilledByMap[s.MapId] = removed = new();
        if (!s.SettlementStarted && !s.SettlementPublished) removed.Add(actor);
        if (!removed.Contains(actor)) return true;
        await SendAsync(stream,s,0,38,Packets.GroundDeath((ushort)actor,0,[]),"story-scene-removed38");
        if (s.Phase=="Dungeon") await FinishStorySceneAsync(stream,s,scene);
        return true;
    }

    private async Task<bool> HandleStorySceneObjectAsync(Stream stream,GameSession s,uint code,byte[] body)
    {
        if (StoryScene.For(s.SirocoChainQuest) is not { } scene || !scene.IsObject(s,code)) return false;
        if (!QuestObjects.IsObjectReport(body) || s.Phase != "Dungeon" || !CurrentPlayer(s) ||
            s.SettlementStarted || s.SettlementPublished || !s.AcceptedQuests.Contains(scene.Quest)) return true;

        // The same report may be repeated if saving the objective failed.
        // Never pass a passive object to the actor, loot or XP paths.
        s.DestroyedQuestObjects[(s.MapId,code)] = 1;
        await FinishStorySceneAsync(stream,s,scene);
        return true;
    }

    private async Task FinishStorySceneAsync(Stream stream,GameSession s,StoryScene scene)
    {
        if (s.Phase != "Dungeon" || !CurrentPlayer(s) || s.SettlementStarted || s.SettlementPublished ||
            !s.AcceptedQuests.Contains(scene.Quest) || (scene.Terminal!=0 && s.PlayerDead)) return;
        // 6209: its QST clears room 292106195. The DGN closes later
        // at 292106194. Preserve the map credit even if the player exits.
        bool mapOnly = scene.Quest == 6209 && s.MapId == PreyStoryTower.Fight &&
            s.DungeonId == PreyStoryTower.Dungeon && s.SirocoChainQuest == 6209 &&
            s.ActiveDungeonRoute is { Quest:6209, Dungeon:PreyStoryTower.Dungeon } &&
            PreyStoryTower.FightFinished(s);
        if (!mapOnly && !StoryScene.EndConfirmed(s)) return;

        var before = s.Selected!;
        // 3260 needs 15 + 10 actual kills. The ending object closes the
        // dungeon but does not give any of those kills or finish the hunts.
        if (scene.Quest != 3260 && CharStore.QuestRemaining(before,scene.Quest) != 0)
        {
            var ready = _store.SetWisdomReady(before,scene.Quest,true);
            if (ready == null) return;
            ApplyTicketRow(s,ready);
            await SendAsync(stream,s,0,561,Packets.ActiveQuestList(
                QuestCatalog.EffectiveAccepted(ready,s.AcceptedQuests),ready),"story-scene561");
        }
        if (mapOnly) return;
        s.SettlementStarted = true;
        await SendAsync(stream,s,0,31,new byte[1],"story-scene-clear31");
    }
}
