#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;

namespace FreshRoot;

// event/chn_event/chn_totalattendance.evt。按累计次数给下一格，非自然周固定礼盒。
internal static partial class FestivalRules
{
    internal const int StampWeeks=7, StampBonus=2, WeekClears=4, ExtraClears=20;
    internal static readonly Award[] WeekStamps=[
        new(1,490022652,1),new(2,490022653,1),new(3,490022654,1),new(4,490022655,1),
        new(5,490022656,1),new(6,490022657,1),new(7,490022658,1)];
    internal static readonly Award[] TotalStamps=[new(3,490022662,1),new(6,490022661,2)];
}

public sealed partial class GameServer
{
    private sealed partial record Festival
    {
        public StampCard03 Weekly03 { get; init; } = new();
    }

    private sealed record StampCard03(int First=-1,int Week=-1,int Stamps=0,int Extra=0,
        int Proper=0,bool Signed=false,int Claimed=0,int Character=0,long Entry=0,
        int[]? Recipients=null,int[]? TotalRecipients=null)
    {
        public int Number => Math.Min(FestivalRules.StampWeeks,Week-First+1);
        public bool Live => Number is >=1 and <=FestivalRules.StampWeeks;
        public bool Makeup => Live && Extra<FestivalRules.StampBonus && Stamps+(Signed?0:1)<Number;
        public bool CanStamp => Live && Stamps<Number && (!Signed
            ? Proper>=FestivalRules.WeekClears : Makeup && Proper>=FestivalRules.ExtraClears);
        public int ClearLimit => (Signed?0:FestivalRules.WeekClears) +
            Math.Min(FestivalRules.StampBonus-Extra,Math.Max(0,Number-Stamps-(Signed?0:1)))*
            FestivalRules.ExtraClears;
        public bool Due(FestivalRules.Award reward) =>
            Live && Stamps>=reward.Threshold && (Claimed&(1<<reward.Threshold))==0;

        public StampCard03? At(int week,int first)
        {
            if (week<Week || first>week) return null;
            // 初次参与落下起点。调整 GM 时间或重开活动都不覆盖已领取的格子。
            if (First<0) return this with {First=first,Week=week};
            return week==Week ? this : this with {Week=week,Proper=0,Signed=false};
        }

        public byte[] View(bool eligible)
        {
            // N1084 本版日签、周签共用的 459 字节表，未启用的日签与逐周领取列保持空。
            var data=new byte[459];
            void Set(int pos,int n) => BitConverter.GetBytes(n).CopyTo(data,pos);
            Set(4,Stamps);
            Set(8,Claimed);
            Set(0x1b4,Proper);
            Set(0x1bc,Extra);
            Set(0x1c0,Signed?1:0);
            Set(0x1c4,Number);
            if (eligible && CanStamp) data[0x1c8]=1;
            if (Makeup) data[0x1c9]=1;
            if (eligible && FestivalRules.TotalStamps.Any(Due)) data[0x1ca]=1;
            return data;
        }
    }

    private StampCard03? CurrentCard03(Festival old,int day) =>
        CardForWeek03(old,day,Activities.Read().Events.FirstOrDefault(x=>x.Id==2208)?.StartUtc);

    private static StampCard03? CardForWeek03(Festival old,int day,DateTimeOffset? start)
    {
        int week=(day-3)/7;
        return old.Weekly03.At(week,start.HasValue?Math.Min(week,(FestivalDay(start.Value)-3)/7):week);
    }

    private async Task PublishWeek03Async(Stream stream,GameSession s,Festival? beforeClear=null)
    {
        if (!CurrentPlayer(s) || s.Selected is not {} row || row.AccountId!=s.Account ||
            _store.PostgresUp || !VisibleTogether(2208)) return;
        var state=await EnsureAuctionStateAsync();
        byte[] data;
        string? hint=null;
        var clock=Clock03(s,row.Id);
        int week=-1;
        await _auctionLock.WaitAsync();
        try
        {
            if (!CurrentPlayer(s) || s.Selected!=row || !VisibleTogether(2208)) return;
            var old=ReadFestival(state,row.AccountId);
            if (CurrentCard03(old,FestivalDay(DateTimeOffset.UtcNow)) is not {} card) return;
            bool eligible=row.Level>=17;
            if (eligible && card.Live && card!=old.Weekly03)
            {
                var change=BeginAuctionChange(state);
                change.Added.Festivals[row.AccountId]=old with {Weekly03=card};
                if (!CommitAuctionChange(state,change)) return;
            }
            data=card.View(eligible);
            if (eligible && card.Live)
            {
                week=card.Week;
                bool first=clock.StampWeek!=week;
                if (card.CanStamp && (first || beforeClear!=null && beforeClear.Weekly03.Entry!=card.Entry &&
                    !beforeClear.Weekly03.CanStamp))
                {
                    var next=FestivalRules.WeekStamps[card.Stamps];
                    hint=$"第 {card.Stamps+1} 格可{(card.Signed?"补签":"签到")}，请回城领取{FestivalName(next.Item)} ×{next.Count}。";
                }
                else if (first && card.Stamps<FestivalRules.StampWeeks && (!card.Signed || card.Makeup))
                {
                    int need=card.Signed ? FestivalRules.ExtraClears : FestivalRules.WeekClears;
                    hint=$"本周还需通关 {Math.Max(0,need-card.Proper)} 次推荐地下城可{(card.Signed?"补签":"签到")}。";
                    hint+=SoloActivityHint(row.Level);
                }
                if (first)
                {
                    string due=string.Join("、",FestivalRules.TotalStamps.Where(card.Due).Select(g=>g.Threshold));
                    if (due.Length>0) hint+=$"第 {due} 格累计奖励可另领。";
                    if (card.Signed && card.Stamps>0 && card.Recipients is {Length:7} who &&
                        who[card.Stamps-1]>0 && who[card.Stamps-1]!=row.Id)
                        hint+=$"第 {card.Stamps} 格已寄至{OnlineMailbox(s,who,card.Stamps-1)}。";
                }
            }
        }
        finally { _auctionLock.Release(); }
        if (!CurrentPlayer(s) || s.Selected?.Id!=row.Id || !VisibleTogether(2208)) return;
        await SendAsync(stream,s,0,1084,data,"weekly-attendance1084");
        clock.StampWeek=week;
        if (hint!=null) await ActivityTextAsync(stream,s,"周周惊喜乐开怀 · "+hint);
    }

