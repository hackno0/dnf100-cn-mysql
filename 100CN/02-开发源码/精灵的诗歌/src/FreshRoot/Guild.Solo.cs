namespace FreshRoot;

// MOD-0008, optional at source integration. The ordinary NPC, cost, role
// permissions, settlement, reward periods and limits belong to FIX-0024.
internal static partial class GuildCN
{
    static partial void SoloRules(ref int level,ref int fame,ref int bonus)
    {
        level=10;
        fame=0;
        // Opt in to one real recommended clear. 1.5x is the original
        // lowest member-party multiplier from guild_renewal2_73.
        bonus=5;
    }
    // The first listed recommended dungeon starts at 25. Before that
    // allow a completed main quest dungeon, with its actual ending checked.
    static partial void ExtraSoloClear(GameSession run,int level,ref bool valid)
    {
        if(level is <10 or >=25 || run.PlayerDead || run.ActiveDungeonRoute is not {Quest:>0} route ||
            route.Quest!=run.SirocoChainQuest || route.Dungeon!=run.DungeonId ||
            !run.AcceptedQuests.Contains(route.Quest) || !SirocoQuestChain.IsEndRoom(route,run.MapId))return;
        valid=StoryScene.EndConfirmed(run);
    }
}
