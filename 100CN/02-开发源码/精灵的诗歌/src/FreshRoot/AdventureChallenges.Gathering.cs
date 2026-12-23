#nullable enable
using System;
using System.Collections.Generic;
using System.Linq;

namespace FreshRoot;

// Only the gate for the original five-room 魔界竞技场 may submit a win.
// Daily rosters are separate from the account's three weekly rewards.
internal sealed partial class ChallengeLedger
{
    public Dictionary<int,HashSet<int>> GatheringTeams { get; set; } = new();
    public int GatheringWeek { get; set; }
    public int GatheringStreak { get; set; }

    // DateOnly.DayNumber starts on Monday. AdventureServiceDay already applies 06:00.
    private static int TournamentWeek(int day) => (day-3)/7;
    internal int GatheringStreakAt(int day) =>
        GatheringWeek>0 && GatheringWeek>=TournamentWeek(day)-1 ? GatheringStreak : 0;

    internal int GatheringCount(int day) => GatheringTeams.GetValueOrDefault(day)?.Count ?? 0;
    internal int GatheringUsed(int day) => GatheringTeams
        .Where(pair=>TournamentWeek(pair.Key)==TournamentWeek(day)).Sum(pair=>pair.Value.Count);

    internal string? GatheringDenied(int day,int captain)
    {
        if (captain<=0 || day<=0) return "队长资料无效。";
        if (GatheringUsed(day)>=3) return "本周三次奖励已领完，周四早上 6 点刷新。";
        if (GatheringTeams.TryGetValue(day,out var team) && team.Contains(captain))
            return "该角色今天已带队通关，请切换到同账号其他角色。";
        return null;
    }

    internal bool RecordGathering(int day,int captain,int today)
    {
        int week=TournamentWeek(day), now=TournamentWeek(today);
        // A fight may span a reset. Charge the week and day of its own entry.
        if (day>today || week<now-1 || GatheringDenied(day,captain)!=null) return false;
        foreach (int old in GatheringTeams.Keys.Where(d=>TournamentWeek(d)<now-1).ToArray())
            GatheringTeams.Remove(old);
        if (!GatheringTeams.TryGetValue(day,out var team)) GatheringTeams[day]=team=new();
        if (!team.Add(captain)) return false;
        Dirty=true;
        if (team.Count==3 && week>GatheringWeek)
        {
            GatheringStreak=GatheringWeek==week-1 ? GatheringStreak+1 : 1;
            GatheringWeek=week;
        }
        foreach (var rule in ChallengeCatalog.Rules)
            if (rule.Kind=="evildom war clear" && rule.Category==2008 && rule.Main==3)
                Observe(rule,GatheringStreakAt(today));
        return true;
    }
}