    private static Letter StampMail03(FestivalRules.Award prize) =>
        new("赛丽亚","周周惊喜乐开怀","[周周惊喜乐开怀] 签到奖励已送达，请查收。",prize.Item,prize.Count);

    private async Task<bool> HandleWeek03Async(Stream stream,GameSession s,ushort op,byte[] body)
    {
        // 普通和补签共用上方「领取」，下方「领取累积签到」没有客户端指定的档次。
        bool weekly=op==1107;
        bool valid=weekly ? body.Length==13 :
            op==681 && body.Length==16 && BitConverter.ToUInt32(body,0)==2208 &&
            BitConverter.ToUInt32(body,4)==0 && BitConverter.ToInt64(body,8)==0;
        string reason=!valid ? "请重新打开签到窗口。" :
            !VisibleTogether(2208) ? "活动未开启。" : "请回到城镇后再领。";
        int nextTotal=0;
        bool ok=valid && await FestivalOperationAsync(stream,s,2208,(row,old,day)=>
        {
            reason="需要 17 级以上角色。";
            if (row.Level<17) return null;
            reason="签到进度未同步，请重新打开窗口。";
            if (CurrentCard03(old,day) is not {Live:true} card ||
                card.Stamps<0 || card.Stamps>FestivalRules.StampWeeks) return null;
            var letters=new List<Letter>();
            if (weekly)
            {
                if (!card.CanStamp)
                {
                    reason=card.Stamps>=FestivalRules.StampWeeks ? "已完成全部 7 格签到。" :
                        card.Signed && !card.Makeup ? "本周已签，没有可补签的格子。" :
                        card.Signed ? $"补签还需通关 {FestivalRules.ExtraClears-card.Proper} 次推荐地下城。" :
                        card.Stamps>=card.Number ? "本周已完成签到。" :
                        $"本周还需通关 {FestivalRules.WeekClears-card.Proper} 次推荐地下城。";
                    if (card.Signed && card.Stamps>0 && !card.Makeup)
                        reason+=$"第 {card.Stamps} 格已寄至{OnlineMailbox(s,card.Recipients,card.Stamps-1)}。";
                    return null;
                }
                var gift=FestivalRules.WeekStamps[card.Stamps];
                if (gift.Threshold!=card.Stamps+1) return null;
                letters.Add(StampMail03(gift));
                // 超过本周 4 次的通关留给补签。每次补签扣 20 次，不得提前领未来周。
                card=card with {Stamps=card.Stamps+1,Extra=card.Extra+(card.Signed?1:0),
                    Recipients=RememberOnlineDelivery(card.Recipients,card.Stamps,row.Id,FestivalRules.StampWeeks),
                    Proper=card.Proper-(card.Signed?FestivalRules.ExtraClears:FestivalRules.WeekClears),
                    Signed=true};
                if (FestivalRules.TotalStamps.Any(g=>g.Threshold==card.Stamps && card.Due(g)))
                    nextTotal=card.Stamps;
            }
            else
            {
                foreach (var gift in FestivalRules.TotalStamps)
                {
                    if (!card.Due(gift)) continue;
                    card=card with {Claimed=card.Claimed|(1<<gift.Threshold),
                        TotalRecipients=RememberOnlineDelivery(card.TotalRecipients,gift.Threshold-1,row.Id,FestivalRules.StampWeeks)};
                    letters.Add(StampMail03(gift));
                }
            }
            if (letters.Count==0)
            {
                    string sent=string.Join("、",FestivalRules.TotalStamps.Where(g=>(card.Claimed&(1<<g.Threshold))!=0)
                        .Select(g=>$"{g.Threshold} 格已寄至{OnlineMailbox(s,card.TotalRecipients,g.Threshold-1)}"));
                    reason=card.Stamps>=6 ? "累积奖励已领取。" :
                        $"累计签到 {card.Stamps} 周，下一档需要 {(card.Stamps<3 ? 3 : 6)} 周。";
                    if (sent.Length!=0) reason+=sent+"。";
                return null;
            }
            reason="领取未保存，请稍后重试。";
            return new(old with {Weekly03=card},null,letters.ToArray());
        });
        await PublishWeek03Async(stream,s);
        if (ok && nextTotal>0 && CurrentPlayer(s))
            await ActivityTextAsync(stream,s,$"周周惊喜乐开怀 · 已签到 {nextTotal} 格，请另点下方的累积签到奖励。");
        if (!ok && CurrentPlayer(s)) await ActivityFeedbackAsync(stream,s,"周周惊喜乐开怀 · "+reason);
        if (!weekly) return await ReplyActivity03Async(stream,s,2208,body,ok,"weekly-total");
        await SendAsync(stream,s,1,1107,ok?new byte[]{1,0,0,0,0}:Packets.Fail(1),
            ok?"weekly-stamp1107":"weekly-rejected1107");
        return true;
    }
}
