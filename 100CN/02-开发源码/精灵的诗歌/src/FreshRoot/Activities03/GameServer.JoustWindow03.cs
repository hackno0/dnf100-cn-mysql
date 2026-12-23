#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;

namespace FreshRoot;

public sealed partial class GameServer
{
    private sealed record KnightDisplay03(KnightBook03 Book,KnightRace03? Race,int Phase,long[] Totals,
        int[] Votes,ushort Number,long Next);

    // 原控件 C1286 为骑士号、背包格和数量。活动晶体优先，不能把普通材料格当成活动晶体。
    private CharStore.AuctionEdit? KnightCost03(CharRow row,byte[] body,KnightRace03 race,
        KnightBook03 book,out int[] votes,out string reason)
    {
        reason="骑士名单已更新，请重新选择本场骑士";
        votes=book.Support.TryGetValue(row.Id,out var previous)?(int[])previous.Clone():new int[12];
        if (body.Length!=9 || row.Level<50 || !race.Roster.Contains(body[0])) return null;
        int slot=BitConverter.ToInt32(body,1), amount=BitConverter.ToInt32(body,5);
        int available=Math.Max(0,1000-votes.Sum());
        reason=available==0 ? "本场支援已满 1000 个" : $"本场还可支援 {available} 个，请重新选择数量";
        if (amount<=0 || amount>available) return null;
        reason="请在背包留足骑士大晶体，再选一次支援数量";
        if(slot<0)return null;
        var bag=CharStore.GetInventory(row);
        var stack=bag.FirstOrDefault(i=>i.Slot==slot);
        if (stack.ItemId is not (490009181 or 490009182) || stack.Count<amount) return null;
        reason="请先用完活动骑士大晶体，再使用普通晶体";
        if (stack.ItemId==490009181 && bag.Any(i=>i.ItemId==490009182 && i.Count>0)) return null;
        reason="晶体所在格已变化，请重新选择";
        var edit=_store.FestivalExchange(row,[(stack.ItemId,amount,slot)]);
        if (edit==null) return null;
        votes[body[0]]+=amount;
        return edit;
    }

