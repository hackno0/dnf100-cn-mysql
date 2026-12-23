#nullable enable
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;

namespace FreshRoot;

public sealed partial class CharStore
{
    internal static AuctionEdit? PayDarkEntry(CharRow row,DarkDimensionCN.Run run,
        DateTimeOffset now,ActivityControl activities)
    {
        if (row.Id!=run.Character || row.Level<100 || !QuestCatalog.EffectiveCompleted(row).Contains(12217u))
            return null;
        int cost=run.Source.Fatigue;
        int before=GetFatigueAt(row,now);
        if (cost<0 || before<GmPanelRates.Cost(cost)) return null;
        var charge=ChargeFatigueInState(row.StateJson,cost,now);
        // Used is cumulative for the day. Compare only this entry's debit.
        if (before-charge.Remaining!=GmPanelRates.Cost(cost)) return null;
        var pending=EpicQuests.OnEntry(row,run.Route.Dungeon,run.Source.Difficulty,activities);
        var state=pending.Count==0 ? charge.State :
            WithAcceptedQuests(charge.State,GetAcceptedQuests(row).Union(pending).ToList());
        return new(row,row with { StateJson=state });
    }
}

public sealed partial class GameServer
{
    private sealed partial record Festival
    {
        public DarkBook Dark { get; init; } = new();
    }

    private sealed record DarkBook
    {
        public int Day { get; init; } = -1;
        public int Guard { get; init; }
        public Guid OpenEntry { get; init; }
        public Guid LastClear { get; init; }
        public int AwardWeek { get; init; } = -1;
        public uint MailedFloors { get; init; }
        public int WindowWeek { get; init; } = -1;
        public int WindowMinute { get; init; } = -1;
        public int Completed { get; init; }
        public int WindowCharacter { get; init; }
        public Dictionary<long,DarkHistory> Characters { get; init; } = new();
        public Dictionary<int,DarkRound> Rounds { get; init; } = new();
        public DarkBook? On(int day)
        {
            if (day<Day || Guard is <0 or >300 || Guard%5!=0) return null;
            // No retroactive recovery before the account's first dated record.
            // Apply today's 150 once and carry over only actually saved points.
            int days=Day<0 ? 1 : Math.Min(2,day-Day);
            return this with { Day=day,Guard=Math.Min(300,Guard+150*days) };
        }
    }

    private sealed record DarkHistory(int Day,int Traces,int Week,int Best,
        uint ClearedFloors,long Contribution,int Sequence=-1);

    private static (int Week,DarkDimensionCN.Transition Phase) DarkClock(DateTimeOffset now)
    {
        // 保留每周领取分区，原表的狩猎状态全天可用。
        return ((FestivalDay(now)-3)/7,DarkDimensionCN.Schedule.First(x=>x.State=="hunt_worldboss"));
    }

    private bool DarkChannel(GameSession s) =>
        LoginChannelType(s)==71 && IsSpecialChannel(s,104);

    private bool DarkShip(GameSession s) =>
        !_store.PostgresUp && DarkChannel(s) && VisibleTogether(2552) &&
        s.Selected is { Level: >=100 } row && s.Account==row.AccountId &&
        QuestCatalog.EffectiveCompleted(row).Contains(12217u);

    private bool AtDarkGate(GameSession s) =>
        s.Phase=="Town" && CurrentPlayer(s) && DarkShip(s) &&
        s.Town==79 && s.Area==1 && s.PartyId==0 && s.SpecialRunKind==0 && s.SpecialRunPartyId==0;

    private sealed record DarkEntry(DarkDimensionCN.Run Run,CharRow After);

