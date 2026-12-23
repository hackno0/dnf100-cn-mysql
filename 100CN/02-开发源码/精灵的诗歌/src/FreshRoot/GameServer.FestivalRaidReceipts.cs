#nullable enable
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json.Nodes;
using System.Threading.Tasks;

namespace FreshRoot;

public sealed partial class CharStore
{
    private const string FestivalRaidEntry = "festival_raid_entry_v1";
    internal sealed record FestivalRaidTally(int Tree=0,int Journey=0);

    // Under _gate. Keep the win, its eligibility and the entry stamp in the
    // same local save as the card, including any already reserved song quota.
    private bool PlanFestivalRaid(GameSession s,CharRow row,JsonObject root,DateTimeOffset now,
        int missionWeek,ref AdventureAccount? booked)
    {
        if(PostgresUp || row.AccountId!=s.Account || s.DungeonEnteredAt==default ||
           !GameServer.FestivalRaidCleared(s,row))return false;
        long entry=s.DungeonEnteredAt.UtcTicks;
        if(root[FestivalRaidEntry] is JsonArray {Count:3} last && last[0] is JsonValue v &&
           v.TryGetValue<long>(out long previous) && previous>=entry)return false;
        var enabled=ActivityControl.VisibleEventIds(ActivitySwitches.Read());
        bool tree=enabled.Contains((ushort)4182),journey=row.Level>=1 && enabled.Contains((ushort)389);
        int week=FestivalRules.ThursdayWeek(now);
        // Remember a closed event too. A retry may see different GM settings.
        root[FestivalRaidEntry]=new JsonArray(entry,week,(tree ? 1 : 0) | (journey ? 2 : 0));
        CreditRaidWeek(s,row,root,now,missionWeek);
        if(!tree && !journey)return true;
        var data=booked ?? AdventureData(row.AccountId);
        var totals=data.FestivalRaidWins==null ? new Dictionary<int,FestivalRaidTally>() :
            new Dictionary<int,FestivalRaidTally>(data.FestivalRaidWins);
        var prior=totals.GetValueOrDefault(week) ?? new();
        totals[week]=new(tree && prior.Tree is >=0 and <2 ? prior.Tree+1 : prior.Tree,
            journey && prior.Journey is >=0 and <int.MaxValue ? prior.Journey+1 : prior.Journey);
        booked=data with {FestivalRaidWins=totals};
        return true;
    }

    internal KeyValuePair<int,FestivalRaidTally>[] RaidFestivalTotals(string account)
    {
        lock(_gate)return _file.AdventureAccounts.GetValueOrDefault(account)?.FestivalRaidWins?.ToArray() ?? [];
    }
}

public sealed partial class GameServer
{
    // TreeUsed includes this week's wins earned before receipts were introduced.
    private sealed record AppliedRaidWins(int Tree=0,int Journey=0,int TreeUsed=0);
    private sealed partial record Festival
    {
        public Dictionary<int,AppliedRaidWins>? FestivalRaidApplied { get; init; }
    }

    // Project only missing counters. Never replay a flip, a jewel use or a claim.
    // The checkpoint is committed with the two event books, so a failed commit
    // leaves the exact same delta for the next town entry on any character.
    private async Task SyncFestivalRaidReceiptsAsync(GameSession s)
    {
        if(_store.PostgresUp || !CurrentPlayer(s) || s.Selected is not {} row || row.AccountId!=s.Account)return;
        var receipts=_store.RaidFestivalTotals(row.AccountId);
        if(receipts.Length==0)return;
        var state=await EnsureAuctionStateAsync();
        await _auctionLock.WaitAsync();
        try
        {
            if(!CurrentPlayer(s) || s.Selected?.Id!=row.Id || s.Account!=row.AccountId)return;
            var old=ReadFestival(state,row.AccountId);
            var tree=old.Tree;
            var journey=old.Journey;
            var applied=old.FestivalRaidApplied==null ? new Dictionary<int,AppliedRaidWins>() :
                new Dictionary<int,AppliedRaidWins>(old.FestivalRaidApplied);
            int day=FestivalDay(DateTimeOffset.UtcNow),week=(day-3)/7;
            bool changed=false,notify=false;
            foreach(var (earned,total) in receipts.OrderBy(p=>p.Key))
            {
                if(earned<=0 || earned>week || total==null)continue;
                var prior=applied.GetValueOrDefault(earned) ?? new();
                var next=prior;
                if(total.Tree>prior.Tree && total.Tree<=2 && prior.Tree>=0 && prior.TreeUsed is >=0 and <=2 &&
                    tree.RaidWeek is >=0 and <=2 && tree.RaidAll>=0)
                {
                    if(tree.Week<earned)tree=tree.At(earned*7+3);
                    int used=tree.Week==earned ? Math.Max(prior.TreeUsed,tree.RaidWeek) : prior.TreeUsed;
                    int add=Math.Min(2-used,total.Tree-prior.Tree);
                    if(tree.RaidAll<=int.MaxValue-add)
                    {
                        tree=tree with {RaidAll=tree.RaidAll+add,RaidWeek=tree.Week==earned ? used+add : tree.RaidWeek};
                        next=next with {Tree=total.Tree,TreeUsed=used+add};
                    }
                }
                if(total.Journey>prior.Journey && prior.Journey>=0 && journey.Day<=day &&
                    journey.Progress is {Length:12} && journey.Taken is {Length:12} && journey.Version<long.MaxValue)
                {
                    int add=total.Journey-prior.Journey;
                    var j=journey.At(day);
                    int weekly=earned==j.Week ? add : 0;
                    if(j.WeekRaids>=0 && j.WeekRaids<=int.MaxValue-weekly &&
                        j.Progress[9]>=0 && j.Progress[9]<=long.MaxValue-add)
                    {
                        long[] progress=[..j.Progress];
                        progress[9]+=add;
                        journey=j with {WeekRaids=j.WeekRaids+weekly,Progress=progress,Version=j.Version+1};
                        next=next with {Journey=total.Journey};
                        notify=true;
                    }
                }
                if(next==prior)continue;
                applied[earned]=next;
                changed=true;
            }
            if(!changed)return;
            var change=BeginAuctionChange(state);
            change.Added.Festivals[row.AccountId]=old with
                {Tree=tree.At(day),Journey=journey,FestivalRaidApplied=applied};
            if(!CommitAuctionChange(state,change))
                _log.Write($"festival-raid-progress-save-deferred char={row.Id}");
            else if(notify)MarkJourneyChange(s,row.Id);
        }
        finally { _auctionLock.Release(); }
    }
}
