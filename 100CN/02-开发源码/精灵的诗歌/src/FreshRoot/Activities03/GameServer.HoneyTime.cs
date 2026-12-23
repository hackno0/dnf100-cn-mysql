#nullable enable
using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;

namespace FreshRoot;

// Event/HoneyTime.evt, not SpendTimeEvent. Both use the upper left HUD.
// PC room=false, autoget=false. Only the normal daily and period lists have entries.
internal static class HoneyTimeCN
{
    internal const ushort Id=313;
    internal const long Step=1_800_000;
    internal const long Full=4*Step;
    internal static readonly int[] Daily=[490021322,490021775,490021625,490021324];
    internal static readonly (int Item,int Count)[] Period=
        [(490021328,1),(490021324,5),(490021330,1),(490021464,1)];
    internal static readonly bool RewardsPresent=Daily.All(x=>GiftCatalog.Contains(x)) &&
        Period.All(p=>p.Item==490021464 ? AvatarCraftCatalog.Tool(p.Item)!=null : GiftCatalog.Contains(p.Item));
}

public sealed partial class GameServer
{
    private sealed partial record Festival
    {
        public HoneyBook HoneyTime { get; init; }=new();
    }

    // The daily counter ends at 120 minutes. There is one period list of 4 x 5
    // days and no extension list. Keep the earned days and claimed bits across
    // resets and GM changes. Partial days cannot be combined into a full day.
    private sealed record HoneyBook(long Through=0,int Day=-1,long Elapsed=0,int DailyTaken=0,
        int Days=0,int PeriodTaken=0,int[]? DailyRecipients=null,int[]? PeriodRecipients=null)
    {
        internal HoneyBook At(int day)=>day>Day ? this with { Day=day,Elapsed=0,DailyTaken=0,DailyRecipients=null } : this;

        internal string Status()
        {
            int tiers=(int)(Elapsed/HoneyTimeCN.Step);
            string daily=string.Join("、",Enumerable.Range(0,4)
                .Where(i=>i<tiers && (DailyTaken&(1<<i))==0).Select(i=>DailyName(i)));
            string period=string.Join("、",Enumerable.Range(0,4)
                .Where(i=>Days>=(i+1)*5 && (PeriodTaken&(1<<i))==0).Select(i=>PeriodName(i)));
            string status=daily.Length!=0 ? $"今日可领 {daily}" :
                tiers>=4 ? "今日四档已领" : $"再在线 {(HoneyTimeCN.Step-Elapsed%HoneyTimeCN.Step+59999)/60000} 分钟可领{FestivalName(HoneyTimeCN.Daily[tiers])} ×1";
            if (period.Length!=0) status+=$"，累积可领 {period}";
            return status;
        }

        internal static string DailyName(int i) => $"{(i+1)*30}分钟 {FestivalName(HoneyTimeCN.Daily[i])} ×1";
        internal static string PeriodName(int i)
        {
            var (item,count)=HoneyTimeCN.Period[i];
            return $"{(i+1)*5}天 {FestivalName(item)} ×{count}";
        }

        internal HoneyBook Credit(long start,DateTimeOffset now)
        {
            long first=Math.Max(start,Through),end=now.ToUnixTimeMilliseconds();
            var book=this;
            while (first<end)
            {
                var local=DateTimeOffset.FromUnixTimeMilliseconds(first).ToOffset(OnlineWelfare03.China);
                int day=FestivalDay(local);
                if (day<book.Day) break;
                book=book.At(day);
                var reset=new DateTimeOffset(local.AddHours(-6).Date.AddDays(1).AddHours(6),local.Offset);
                long last=Math.Min(end,reset.ToUnixTimeMilliseconds());
                long elapsed=Math.Min(HoneyTimeCN.Full,book.Elapsed+(last-first));
                bool complete=book.Elapsed<HoneyTimeCN.Full && elapsed>=HoneyTimeCN.Full;
                book=book with {Through=last,Elapsed=elapsed,Days=complete ? Math.Min(20,book.Days+1) : book.Days};
                first=last;
            }
            return book;
        }

        // 38.9.12.0 N1294 reads fixed groups of 9,10,11,22 bytes. The first
        // counter is seconds, the second days. Loop and paid mask are separate.
        // Inactive specified-period and extended-daily sections must still fit.
        internal byte[] Packet()
        {
            var bytes=new byte[52];
            BitConverter.GetBytes((int)(Elapsed/1000)).CopyTo(bytes,0);
            BitConverter.GetBytes(DailyTaken).CopyTo(bytes,5);
            BitConverter.GetBytes(Days).CopyTo(bytes,9);
            BitConverter.GetBytes(PeriodTaken).CopyTo(bytes,14);
            return bytes;
        }
    }