    // Persist the selected run and the entry cost in the same existing
    // account transaction. No additional per-room charge or scheduled job.
    private async Task<DarkEntry?> EnterDarkAsync(GameSession s,uint requested,Action<string> denied)
    {
        if (!DarkDimensionCN.Selectable(requested) || !AtDarkGate(s) || s.Selected is not {} row) return null;
        var state=await EnsureAuctionStateAsync();
        await _auctionLock.WaitAsync();
        try
        {
            if (!AtDarkGate(s) || s.Selected!=row) return null;
            var now=DateTimeOffset.UtcNow;
            var (week,phase)=DarkClock(now);
            var before=ReadFestival(state,row.AccountId);
            var book=before.Dark.On(FestivalDay(now));
            if (book==null) return null;
            uint actual=requested;
            int floor=0;
            if (requested==DarkDimensionCN.Trace)
            {
                if (book.Guard<5)
                {
                    denied($"御魔值剩余 {book.Guard}，通关痕迹需要 5 点。每天早上 6 点恢复 150，最多 300。");
                    return null;
                }
            }
            else
            {
                // 各角色可以继续自己的序列，账号每层周奖励仍共用。首次沿用旧局已通过的层数。
                if (book.WindowWeek>week || book.AwardWeek>week) return null;
                int cleared=DarkNextFloor(book,week,row.Id)-1;
                if (cleared<0) return null;
                book=book with {WindowWeek=week,WindowMinute=phase.Minute,Completed=cleared,WindowCharacter=row.Id};
                floor=cleared+1;
                actual=DarkDimensionCN.Courtyard.Single(x=>x.Number==floor).Dungeon;
                // The main slot selects the first uncompleted dimension;
                // a linked request may only identify that very same floor.
                if (requested!=DarkDimensionCN.First && requested!=actual)
                {
                    denied($"本角色下一关是庭院第 {floor} 层，请从庭院入口继续。");
                    return null;
                }
            }
            if (DarkDimensionCN.Pick(actual) is not {} source ||
                DarkDimensionCN.Bind(source,row.Id,week,phase.Minute,floor) is not {} run) return null;
            if (CharStore.PayDarkEntry(row,run,now,Activities) is not {} cost)
            {
                int left=CharStore.GetFatigueAt(row,now);
                if (left<GmPanelRates.Cost(source.Fatigue)) denied($"当前疲劳值 {left}，本图需要 {GmPanelRates.Cost(source.Fatigue)}。");
                return null;
            }
            var change=BeginAuctionChange(state);
            change.Added.Festivals[row.AccountId]=before with {Dark=book with {OpenEntry=run.Entry}};
            if (!CommitAuctionChange(state,change,cost)) return null;
            return new(run,cost.After);
        }
        finally { _auctionLock.Release(); }
    }

    private bool DarkActive(GameSession s,DarkDimensionCN.Run run)
    {
        if (!CurrentPlayer(s) || !DarkShip(s) || !run.Current(s)) return false;
        if (run.Floor==0) return true;
        var (week,phase)=DarkClock(DateTimeOffset.UtcNow);
        // 跨周未退场的战斗按入场周结算，不占新周的领奖记录。
        return week>=run.Week && phase.Minute==run.Window && phase.State=="hunt_worldboss";
    }

