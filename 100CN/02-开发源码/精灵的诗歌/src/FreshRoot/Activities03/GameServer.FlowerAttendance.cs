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
        public FlowerTasks03 Flower03 { get; init; } = new();
    }

    private sealed record FlowerTasks03(int Day=-1,int Proper=0,int Character=0,long Entry=0,
        int Paid=-1,int LastStart=0,int DailyRecipient=0,int[]? BouquetRecipients=null)
    {
        public FlowerTasks03 At(int day,int count)
        {
            var next=this;
            // 早期自动随日奖发过的档位仍视为已发放，防止更新后再领一次。
            if (Paid<0)
            {
                int mask=0;
                for (int i=0;i<FestivalRules.Bouquets.Length;i++)
                    if (count>=FestivalRules.Bouquets[i].Threshold) mask|=1<<i;
                next=next with {Paid=mask};
            }
            return day>Day ? next with {Day=day,Proper=0,LastStart=count,DailyRecipient=0} : next;
        }

        public bool Available(int slot,int count) =>
            slot>=0 && slot<FestivalRules.Bouquets.Length && (Paid&(1<<slot))==0 &&
            count>=FestivalRules.Bouquets[slot].Threshold;
    }

    private static Letter FlowerLetter03(FestivalRules.Award a) =>
        new("赛丽亚","赛丽亚的瑰丽花篮","[赛丽亚的瑰丽花篮]活动奖励已到达， 请注意查收。",a.Item,a.Count);

    private async Task PublishFlower03Async(Stream stream,GameSession s,Festival? beforeClear=null)
    {
        if (!CurrentPlayer(s) || s.Selected is not {} row || row.AccountId!=s.Account ||
            _store.PostgresUp || !VisibleTogether(2370)) return;
        var state=await EnsureAuctionStateAsync();
        byte[] data=new byte[37];
        string? hint=null;
        var clock=Clock03(s,row.Id);
        int shownDay=-1;
        await _auctionLock.WaitAsync();
        try
        {
            if (!CurrentPlayer(s) || s.Selected!=row || !VisibleTogether(2370)) return;
            var old=ReadFestival(state,row.AccountId);
            int day=FestivalDay(DateTimeOffset.UtcNow);
            if (old.Flower03.Day>day || old.FlowerDay>day) return;
            var p=old.Flower03.At(day,old.FlowerCount);
            // N1198 短表。四个累计按钮分占 1、2、3、5，第四个位置留给当天推荐图次数。
            BitConverter.GetBytes(2370).CopyTo(data,0);
            void Set(int key,int n) => BitConverter.GetBytes(n).CopyTo(data,5+4*key);
            int count=old.FlowerCount;
            Set(0,count);
            for (int i=0;i<4;i++) Set(i==3?5:i+1,p.Available(i,count)?1:0);
            Set(4,p.Proper);
            Set(6,p.Proper>=2 && old.FlowerDay<day && count<FestivalRules.Flowers.Length ? 1:0);
            Set(7,old.FlowerDay==day?p.LastStart:count);
            shownDay=day;
            bool first=clock.FlowerDay!=day;
            if (count<FestivalRules.Flowers.Length && old.FlowerDay<day)
            {
                if (p.Proper>=2 && (first || beforeClear!=null && p.Entry!=beforeClear.Flower03.Entry))
                    hint="今天已通关 2 次。请用想收奖励的角色回城打开花篮，已打开时请关掉再开。签到成功后奖励会寄到该角色邮箱。累计奖励请另点领取。";
                else if (first && row.Level>=17 && p.Proper<2)
                    hint=$"今天还需通关 {2-p.Proper} 次推荐地下城。"+(VisibleTogether(2208)?"":SoloActivityHint(row.Level));
            }
            if (first)
            {
                if (old.FlowerDay==day && p.DailyRecipient>0 && p.DailyRecipient!=row.Id)
                    hint+=$"今天的签到奖励已寄至{OnlineMailbox(s,p.DailyRecipient)}。";
                string due=string.Join("、",FestivalRules.Bouquets.Where((_,i)=>p.Available(i,count)).Select(g=>g.Threshold));
                if (due.Length>0) hint+=$"第 {due} 格累计奖励可另领。";
            }
        }
        finally { _auctionLock.Release(); }
        if (!CurrentPlayer(s) || s.Selected?.Id!=row.Id || !VisibleTogether(2370)) return;
        await SendAsync(stream,s,0,1198,data,"flower-progress1198");
        clock.FlowerDay=shownDay;
        if (hint!=null) await ActivityTextAsync(stream,s,"赛丽亚的瑰丽花篮 · "+hint);
    }

    private async Task<bool> HandleFlower03Async(Stream stream,GameSession s,ushort op,byte[] body)
    {
        int slot=op==1288 && body.Length==17 ? BitConverter.ToInt32(body,13) : -1;
        bool valid=op==681 ? body.Length==4 && BitConverter.ToUInt32(body,0)==2370 :
            op==1288 && slot is >=0 and <4;
        string reason=!valid ? "请重新打开花篮。" :
            !VisibleTogether(2370) ? "活动未开启。" : "请回到城镇后再领。";
        string milestone="";
        bool ok=valid && await FestivalOperationAsync(stream,s,2370,(row,old,day)=>
        {
            reason="签到进度未同步，请重新打开花篮。";
            if (old.Flower03.Day>day || old.FlowerDay>day) return null;
            var p=old.Flower03.At(day,old.FlowerCount);
            if (op==1288)
            {
                if (!p.Available(slot,old.FlowerCount))
                {
                    int goal=FestivalRules.Bouquets[slot].Threshold;
                    reason=old.FlowerCount<goal ? $"已签到 {old.FlowerCount} 格，这一档需要 {goal} 格。" :
                        $"第 {goal} 格的累积奖励已寄至{OnlineMailbox(s,p.BouquetRecipients,slot)}。";
                    return null;
                }
                reason="累积奖励未保存，请稍后重试。";
                return new(old with { Flower03=p with {Paid=p.Paid|(1<<slot),
                    BouquetRecipients=RememberOnlineDelivery(p.BouquetRecipients,slot,row.Id)} },null,
                    [FlowerLetter03(FestivalRules.Bouquets[slot])]);
            }
            int begin=old.FlowerCount;
            if (begin<0) return null;
            if (begin>=FestivalRules.Flowers.Length || p.Proper<2 || old.FlowerDay==day)
            {
                reason=begin>=FestivalRules.Flowers.Length ? "已集齐 32 格，请查看未领的累积奖励。" :
                    old.FlowerDay==day ? $"今天已签到，奖励已寄至{OnlineMailbox(s,p.DailyRecipient)}。" :
                    row.Level<17 ? "请用 17 级以上的角色通关推荐地下城。" :
                    $"今天还需通关 {2-p.Proper} 次推荐地下城。";
                return null;
            }
            bool weekend=DateOnly.FromDayNumber(day).DayOfWeek is DayOfWeek.Saturday or DayOfWeek.Sunday;
            int end=Math.Min(begin+(weekend?2:1),FestivalRules.Flowers.Length);
            var daily=new List<Letter>();
            for (int i=begin;i<end;i++)
            {
                var prize=FestivalRules.Flowers[i];
                if (prize.Threshold!=i) return null;
                daily.Add(FlowerLetter03(prize));
            }
            reason="签到未保存，请稍后重试。";
            milestone=string.Join("、",FestivalRules.Bouquets.Where((g,i)=>g.Threshold>begin &&
                p.Available(i,end)).Select(g=>g.Threshold));
            return new(old with {FlowerCount=end,FlowerDay=day,Flower03=p with {LastStart=begin,DailyRecipient=row.Id}},
                null,daily.ToArray());
        });
        await PublishFlower03Async(stream,s);
        if (ok && milestone.Length!=0 && CurrentPlayer(s))
            await ActivityTextAsync(stream,s,$"赛丽亚的瑰丽花篮 · 第 {milestone} 格累计奖励已达标，请另点领取。");
        if (!ok && CurrentPlayer(s)) await ActivityFeedbackAsync(stream,s,"赛丽亚的瑰丽花篮 · "+reason);
        if (op==681) return await ReplyActivity03Async(stream,s,2370,body,ok,"flower");
        await SendAsync(stream,s,1,1288,ok?new byte[6]{1,0,0,0,0,(byte)slot}:Packets.Fail(1),
            ok?"flower-milestone1288":"flower-rejected1288");
        return true;
    }

    partial void HandleEvent03(Stream stream,GameSession s,ushort op,byte[] body,ref Task<bool> result)
    {
        if (op==680 && body.Length>=4 && BitConverter.ToUInt32(body,0)==HoneyTimeCN.Id)
            result=HandleHoneyAsync(stream,s,body);
        else if (op==680 && body.Length>=4 && BitConverter.ToUInt32(body,0)==322)
            result=MakeSummerDrink03Async(stream,s,body);
        else if (op==680 && body.Length>=4 && BitConverter.ToUInt32(body,0)==601)
            result=HandlePixel03Async(stream,s,op,body);
        else if (op==680 && body.Length>=4 && BitConverter.ToUInt32(body,0)==2557)
            result=HandleSky03Async(stream,s,op,body);
        else if (op is 1285 or 1286 or 1287) result=HandleKnight03Async(stream,s,op,body);
        else if (op==1288) result=HandleFlower03Async(stream,s,op,body);
        else if (op==1107) result=HandleWeek03Async(stream,s,op,body);
        else if (op is 1953 or 1954 or 1955) result=HandleSong03Async(stream,s,op,body);
    }
}