    private async Task<KnightDisplay03?> ReadKnightWindow03Async(Stream stream,GameSession s,
        byte[]? wager,Action<string>? report=null)
    {
        KnightDisplay03? Reject(string why){report?.Invoke(why);return null;}
        if (_store.PostgresUp || s.Phase!="Town" || s.Selected is not {} row ||
            s.Account!=row.AccountId || !CurrentPlayer(s))return Reject("请在城镇重新打开活动");
        if(row.Level<50)return Reject("角色达到 50 级后才可参与");
        var clock=Clock03(s,row.Id);
        var state=await EnsureAuctionStateAsync();
        var alert=new HashSet<int>();
        KnightDisplay03? display=null;
        KnightNotice03? receipt=null;
        CharStore.AuctionEdit? edit=null;
        await _auctionLock.WaitAsync();
        try
        {
            var instant=DateTimeOffset.UtcNow;
            long now=instant.ToUnixTimeSeconds();
            var before=ReadFestival(state,row.AccountId).Joust03?.Race;
            if (!CurrentPlayer(s) || s.Selected!=row || s.Phase!="Town")
                return Reject("角色状态已变化，请回城重新打开活动");
            if(!CloseKnightRaces03(state,now,alert))return Reject("上场结算未保存，请稍后重试");
            var period=KnightPeriod03(instant);
            if(period==null)return Reject("活动开关已关闭");
            if(!VisibleTogether(2365))return Reject("本次启动未加载马战活动资源");
            var current=ReadFestival(state,row.AccountId);
            receipt=KnightNoticeFor03(current,row.Id,before?.Opens,now);
            var prior=current.Joust03;
            if(prior is {Race:{} held} && (held.Opens>now ||
                prior.Season!=period.Season && prior.Support.Count!=0))
            {
                clock.JoustClose=clock.JoustNext=held.SettleAt;
                return Reject("上次参与的场次尚未结算，请稍后重试");
            }
            var shared=state.Festivals.Values.Select(x=>x.Joust03).OfType<KnightBook03>()
                .Where(q=>q.Season==period.Season).ToArray();
            var latest=shared.Where(b=>b.LastRace!=null)
                .OrderByDescending(b=>b.LastRace!.Opens).FirstOrDefault();
            var book=prior?.Season==period.Season?prior:new KnightBook03(period.Season);
            if(book.Race==null && latest?.LastRace is {} previous &&
                (book.LastRace==null || book.LastRace.Opens<previous.Opens))
                book=latest! with {Race=null,Support=new(),LastSupport=new()};
            var race=book.Race??shared.Select(q=>q.Race).FirstOrDefault(r=>r!=null);
            bool result=race==null && book.LastRace is {OnDemand:true} finished && now<finished.NextRace;
            if(result) race=book.LastRace;
            if(race==null)
            {
                if(wager!=null || book.Support.Count!=0)return Reject("场次已变化，请按新名单选择骑士");
                ushort number=(ushort)(book.Last==ushort.MaxValue ? 1 : book.Last+1);
                race=NewKnightRace03(now,number);
            }
            if(race.Opens>now || shared.Any(q=>q.Race!=null && q.Race.Opens!=race.Opens))
                return Reject("赛程正在更新，请稍后重试");
            bool sync=!race.OnDemand;
            if(sync)
            {
                // 继承旧局的签表、赛果和所有已扣支援。无人支援时保持开放。
                bool hasVotes=shared.Any(q=>q.Race?.Opens==race.Opens && q.Support.Count!=0);
                race=race with {OnDemand=true,FirstSupport=hasVotes?now:0};
            }
            int phase=race.Phase(now);
            if(!result && phase==4)return Reject("本场正在结算，下一场将自动开放");
            if(!result && book.Race!=race)book=book with {Race=race};
            int[] own=(result?book.LastSupport:book.Support).GetValueOrDefault(row.Id)??new int[12];
            if(wager!=null)
            {
                if(result || phase!=1)return Reject("本场已截止支援，下一场将自动开放");
                if(clock.JoustShown!=race.Opens)return Reject("场次已变化，请按新名单选择骑士");
                if(!KnightPrizeReady03())return Reject("骑士马战奖励资料未加载，请重新启动游戏后再参与");
                bool retry=clock.JoustRequest is {} request && request.Opens==race.Opens &&
                    Environment.TickCount64-request.Tick<1500 && request.Data.SequenceEqual(wager);
                if(!retry)
                {
                    edit=KnightCost03(row,wager,race,book,out own,out string reason);
                    if(edit==null)return Reject(reason);
                    if(race.FirstSupport==0)
                    {
                        race=race with {FirstSupport=now};
                        sync=true;
                    }
                    book=book with {Race=race,Support=new(book.Support){[row.Id]=own}};
                }
            }
            if(sync || edit!=null || book!=prior)
            {
                var change=BeginAuctionChange(state);
                if(sync)
                {
                    foreach(var (account,progress) in state.Festivals)
                        if(progress.Joust03 is {} b && b.Season==period.Season && b.Race?.Opens==race.Opens)
                            change.Added.Festivals[account]=progress with {Joust03=b with {Race=race}};
                }
                change.Added.Festivals[row.AccountId]=current with {Joust03=book};
                if(edit!=null && wager!=null)
                {
                    int amount=BitConverter.ToInt32(wager,5);
                    var mail=QueueAuctionMail(change.Added,row.Id,row.AccountId,"艾莉亚","骑士马战爆竹",
                        $"第 {race.Number} 场支援已登记，请收取骑士马战爆竹 ×{amount}。",0,0,[(490009180L,(long)amount)]);
                    var submit=DateTimeOffset.UtcNow;
                    if(period!=KnightPeriod03(submit) || race.Phase(submit.ToUnixTimeSeconds())!=1 ||
                        clock.JoustShown!=race.Opens || s.Selected!=row || !CurrentPlayer(s) ||
                        s.Phase!="Town" || !VisibleTogether(2365) || !KnightPrizeReady03())
                        return Reject("场次或角色状态已变化，请重新打开活动");
                    if(mail.ExpiresAt<=mail.CreatedAt || !CommitAuctionChange(state,change,edit))
                        return Reject("支援和爆竹邮件未能保存，请重新打开活动后再试");
                    ApplyTicketRow(s,edit.After);
                    clock.JoustRequest=(race.Opens,Environment.TickCount64,(byte[])wager.Clone());
                    alert.Add(row.Id);
                }
                else if(!CommitAuctionChange(state,change))return Reject("本场名单未保存，请稍后重试");
                if(sync && race.FirstSupport!=0)
                {
                    foreach(var watcher in _online.Values)
                    {
                        if(!_clocks03.TryGetValue(watcher,out var other) || other.JoustShown!=race.Opens)continue;
                        other.JoustNext=race.LockAt;
                        other.JoustClose=race.SettleAt;
                    }
                }
            }
            long[] totals=result ? book.LastTotals : KnightTotals03(state,period.Season,race);
            display=new(book,race,phase,totals,own,race.Number,race.Next(now));
        }
        finally
        {
            _auctionLock.Release();
            // 截止后的支援会被拒绝，但此前已提交的赛果仍需给实际收件人提示。
            foreach (int id in alert) await AlarmMailboxAsync(id);
            if (receipt!=null) await KnightResult03Async(s,clock,receipt);
        }
        if (edit!=null && wager!=null && display?.Race is {} joined)
        {
            await SendQuestInventoryChangesAsync(stream,s,row,edit.After);
            int amount=BitConverter.ToInt32(wager,5);
            long seconds=Math.Max(0,joined.SettleAt-DateTimeOffset.UtcNow.ToUnixTimeSeconds());
            await ActivityFeedbackAsync(stream,s,$"骑士大竞猜 · 第 {joined.Number} 场支援成功，骑士马战爆竹 ×{amount} 已寄到邮箱，约 {seconds} 秒后开奖");
        }
        return display;
    }