    // Charge Guard on a real cleared boss room, never on a retreat, login
    // or duplicate result. Preserve the original per-character weekly facts
    // separately from the current sequence.
    private async Task<bool> FinishDarkAsync(GameSession s)
    {
        if (s.DarkRun is not {} run || !s.SettlementStarted || s.SettlementPublished ||
            s.Selected is not {} row || !DarkActive(s,run) || !run.Won(s)) return false;
        var state=await EnsureAuctionStateAsync();
        await _auctionLock.WaitAsync();
        try
        {
            if (s.Selected!=row || !DarkActive(s,run) || !run.Won(s)) return false;
            var now=DateTimeOffset.UtcNow;
            var before=ReadFestival(state,row.AccountId);
            int day=FestivalDay(now);
            var book=before.Dark.On(day);
            if (book==null || book.OpenEntry!=run.Entry || book.LastClear==run.Entry) return false;
            if (run.Floor==0)
            {
                if (book.Guard<5) return false;
                book=book with {Guard=book.Guard-5};
            }
            else
            {
                if (book.WindowWeek!=run.Week || book.WindowMinute!=run.Window ||
                    book.Completed!=run.Floor-1 || (book.Completed>0 && book.WindowCharacter!=row.Id)) return false;
                book=book with {Completed=run.Floor,WindowCharacter=row.Id};
            }
            int week=run.Floor>0 ? run.Week : DarkClock(now).Week;
            int points=run.Floor==0 ? 0 : DarkDimensionCN.Courtyard.Single(x=>x.Number==run.Floor).Group;
            // Keep an unclaimed week intact when the same character enters
            // next Thursday. The high 32 bits partition weeks.
            long key=((long)week<<32) | (uint)row.Id;
            var old=book.Characters.GetValueOrDefault(key);
            bool sameWeek=old!=null && old.Week==week;
            var history=new Dictionary<long,DarkHistory>(book.Characters);
            history[key]=new(day,(old?.Day==day ? old.Traces : 0)+(run.Floor==0 ? 1 : 0),
                week,Math.Max(sameWeek ? old!.Best : 0,run.Floor),
                (sameWeek ? old!.ClearedFloors : 0u) | (run.Floor==0 ? 0u : 1u<<(run.Floor-1)),
                (sameWeek ? old!.Contribution : 0)+points,run.Floor>0 ? run.Floor : old?.Sequence??-1);
            var change=BeginAuctionChange(state);
            if (run.Floor>0)
            {
                // 490016958: one mail per floor, account and Thursday week.
                if (book.AwardWeek>week || points<=0) return false;
                uint mask=book.AwardWeek==week ? book.MailedFloors : 0;
                uint bit=1u<<(run.Floor-1);
                bool stage=(mask&bit)==0;
                if (stage && !QueueDarkBox(change.Added,row,DarkDimensionCN.StageBox)) return false;
                var round=book.Rounds.GetValueOrDefault(week) ?? new DarkRound(row.Id,0,false);
                round=round with { Points=Math.Min(DarkTarget,round.Points+points) };
                bool success=!round.Paid && round.Points>=DarkTarget;
                if (success && !QueueDarkBox(change.Added,row,DarkVictoryBox)) return false;
                var rounds=new Dictionary<int,DarkRound>(book.Rounds) {
                    [week]=success ? round with {Paid=true,Owner=row.Id} : round
                };
                book=book with {AwardWeek=week,MailedFloors=mask|bit,Rounds=rounds};
                change.Added.Festivals[row.AccountId]=before with {
                    Dark=book with {OpenEntry=Guid.Empty,LastClear=run.Entry,Characters=history}};
                if (!CommitAuctionChange(state,change)) return false;
                run.StageMailed=stage;
                run.VictoryMailed=success;
                return true;
            }
            change.Added.Festivals[row.AccountId]=before with {
                Dark=book with {OpenEntry=Guid.Empty,LastClear=run.Entry,Characters=history}};
            var privilege=FestivalDiscount(s) ? PrivilegeCard.Daily(DarkDimensionCN.Trace,1) : null;
            (GiftCatalog.Reward[] Items,bool Queued)? receipt=null;
            var reward=CharStore.PlanTraceReward(row,day,old?.Day==day ? old.Traces : 0,ActiveMissionWeek(),privilege,
                (items,queued)=>receipt=(items,queued));
            if (reward==null) return false;
            // Even after the daily reward cap, keep the real clear and its challenge in one commit.
            bool special=reward.Before!=reward.After;
            // FIX-0011. Same solo rescue as adventure challenge 43. Count the
            // completed run, not a coin alone, and keep the five daily rewards separate.
            if (run.Fallen && s.PaidRevivalEntry==s.DungeonEnteredAt && run.EliteClear(s))
            {
                string next=TitleBook.Advance(row,reward.After.StateJson,6540);
                if (next!=reward.After.StateJson)
                    reward=reward with { After=reward.After with { StateJson=next } };
            }
            reward=reward with { TraceClear=s };
            if (!CommitAuctionChange(state,change,reward))return false;
            if (reward.Before!=reward.After) ApplyTicketRow(s,reward.After);
            if (!special) return true;
            run.TraceReceipt=receipt;
            s.TracePrivilege=privilege!=null ? s.DungeonEnteredAt : default;
            s.SpecialRewardEntry=s.DungeonEnteredAt;
            return true;
        }
        finally { _auctionLock.Release(); }
    }
}
