#nullable enable
using System;
using System.IO;
using System.Threading.Tasks;

namespace FreshRoot;

public sealed partial class GameServer
{
    private async Task<bool> FinishNeoAsync(Stream stream,GameSession s)
    {
        if (!NeoUnlocked(s) || s.Selected is not {} row || s.Neo is not {} run || !s.SettlementStarted ||
            !run.Won(s)) return false;
        if (run.Settled) return true;

        var state=await EnsureAuctionStateAsync();
        string message;
        bool mailed=false;
        await _auctionLock.WaitAsync();
        try
        {
            if (s.Selected!=row || !NeoUnlocked(s) || !run.Won(s)) return false;
            var old=ReadFestival(state,row.AccountId);
            int day=FestivalDay(DateTimeOffset.UtcNow);
            if (old.Neo is not {} current || current.Day>day ||
                !current.Entries.TryGetValue(row.Id,out var entry) || run.Token!=entry.Token) return false;
            if (entry.Cleared)
            {
                run.Settled=true;
                return true;
            }
            var change=BeginAuctionChange(state);
            var book=current.ForDay(day);
            int index=Array.IndexOf(book.Missions,run.Source.Dungeon);
            var gate=NeoDimensionCN.Gates[run.Stage-1];
            if (day!=run.Day) message="本局跨过早上 6 点，今日任务已刷新，请重新选择任务图。";
            else if (index<0) message="此图不在今日的三项次元任务中。";
            else if ((book.Paid&(1<<index))!=0) message="今天已经领取过该图的任务奖励。";
            else if (book.Level<gate.Min || book.Level>gate.Max || NeoDimensionCN.Rating(book.Level)!=run.Tier)
                message="通关难度与当前评级不符。按 Ins 查看任务，选择相应次元。";
            else
            {
                int amount=book.Level<60 ? NeoDimensionCN.MissionExperience[run.Tier] : 0;
                book=book.Experience(amount) with { Paid=book.Paid|(1<<index) };
                QueueAuctionMail(change.Added,row.Id,row.AccountId,"船长鲁特","魂·异界次元任务奖励",
                    "已完成今天的次元任务。请收下精炼的次元精髓礼盒，开启后可在船长鲁特处兑换物品。",
                    0,0,[(NeoDimensionCN.DailyLetter,1L)]);
                mailed=true;
                message=(amount==0 ? "次元等级已满。" : $"次元经验 +{amount}，当前次元等级 {book.Level}。")+
                    "精炼的次元精髓礼盒（9个）×1 已发到当前角色邮箱。";
            }
            change.Added.Festivals[row.AccountId]=old with { Neo=book.Put(row.Id,entry with {Cleared=true}) };
            if (!CommitAuctionChange(state,change)) return false;
            run.Settled=true;
        }
        finally { _auctionLock.Release(); }

        if (mailed) await AlarmMailboxAsync(row.Id);
        if (s.Selected?.Id==row.Id && CurrentPlayer(s))
        {
            await PublishNeoAsync(stream,s);
            await ActivityFeedbackAsync(stream,s,"魂·异界 · "+message);
        }
        return true;
    }
}