    private static byte[] KnightHistoryPacket03(KnightBook03 book)
    {
        var reply=new byte[1+4+500*7];
        reply[0]=1;
        int at=5;
        foreach (var item in book.History.Reverse().Take(500))
        {
            BitConverter.GetBytes(item.Number).CopyTo(reply,at);
            reply[at+2]=item.Winner;
            BitConverter.GetBytes(item.Rate).CopyTo(reply,at+3);
            at+=7;
        }
        return reply;
    }

    private async Task PublishKnight03Async(Stream stream,GameSession s,KnightDisplay03 page,ushort command=0)
    {
        if (s.Selected is not {} row || !CurrentPlayer(s) || s.Phase!="Town" || !VisibleTogether(2365))
            return;
        var clock=Clock03(s,row.Id);
        clock.JoustNext=page.Next;
        clock.JoustClose=page.Phase is >=1 and <=3 && page.Race is { FirstSupport:>0 } open ? open.SettleAt : 0;
        // 原窗 0x3ed 在可支援阶段收到 N1232 会主动再查 C1285。
        // 首次开窗仍回全套。之后同场查询和追加支援只更新数据，不重复切入阶段 1。
        // C1285 无法区分手动刷新、回查和重新开窗，每次仍需回执、名单与本人支援。
        bool sameStage=command is 1285 or 1286 && page.Phase==1 && page.Race is {} current &&
            clock.JoustShown==current.Opens && clock.JoustOpened==(page.Book.Season,current.Opens,page.Number);
        if (!sameStage)
        {
            clock.JoustShown=0;
            clock.JoustOpened=null;
            var phase=new byte[3];
            BitConverter.GetBytes(page.Number).CopyTo(phase,0);
            phase[2]=(byte)(page.Race==null?0:page.Phase);
            await SendAsync(stream,s,0,1232,phase,"joust-stage1232");
        }
        if (page.Race is not {} race) return;
        var line=new byte[90];
        var paid=new byte[46];
        BitConverter.GetBytes(race.Number).CopyTo(line,0);
        BitConverter.GetBytes(race.Number).CopyTo(paid,0);
        BitConverter.GetBytes(page.Votes.Sum()).CopyTo(paid,2);
        for (int i=0;i<8;i++)
        {
            int index=2+i*11, vote=6+i*5;
            byte knight=race.Roster[i];
            line[index]=knight;
            line[index+1]=race.Condition[i];
            BitConverter.GetBytes(KnightTenths03(page.Totals,knight)/10f).CopyTo(line,index+2);
            BitConverter.GetBytes(page.Book.Wins[knight]).CopyTo(line,index+6);
            BitConverter.GetBytes(page.Book.Losses[knight]).CopyTo(line,index+8);
            line[index+10]=(byte)(page.Phase<=2 && knight==race.Hidden?1:0);
            paid[vote]=knight;
            BitConverter.GetBytes(page.Votes[knight]).CopyTo(paid,vote+1);
        }
        await SendAsync(stream,s,0,1233,line,"joust-roster1233");
        await SendAsync(stream,s,0,1234,paid,"joust-support1234");
        if (page.Phase==1)
        {
            clock.JoustShown=race.Opens;
            if (command==1285) clock.JoustOpened=(page.Book.Season,race.Opens,page.Number);
        }
        if (page.Phase>=3)
        {
            var bracket=new byte[31];
            BitConverter.GetBytes(race.Number).CopyTo(bracket,0);
            bracket[2]=(byte)(page.Phase==4?3:0);
            Buffer.BlockCopy(race.Results,0,bracket,3,28);
            await SendAsync(stream,s,0,1235,bracket,"joust-elimination1235");
        }
    }

