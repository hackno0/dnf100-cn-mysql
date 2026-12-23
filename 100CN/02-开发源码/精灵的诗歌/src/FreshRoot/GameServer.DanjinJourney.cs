#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;

namespace FreshRoot;

public sealed partial class GameServer
{
    private sealed partial record Festival
    {
        public JourneyBook Journey { get; init; } = new();
    }

    // 只记录有本版原始任务定义的 12 类事实。在线时长用账号实际在线的交集去重结果。
    private sealed record JourneyBook
    {
        public long Version { get; init; }
        public int Day { get; init; } = -1;
        public int Week { get; init; } = -1;
        public int LoginDay { get; init; } = -1;
        public int WeekLogins { get; init; }
        public int TodayProper { get; init; }
        public int WeekProper { get; init; }
        public int TodayMonsters { get; init; }
        public int WeekGrowth { get; init; }
        public int WeekRaids { get; init; }
        public long DismantledApplied { get; init; }
        public int LastCharacter { get; init; }
        public long LastEntry { get; init; }
        public long[] Progress { get; init; } = new long[12];
        public int[] Taken { get; init; } = new int[12];
        public int Power { get; init; }
        public uint Gifts { get; init; }
        public string[] PeriodClaims { get; init; } = [];

        internal JourneyBook At(int day)
        {
            var result=this;
            if(day>Day) result=result with {Day=day,TodayProper=0,TodayMonsters=0};
            int week=(day-3)/7;
            if(week>Week) result=result with {Week=week,WeekLogins=0,WeekProper=0,WeekGrowth=0,WeekRaids=0};
            return result;
        }
    }

    private enum JourneyFact { Login, Kill, Clear, Pickup, Fatigue }
    private async Task UpdateJourneyAsync(GameSession s,JourneyFact fact,int count=1,long item=0)
    {
        if(count<=0 || _store.PostgresUp || !CurrentPlayer(s) || s.Selected is not {} row ||
            row.Level<1 || row.AccountId!=s.Account || !VisibleTogether(389)) return;
        bool proper=false,growth=false,air=false;
        if(fact is JourneyFact.Clear or JourneyFact.Kill or JourneyFact.Pickup)
        {
            if(s.ForestRun!=null || s.DungeonEnteredAt==default) return;
            proper=ActivityRecommended(s,row,clear:fact==JourneyFact.Clear);
            if(fact==JourneyFact.Clear)
            {
                if(!s.SettlementPublished) return;
                growth=DanjinJourneyTable.Growth.Contains(s.DungeonId);
                air=DanjinJourneyTable.AirRoute.Contains(s.DungeonId);
                if(!proper && !growth && !air) return;
            }
            else if(fact==JourneyFact.Kill)
            {
                // Only RecordEventDefeatAsync can post this, after actor and repeat checks.
                if(!proper) return;
            }
            else if(item<0 || (item!=0 && EquipmentMetadata.WornSlot(item)<0)) return;
        }
        var state=await EnsureAuctionStateAsync();
        await _auctionLock.WaitAsync();
        try
        {
            if(!CurrentPlayer(s) || s.Selected?.Id!=row.Id || !VisibleTogether(389)) return;
            var old=ReadFestival(state,row.AccountId);
            int day=FestivalDay(DateTimeOffset.UtcNow);
            if(day<old.Journey.Day || old.Journey.Progress is not {Length:12} ||
                old.Journey.Taken is not {Length:12} || old.Journey.Version==long.MaxValue) return;
            var j=old.Journey.At(day);
            long[] p=[..j.Progress];
            switch(fact)
            {
                case JourneyFact.Login:
                    if(j.LoginDay==day) return;
                    p[0]++;
                    j=j with {LoginDay=day,WeekLogins=j.WeekLogins+1};
                    break;
                case JourneyFact.Kill:
                    p[1]++;
                    j=j with {TodayMonsters=j.TodayMonsters+1};
                    break;
                case JourneyFact.Clear:
                    if(j.LastCharacter==row.Id && j.LastEntry==s.DungeonEnteredAt.UtcTicks) return;
                    if(proper) p[2]++;
                    if(air) p[4]++;
                    if(growth) p[8]++;
                    j=j with {LastCharacter=row.Id,LastEntry=s.DungeonEnteredAt.UtcTicks,
                        TodayProper=j.TodayProper+(proper?1:0),WeekProper=j.WeekProper+(proper?1:0),
                        WeekGrowth=j.WeekGrowth+(growth?1:0)};
                    break;
                case JourneyFact.Pickup:
                    if(item==0) p[7]++;
                    else
                    {
                        p[10]++;
                        // DungeonRewards.Wisdom 史诗池 2 和神话池 3 的装备元数据分别是 4、7。
                        p[3]+=EquipmentMetadata.Rarity(item) switch {4=>1,7=>10,_=>0};
                    }
                    break;
                case JourneyFact.Fatigue: p[5]+=count; break;
                default: return;
            }
            var updated=old with {Journey=j with {Progress=p,Version=checked(j.Version+1)}};
            if (fact==JourneyFact.Kill && TrySaveJourneyKill(state,row.AccountId,old,updated))
            {
                MarkJourneyChange(s,row.Id);
                return;
            }
            var change=BeginAuctionChange(state);
            change.Added.Festivals[row.AccountId]=updated;
            if(!CommitAuctionChange(state,change))
                _log.Write($"danjin-journey-save-failed char={row.Id} fact={fact}");
            else MarkJourneyChange(s,row.Id);
        }
        finally { _auctionLock.Release(); }
    }
}
