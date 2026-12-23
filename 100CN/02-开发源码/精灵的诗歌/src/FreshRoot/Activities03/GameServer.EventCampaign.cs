#nullable enable
using System;
using System.Linq;
namespace FreshRoot;

public sealed partial class GameServer
{
    // MOD-0004. Bind an accepted main quest or a level-appropriate ordinary map on entry.
    // No additional eligibility is persisted in the character or shared adventure data.
    private sealed record EventCampaignRun(int Character,int Level,long Entry,uint Dungeon,uint Quest)
    {
        internal bool Fought;
        internal bool Saved;
    }

    // Channel level bands are used only for this solo activity rule. The WDM
    // door and its prerequisites were already checked by the normal C16 path.
    // Never treat every level in a gate, or a quest-only variant, as eligible.
    private static bool SoloActivityMap(GameSession s,CharRow row)
    {
        if (s.SirocoChainQuest!=0 || s.ActiveDungeonRoute is {} route &&
            (route.Quest!=0 || route.Dungeon!=s.DungeonId)) return false;
        if (s.DungeonId==10)
            return row.Level is >=17 and <=23 && SkyCastleEntryReason(s,10,s.DungeonDifficulty)==null;
        if (StoryEntry.ForSelection(row,s.DungeonId) is not {} door || row.Level<door.Level ||
            door.Active.Length!=0) return false;
        return s.DungeonId switch
        {
            12 or 13 or 14 or 15 or 17 => door.Gate==185 && row.Level is >=17 and <=23,
            21 or 22 or 23 or 24 or 25 or 26 or 27 => door.Gate==4 && row.Level is >=24 and <=29,
            310 or 311 or 312 or 313 or 314 => door.Gate==39 && row.Level is >=87 and <=90,
            291100268 or 291100293 or 291100308 or 291100309 or 291100317 or 291100319 =>
                door.Gate==49 && row.Level is >=90 and <=95,
            _=>false
        };
    }

    private static string SoloActivityHint(int level) => level switch
    {
        >=17 and <=23 => "主线战斗图或解锁后的天空之城普通图也可计入。",
        >=24 and <=29 => "主线战斗图或解锁后的天帷巨兽普通图也可计入。",
        >=87 and <90 => "主线战斗图或已解锁的地轨中心普通图也可计入。",
        >=90 and <=95 => "主线战斗图或已解锁的哈林普通图（如全蚀市场）也可计入。",
        >=17 and <100 => "升级中的当前主线战斗图也可计入。",
        _=>""
    };

    private void BeginEventCampaign(GameSession s)
    {
        if (_store.PostgresUp || s.Selected is not {} row || s.Account!=row.AccountId) return;
        var clock=Clock03(s,row.Id);
        clock.Campaign=null;
        if (row.Level is <17 or >=100 || s.DungeonEnteredAt==default || s.SettlementPublished ||
            s.SpecialRunKind!=0 || s.SoulTournament!=null || s.MiangRun!=null ||
            s.GrowthRun!=null || s.AccelerationRun!=null || s.ForestRun!=null || s.Expedition!=null ||
            s.Land!=null || s.SanctuaryRun!=null || s.Neo!=null || s.DarkRun!=null ||
            StoryEntry.NoCombatExp(s.DungeonId)) return;
        if (SoloActivityMap(s,row))
        {
            clock.Campaign=new(row.Id,row.Level,s.DungeonEnteredAt.UtcTicks,s.DungeonId,0);
            return;
        }
        if (s.ActiveDungeonRoute is not {Quest:>0} route || route.Quest!=s.SirocoChainQuest ||
            route.Dungeon!=s.DungeonId || !IsOrdinaryStory(s) ||
            !QuestCatalog.ActiveCampaign(row,s.AcceptedQuests,route.Quest)) return;
        clock.Campaign=new(row.Id,row.Level,s.DungeonEnteredAt.UtcTicks,s.DungeonId,route.Quest);
    }

    private EventCampaignRun? EventCampaign(GameSession s)
    {
        if (s.Selected is not {} row || row.AccountId!=s.Account ||
            !_clocks03.TryGetValue(s,out var clock) || clock.Campaign is not {} run ||
            run.Character!=row.Id || run.Entry!=s.DungeonEnteredAt.UtcTicks ||
            run.Dungeon!=s.DungeonId || run.Quest!=s.SirocoChainQuest ||
            (s.ActiveDungeonRoute?.Quest??0)!=run.Quest ||
            s.ActiveDungeonRoute is {} route && route.Dungeon!=run.Dungeon ||
            s.SpecialRunKind!=0 || s.ForestRun!=null) return null;
        return run;
    }

    // C39 has already excluded duplicate defeats, NPC exits and scene removals.
    // Require a real hostile actor on the current map, not just an end-scene packet.
    private void MarkEventCampaignDefeat(GameSession s,uint actor)
    {
        if (s.Phase!="Dungeon" || s.SettlementPublished ||
            EventCampaign(s) is not {Fought:false} run ||
            Packets.IsExtendedFriend(s.MapId,actor) || run.Quest!=0 && !s.AcceptedQuests.Contains(run.Quest)) return;
        var mob=RoomMonstersFor(s).FirstOrDefault(m=>m.Item1==actor);
        if (mob.Item2 is 0 or KnightMonster03 or 56718 or 109011603 ||
            mob.Item4==5 || mob.Item5==1) return;
        run.Fought=true;
    }

    // Preserve the native level rules for every other map. Each caller keeps its
    // own event switch, caps, item conditions, pickup checks and receipt deduplication.
    private bool ActivityRecommended(GameSession s,CharRow row,bool clear)
    {
        var run=EventCampaign(s);
        if (AdventureRules.RecommendedDungeon(s.DungeonId,run?.Level??row.Level)) return true;
        if (run is not {Fought:true} || run.Character!=row.Id) return false;
        return clear ? s.SettlementPublished && run.Saved :
            s.Phase=="Dungeon" && (run.Quest==0 || run.Saved || s.AcceptedQuests.Contains(run.Quest));
    }

    // The roaming knight is never injected into a real quest route.
    private bool KnightActivityMap(GameSession s,CharRow row) =>
        s.SirocoChainQuest==0 && (AdventureRules.RecommendedDungeon(s.DungeonId,row.Level) ||
            EventCampaign(s) is {Quest:0});
}