    private async Task<bool> HandleKnight03Async(Stream stream,GameSession s,ushort op,byte[] body)
    {
        // 38.9.12.0 原窗把 13 字节公共段一起提交。C1285、1287 无额外字段，
        // C1286 之后才是骑士号、背包格、数量。仅此三条按固定长度剥离，重发比较只看业务字段。
        bool support=op==1286;
        int fields=support?9:0;
        if(body.Length==13+fields)body=body[13..];
        string reason="请求格式不符，请重新打开活动";
        var page=body.Length==fields
            ? await ReadKnightWindow03Async(stream,s,support?body:null,why=>reason=why):null;
        if (op==1287)
        {
            await SendAsync(stream,s,1,op,page==null?Packets.Fail(1):KnightHistoryPacket03(page.Book),
                "joust-history1287");
            // 本版 01D75F62 在失败时直接返回，不显示服务端拒绝原因。
            if (page==null && CurrentPlayer(s) && s.Phase=="Town")
                await ActivityFeedbackAsync(stream,s,"骑士大竞猜 · "+reason);
            return true;
        }
        // 成功标志后附的 4 会被原窗解释为旧的“上午10点至次日凌晨2点”。
        // 真实失败走普通失败回执，再告知具体原因，不以成功回执冒充时段关闭。
        if(page?.Race==null)
        {
            await SendAsync(stream,s,1,op,Packets.Fail(1),"joust-rejected"+op);
            if(CurrentPlayer(s) && s.Phase=="Town" && s.Selected!=null)
            {
                await ActivityFeedbackAsync(stream,s,"骑士大竞猜 · "+(support?"本次未扣晶体，":"")+reason);
                if(support)await RefreshKnight03Async(stream,s);
            }
            return true;
        }
        await SendAsync(stream,s,1,op,new byte[]{1,0,0,0,0},"joust-command"+op);
        await PublishKnight03Async(stream,s,page,op);
        if (op==1285 && s.Phase=="Town" && CurrentPlayer(s) && s.Selected is {} row &&
            page.Phase==1 && VisibleTogether(2365))
        {
            var clock=Clock03(s,row.Id);
            if (clock.JoustShown==page.Race.Opens && clock.JoustExplained!=page.Race.Opens)
            {
                clock.JoustExplained=page.Race.Opens;
                if (!KnightPrizeReady03())
                    await ActivityFeedbackAsync(stream,s,"骑士大竞猜 · 本次启动的参与礼资料不完整，未开放支援，已有场次照常结算。");
                else if (page.Race.FirstSupport==0)
                {
                    await ActivityTextAsync(stream,s,"骑士大竞猜 · 全天可单人参加。首次支援后 45 秒停止追加，95 秒开奖。爆竹和获胜晶体寄至支援角色邮箱。");
                    await ActivityTextAsync(stream,s,"赛丽亚房间找艾莉亚，10 个无色小晶块换 1 个骑士大晶体，或用 5 个骑士小晶块换 1 个活动晶体。优先用活动晶体。");
                }
                else
                {
                    long now=DateTimeOffset.UtcNow.ToUnixTimeSeconds();
                    await ActivityTextAsync(stream,s,$"骑士大竞猜 · 本角色已支援 {page.Votes.Sum()} 个晶体，约 {Math.Max(0,page.Race.LockAt-now)} 秒后停止追加，约 {Math.Max(0,page.Race.SettleAt-now)} 秒后开奖。");
                }
            }
        }
        return true;
    }