    private async Task PublishHoneyAsync(Stream stream,GameSession s,bool flush=false,bool ready=false)
    {
        if (_store.PostgresUp || !CurrentPlayer(s) || s.Selected is not {} row || row.AccountId!=s.Account ||
            s.Phase is not ("Town" or "Dungeon" or "DungeonSelect")) return;
        var clock=Clock03(s,row.Id);
        clock.HoneyDue=0;
        if (!Activities.Enabled(HoneyTimeCN.Id) || !HoneyTimeCN.RewardsPresent) return;
        clock.HoneyDue=1;
        if (flush) await RecordFestivalTimeAsync(s,flush:true);
        var state=await EnsureAuctionStateAsync();
        HoneyBook book;
        await _auctionLock.WaitAsync();
        try { book=ReadFestival(state,row.AccountId).HoneyTime; }
        finally { _auctionLock.Release(); }
        var now=DateTimeOffset.UtcNow.ToOffset(OnlineWelfare03.China);
        int day=FestivalDay(now);
        if (day<book.Day || !Activities.Enabled(HoneyTimeCN.Id) || !CurrentPlayer(s) ||
            s.Selected?.Id!=row.Id || s.Account!=row.AccountId) return;
        book=book.At(day);
        int tiers=(int)(book.Elapsed/HoneyTimeCN.Step);
        long next=new DateTimeOffset(now.AddHours(-6).Date.AddDays(1).AddHours(6),now.Offset).ToUnixTimeMilliseconds();
        if (tiers<4)
            next=Math.Min(next,now.ToUnixTimeMilliseconds()+Math.Min(60_000L,HoneyTimeCN.Step-book.Elapsed%HoneyTimeCN.Step));
        await SendAsync(stream,s,0,1294,book.Packet(),"honey-time1294");
        if (ready || clock.HoneyDay>=0 && day>clock.HoneyDay)
        {
            await ActivityTextAsync(stream,s,$"累积在线得好礼 · 今日 {book.Elapsed/60000}/120 分钟，已达标 {book.Days}/20 天。在城镇点阶段奖励，寄至领取角色邮箱。");
            await ActivityTextAsync(stream,s,book.Status()+"。");
            foreach (var g in Enumerable.Range(0,4).Where(n=>(book.DailyTaken&(1<<n))!=0 &&
                book.DailyRecipients is {Length:4} who && who[n]>0 && who[n]!=row.Id)
                .GroupBy(n=>OnlineMailbox(s,book.DailyRecipients,n)))
                await ActivityTextAsync(stream,s,"阶段奖励已寄到"+g.Key+" · "+
                    string.Join("、",g.Select(HoneyBook.DailyName)));
            // 只按已提交的累计档和原收件角色提示。旧记录缺角色时不猜当前角色，也不补寄。
            foreach (var g in Enumerable.Range(0,4).Where(n=>(book.PeriodTaken&(1<<n))!=0 &&
                book.PeriodRecipients is {Length:4} who && who[n]>0 && who[n]!=row.Id)
                .GroupBy(n=>OnlineMailbox(s,book.PeriodRecipients,n)))
                await ActivityTextAsync(stream,s,"累积天数奖励已寄到"+g.Key+" · "+
                    string.Join("、",g.Select(HoneyBook.PeriodName)));
        }
        else if (clock.HoneyDay==day && tiers>clock.HoneyTiers && (book.DailyTaken&(1<<(tiers-1)))==0)
        {
            string period=tiers==4 && book.Days>0 && book.Days%5==0 &&
                (book.PeriodTaken&(1<<(book.Days/5-1)))==0 ? $"，累积 {HoneyBook.PeriodName(book.Days/5-1)} 也可领取" : "";
            await ActivityFeedbackAsync(stream,s,$"在线 {tiers*30} 分钟 · 请点左上角领取{FestivalName(HoneyTimeCN.Daily[tiers-1])}{period}");
        }
        clock.HoneyTiers=tiers;
        clock.HoneyDay=day;
        clock.HoneyDue=next;
    }

