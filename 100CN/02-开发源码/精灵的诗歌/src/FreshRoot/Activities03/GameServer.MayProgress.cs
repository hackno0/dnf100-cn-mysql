#nullable enable
using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;

namespace FreshRoot;

public sealed partial class GameServer
{
    partial void EnterActivity03(Stream stream,GameSession s,ref Task result) =>
        result=PublishActivity03TownAsync(stream,s);

    partial void RecordActivity03Clear(Stream stream,GameSession s,RecommendedClear03? saved,ref Task result)
    {
        if (s.SettlementPublished && s.ForestRun==null && s.DungeonEnteredAt!=default &&
            s.Selected!=null)
            result=PublishActivity03ClearAsync(stream,s,saved);
    }

    partial void RecordActivity03Fatigue(Stream stream,GameSession s,int used,DateTimeOffset now,ref Task result)
    {
        if (used>0) result=SyncMayProgress03Async(stream,s,now,used,null,JarEvent03);
    }

    // 通关与实扣疲劳走公共结算点。进城与被拒绝的界面操作只投影现有数据。
    private async Task SyncMayProgress03Async(Stream stream,GameSession s,DateTimeOffset now,int used,
        Festival? beforeClear,ushort only=0,bool entering=false)
    {
        if (!CurrentPlayer(s) || s.Selected is not {} row || row.AccountId!=s.Account ||
            row.Level<1 || _store.PostgresUp) return;
        bool panda=only!=JarEvent03 && TryMayPeriod(PandaEvent03,now,out _,out _);
        bool jar=only!=PandaEvent03 && TryMayPeriod(JarEvent03,now,out _,out _);
        if (!panda && !jar) return;

        int day=FestivalDay(now);
        bool clear=beforeClear!=null;
        var state=await EnsureAuctionStateAsync();
        JarProgress03? jarView=null;
        string? jarHint=null;
        var clock=Clock03(s,row.Id);
        PandaProgress03? pandaView=null;
        await _auctionLock.WaitAsync();
        try
        {
            if (!CurrentPlayer(s) || s.Selected!=row) return;
            var old=ReadFestival(state,row.AccountId);
            var next=old;
            if (panda && day>=old.Panda03.Day && TryMayPeriod(PandaEvent03,now,out _,out _))
            {
                // 换日刷新不能在原窗倒计时中途下发空牌桌。新登录、通关仍按当天记录。
                bool playing=!clear && !entering && day>old.Panda03.Day && old.Panda03.Round is {} live &&
                    _pandaOwners03.TryGetValue(s,out var owner) && live.Owns(row,owner.Token) &&
                    live.InTime(now.ToUnixTimeMilliseconds());
                var p=playing ? old.Panda03 : old.Panda03.At(day);
                if (entering && p.Round is {} round &&
                    (!_pandaOwners03.TryGetValue(s,out var active) || !round.Owns(row,active.Token)))
                {
                    // 已完成六对时保留分数，信已随最后一对保存。未完成时保留已用掉的次数。
                    p=p with {Round=null,Score=round.CompletedPaid ? round.Pairs : 0};
                }
                if (p!=old.Panda03 && entering) next=next with {Panda03=p};
                if (!clear || p!=beforeClear!.Panda03) pandaView=p;
            }
            if (jar && day>=old.Jar03.Day && TryMayPeriod(JarEvent03,now,out _,out _))
            {
                var p=old.Jar03.At(day);
                if (used>0) p=p.Spend(used);
                if (p!=old.Jar03 && (used>0 || entering)) next=next with {Jar03=p};
                var previous=(beforeClear??old).Jar03;
                if (!clear && used==0 || p!=previous) jarView=p;
                bool first=clock.FragmentHintDay!=day;
                string due=string.Join("、",Enumerable.Range(1,4).Where(i=>p.Reward(i)>0 &&
                    (first || previous.At(day).Reward(i)==0)).Select(i=>
                    (i switch {1=>"每日通关",2=>"每周通关",3=>"累计疲劳",_=>"累计通关"})+$" ×{p.Reward(i)}"));
                if (due.Length>0) jarHint=$"可领碎片 {due}。请回城点领取，奖励寄到领取角色邮箱。";
                else if (first && row.Level>=17 && p.Today<3)
                    jarHint=$"今日推荐图 {p.Today}/3，任务奖励需手领。地面碎片需拾取，每天最多 40 个，存入账号材料栏。";
            }
            if (next!=old)
            {
                var change=BeginAuctionChange(state);
                change.Added.Festivals[row.AccountId]=next;
                if (!CommitAuctionChange(state,change)) return;
            }
        }
        finally { _auctionLock.Release(); }
        if (!CurrentPlayer(s) || s.Selected?.Id!=row.Id) return;
        if (jarView!=null && VisibleTogether(JarEvent03))
        {
            await SendAsync(stream,s,0,538,jarView.View(),"jar-progress538");
            clock.FragmentHintDay=day;
            if (jarHint!=null) await ActivityTextAsync(stream,s,"袖珍罐碎片不要扔 · "+jarHint);
        }
        if (pandaView!=null) await SendAsync(stream,s,0,2166,pandaView.View(),"panda-progress2166");
    }
}