    // 进入地下城、退出再登录或关闭活动，已投入的场次仍按原倒计时结算。
    // 不在地下城弹出城镇窗口，不凭心跳追加支援，回城再读取已保存的结果。
    private static KnightNotice03? KnightNoticeFor03(Festival current,int character,long? justClosed,long now)
    {
        if (current.JoustNotices03.TryGetValue(character,out var notice)) return notice.Shown ? null : notice;
        // 老记录只沿用当场回执，避免重登补报无关的历史赛果。
        if (current.JoustSettled03 is not {} paid || paid.Winner>=12 ||
            !paid.Support.TryGetValue(character,out var votes) || votes.Length!=12 ||
            paid.Opens!=justClosed && !(current.Joust03?.LastRace is {} ended &&
                ended.Opens==paid.Opens && now<ended.NextRace)) return null;
        return new(paid.Opens,paid.Number,(long)votes[paid.Winner]*paid.Tenths/10);
    }

    private async Task KnightResult03Async(GameSession s,ActivityClock03 clock,KnightNotice03 notice)
    {
        if (s.Stream==null || !CurrentPlayer(s) || s.Selected is not {} row || row.Id!=clock.Character ||
            clock.JoustNotice>=notice.Opens) return;
        string result=notice.Crystals>0 ? $"支援获胜，骑士大晶体 ×{notice.Crystals} 已寄到邮箱" :
            "本场未押中，参与奖励已在支援时寄到邮箱";
        await ActivityFeedbackAsync(s.Stream,s,$"骑士大竞猜 · 第 {notice.Number} 场{result}");
        clock.JoustNotice=notice.Opens;
        // 只确认这一份通知。发送期间若另一角色完成了新场次，保留其最新结果和全部邮箱数据。
        var state=await EnsureAuctionStateAsync();
        await _auctionLock.WaitAsync();
        try
        {
            var current=ReadFestival(state,row.AccountId);
            if (current.JoustNotices03.TryGetValue(row.Id,out var latest)
                ? latest!=notice : current.JoustSettled03?.Opens!=notice.Opens) return;
            var change=BeginAuctionChange(state);
            change.Added.Festivals[row.AccountId]=current with
            {
                JoustNotices03=new(current.JoustNotices03) { [row.Id]=notice with { Shown=true } }
            };
            // 通知标志未能保存时，下次登录最多再提示一次，绝不再次发奖。
            CommitAuctionChange(state,change);
        }
        finally { _auctionLock.Release(); }
    }
    private async Task SettleWatchedKnight03Async(GameSession s,ActivityClock03 clock,bool entering=false)
    {
        if (!CurrentPlayer(s) || s.Selected is not {} row || row.Id!=clock.Character ||
            s.Account!=row.AccountId || _store.PostgresUp) return;
        var state=await EnsureAuctionStateAsync();
        var alert=new HashSet<int>();
        KnightNotice03? result=null;
        await _auctionLock.WaitAsync();
        try
        {
            long now=DateTimeOffset.UtcNow.ToUnixTimeSeconds();
            if ((!entering && (clock.JoustClose==0 || now<clock.JoustClose)) ||
                s.Selected?.Id!=row.Id || s.Account!=row.AccountId || !CurrentPlayer(s)) return;
            // 断线、换角、换档、GM 关闭后，只恢复已保存的开奖计时，不恢复支援入口。
            var earlier=ReadFestival(state,row.AccountId).Joust03?.Race;
            clock.JoustClose=CloseKnightRaces03(state,now,alert)
                ? state.Festivals.Values.Select(p=>p.Joust03).OfType<KnightBook03>()
                    .Where(b=>b.Race!=null && b.Support.Count!=0)
                    .Select(b=>b.Race!.SettleAt).DefaultIfEmpty(0L).Min()
                : now+5;
            result=KnightNoticeFor03(ReadFestival(state,row.AccountId),row.Id,earlier?.Opens,now);
        }
        finally { _auctionLock.Release(); }
        foreach (int id in alert) await AlarmMailboxAsync(id);
        if(result!=null)await KnightResult03Async(s,clock,result);
    }

    private async Task RefreshKnight03Async(Stream stream,GameSession s)
    {
        if (s.Selected is not {} row) return;
        if (row.Level<50 || !VisibleTogether(2365) || KnightPeriod03(DateTimeOffset.UtcNow)==null)
        {
            await SettleWatchedKnight03Async(s,Clock03(s,row.Id),entering:true);
            return;
        }
        if (await ReadKnightWindow03Async(stream,s,null) is {} page)
            await PublishKnight03Async(stream,s,page);
    }
}