    // C680(313,0) only refreshes the window. Reward buttons send (313,group,
    // zero-based slot). Never use a supplied prize id, count or elapsed time.
    private async Task<bool> HandleHoneyAsync(Stream stream,GameSession s,byte[] body)
    {
        int group=body.Length>=8 ? BitConverter.ToInt32(body,4) : -1;
        int slot=body.Length==12 ? BitConverter.ToInt32(body,8) : -1;
        bool read=group==0 && body.Length==8;
        bool open=CurrentPlayer(s) && !_store.PostgresUp && s.Selected is {} player &&
            player.AccountId==s.Account && s.Phase is "Town" or "Dungeon" or "DungeonSelect" &&
            Activities.Enabled(HoneyTimeCN.Id) && HoneyTimeCN.RewardsPresent;
        bool ok=false;
        string error="累积在线得好礼未开启或奖励资料不完整。";
        if (open)
        {
            await RecordFestivalTimeAsync(s,flush:true);
            if (read) ok=true;
            else if (s.Phase!="Town") error="请回到城镇再领取在线奖励。";
            else if (group is not (1 or 2) || (uint)slot>=4) error="这一档没有奖励，请重新打开在线窗口。";
            else
            {
                error="未能保存在线奖励，未标记领取，请重试。";
                ok=await FestivalOperationAsync(stream,s,HoneyTimeCN.Id,(row,old,day)=>
                {
                    if (day<old.HoneyTime.Day || day!=FestivalDay(DateTimeOffset.UtcNow)) return null;
                    var book=old.HoneyTime.At(day);
                    int bit=1<<slot;
                    bool daily=group==1;
                    if (((daily ? book.DailyTaken : book.PeriodTaken)&bit)!=0)
                    {
                        error="这一档在线奖励已领取，请查看"+OnlineMailbox(s,daily ? book.DailyRecipients : book.PeriodRecipients,slot)+"。";
                        return null;
                    }
                    if (daily ? book.Elapsed<(slot+1)*HoneyTimeCN.Step : book.Days<(slot+1)*5)
                    {
                        error=daily ? $"今日在线未满 {(slot+1)*30} 分钟，请稍后再领。" :
                            $"还需 {(slot+1)*5-book.Days} 天，每天在线满 120 分钟计一天。";
                        return null;
                    }
                    var (item,count)=daily ? (HoneyTimeCN.Daily[slot],1) : HoneyTimeCN.Period[slot];
                    string label=daily ? $"在线 {(slot+1)*30} 分钟" : $"累积在线 {(slot+1)*5} 天";
                    book=daily ? book with {DailyTaken=book.DailyTaken|bit,
                            DailyRecipients=RememberOnlineDelivery(book.DailyRecipients,slot,row.Id)}
                        : book with {PeriodTaken=book.PeriodTaken|bit,
                            PeriodRecipients=RememberOnlineDelivery(book.PeriodRecipients,slot,row.Id)};
                    return new Purchase(old with { HoneyTime=book },null,
                        [new("累积在线得好礼",label,$"{label}奖励已寄出，附件为{FestivalName(item)} ×{count}。",item,count)]);
                });
            }
        }
        await SendBladeSongReplyAsync(stream,s,680,ok,eventId:HoneyTimeCN.Id);
        if (!ok && !read) await ActivityFeedbackAsync(stream,s,error);
        if (open) await PublishHoneyAsync(stream,s);
        return true;
    }
}
