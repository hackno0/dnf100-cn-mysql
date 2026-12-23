#nullable enable
using System;
using System.Linq;
using System.Threading.Tasks;

namespace FreshRoot;

public sealed partial class GameServer
{
    private sealed partial record Festival
    {
        public PlayTime ExploreTime { get; init; } = new();
        public PlayTime WelfareTime { get; init; } = new();
    }

    private sealed record PlayTime(long Through=0,long TotalMs=0,int Day=-1,long TodayMs=0)
    {
        // 只取同一账号尚未入账的区间。不从上次离线时间补算，不把开启活动的时长记给角色。
        internal PlayTime Add(long start,DateTimeOffset now)
        {
            int day=FestivalDay(now);
            long end=now.ToUnixTimeMilliseconds();
            long from=Math.Max(start,Through);
            if (end<=from || day<Day) return this;
            var china=now.ToOffset(TimeSpan.FromHours(8));
            long boundary=new DateTimeOffset(china.AddHours(-6).Date.AddHours(6),china.Offset).ToUnixTimeMilliseconds();
            return new(end,checked(TotalMs+end-from),day,checked((Day==day ? TodayMs : 0)+end-Math.Max(from,boundary)));
        }
    }

    internal sealed record FestivalSample(string Account,int Character,long Tick,long At,long Revision,
        bool Explore,bool Fruit,bool Honey);

    private async Task RecordFestivalTimeAsync(GameSession s,bool leaving=false,bool flush=false)
    {
        var prior=s.FestivalSample;
        if (_store.PostgresUp || s.Selected is not {} row || !CurrentPlayer(s) || s.Account!=row.AccountId ||
            s.Phase is not ("Town" or "Dungeon" or "DungeonSelect"))
        {
            s.FestivalSample=null;
            return;
        }
        var settings=Activities.Read();
        var ids=ActivityControl.VisibleEventIds(settings);
        bool explore=ids.Contains((ushort)389), fruit=ids.Contains((ushort)322);
        bool honey=ids.Contains(HoneyTimeCN.Id);
        if (!explore && !fruit && !honey) { s.FestivalSample=null; return; }
        var now=DateTimeOffset.UtcNow;
        long tick=Environment.TickCount64;
        var next=new FestivalSample(row.AccountId,row.Id,tick,now.ToUnixTimeMilliseconds(),
            settings.Revision,explore,fruit,honey);
        if (prior==null || prior.Account!=next.Account || prior.Character!=next.Character ||
            prior.Revision!=next.Revision || prior.Explore!=explore || prior.Fruit!=fruit ||
            prior.Honey!=honey || tick<prior.Tick || next.At<prior.At)
        {
            s.FestivalSample=leaving ? null : next;
            return;
        }
        if (tick==prior.Tick || next.At==prior.At || !leaving && !flush && tick-prior.Tick<60_000)
        {
            if (leaving) s.FestivalSample=null;
            return;
        }
        long from=Math.Max(prior.At,next.At-(tick-prior.Tick));
        var state=await EnsureAuctionStateAsync();
        int[] delivered=[];
        await _auctionLock.WaitAsync();
        try
        {
            if (!CurrentPlayer(s) || s.Selected?.Id!=row.Id || s.FestivalSample!=prior ||
                next.Revision!=Activities.Read().Revision) return;
            var old=ReadFestival(state,row.AccountId);
            var change=BeginAuctionChange(state);
            change.Added.Festivals[row.AccountId]=old with
            {
                ExploreTime=explore ? old.ExploreTime.Add(from,now) : old.ExploreTime,
                WelfareTime=fruit ? old.WelfareTime.Add(from,now) : old.WelfareTime,
                HoneyTime=honey ? old.HoneyTime.Credit(from,now) : old.HoneyTime
            };
            bool sent=fruit && DeliverJuiceMaterials03(change.Added,row,old.WelfareTime,from,now,next.Revision);
            // Only refresh the live challenge when a new time milestone is reached.
            // 探险挑战和原生泡点各自结算，果汁发信与累计时间一起提交。
            bool journeyDue=false;
            if (explore && old.Journey.Taken is {Length:12} taken && taken[6] is >=0 and <9)
            {
                int goal=DanjinJourneyTable.Tasks[6].Goals[taken[6]];
                journeyDue=JourneyValue(old,6)<goal && JourneyValue(change.Added.Festivals[row.AccountId],6)>=goal;
            }
            if (next.Revision!=Activities.Read().Revision) return;
            if (CommitAuctionChange(state,change))
            {
                s.FestivalSample=leaving ? null : next;
                if (journeyDue && !leaving) MarkJourneyChange(s,row.Id);
                if (sent && !leaving)
                    delivered=change.Added.Mails.Where(m=>m.ToCharId==row.Id).SelectMany(m=>m.Items)
                        .Select(i=>Array.IndexOf(OnlineWelfare03.Boxes,(int)i.ItemId)).Where(n=>n>=0).ToArray();
            }
        }
        finally { _auctionLock.Release(); }
        if (delivered.Length!=0)
        {
            await AlarmMailboxAsync(row.Id);
            if (s.Stream is {} stream && CurrentPlayer(s) && s.Selected?.Id==row.Id)
                foreach (int n in delivered)
                    await ActivityFeedbackAsync(stream,s,
                        $"水果补给 · 在线 {(n+1)*OnlineWelfare03.Seconds/60} 分钟，{OnlineWelfare03.Names[n]} ×1 已寄至「{row.Name}」邮箱");
        }
    }
}
