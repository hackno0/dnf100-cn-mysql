#nullable enable
using System;
using System.IO;
using System.Threading.Tasks;

namespace FreshRoot;

public sealed partial class GameServer
{
    private async Task PublishActivity03TownAsync(Stream stream,GameSession s)
    {
        if (s.Selected is not {} current || !CurrentPlayer(s) || current.AccountId!=s.Account) return;
        var now=DateTimeOffset.UtcNow;
        var clock=Clock03(s,current.Id);
        clock.TownDay=FestivalDay(now);
        clock.Notice=s.LastActivityDisplay;
        clock.TownIds=Activities.VisibleEventIds();
        clock.PendingTown=false;
        if (clock.Forge!=null) await RefreshJewelForge03Async(stream,s);
        await SyncMayProgress03Async(stream,s,now,0,null,0,true);
        await PublishFlower03Async(stream,s);
        await PublishWeek03Async(stream,s);
        await PublishHoneyAsync(stream,s,flush:true);
        await PublishDustAsync(stream,s);
        await PublishSong03Async(stream,s);
        await PublishForestAsync(stream,s);
        await PublishSanctuaryDoorsAsync(stream,s);
        await PublishNeoAsync(stream,s);
        await PublishPixel03Async(stream,s);
        await PublishSky03Async(stream,s,full:true);
        await RefreshKnight03Async(stream,s);
        await PublishJewel03Async(stream,s);
        await PublishWorldTree03Async(stream,s);
    }

    private async Task PublishActivity03ClearAsync(Stream stream,GameSession s,RecommendedClear03? saved)
    {
        if (saved is { Previous:null } && CurrentPlayer(s))
            await ActivityFeedbackAsync(stream,s,"推荐地下城 · 本次推荐图活动次数未能保存，请回城查看各活动进度。");
        else if (saved!=null)
        {
            var now=DateTimeOffset.UtcNow;
            var previous=FestivalDay(now)==saved.Day ? saved.Previous : null;
            await SyncMayProgress03Async(stream,s,now,0,previous);
            await PublishFlower03Async(stream,s,previous);
            await PublishWeek03Async(stream,s,previous);
            await PublishSky03Async(stream,s);
        }
        await PublishJewel03Async(stream,s);
        // 攻坚战和森林关卡并非都在推荐地下城名单中。
        await PublishWorldTree03Async(stream,s);
    }

    private async Task PublishWorldTree03Async(Stream stream,GameSession s)
    {
        if (!CurrentPlayer(s) || s.Selected is not {} row || row.AccountId!=s.Account ||
            _store.PostgresUp || !VisibleTogether(4182)) return;
        var state=await EnsureAuctionStateAsync();
        Festival old;
        await _auctionLock.WaitAsync();
        try
        {
            if (!CurrentPlayer(s) || s.Selected!=row || !VisibleTogether(4182)) return;
            old=ReadFestival(state,row.AccountId);
        }
        finally { _auctionLock.Release(); }
        int day=FestivalDay(DateTimeOffset.UtcNow);
        if (day<old.Tree.Day) return;
        var tree=old.Tree.At(day);
        // N2163 按原表 ID 排列。中文说明的 04 / 05 与挑战编号相反，不能按字串后缀换行。
        // 原窗读取每行首个计数和末字节已领位，其余两字段仍保留本版默认值。
        var data=new byte[238];
        foreach (var rule in FestivalRules.TreeMissions)
        {
            bool challenge=rule.Group=="challenge";
            int slot=challenge?8+rule.Id:rule.Id;
            var paid=rule.Group switch
            {
                "daily"=>tree.DailyMask,"weekly"=>tree.WeeklyMask,"challenge"=>tree.ChallengeMask,
                _=>throw new InvalidDataException("未知世界树任务分组。")
            };
            int progress=Math.Clamp(tree.Count(rule,old),0,rule.Goal);
            BitConverter.GetBytes(progress).CopyTo(data,13*slot);
            data[13*slot+12]=(byte)((paid>>rule.Id)&1);
        }
        BitConverter.GetBytes(tree.Points).CopyTo(data,234);
        await SendAsync(stream,s,0,2163,data,"world-tree-live2163");
    }

    private async Task<bool> HandleWorldTree03Async(Stream stream,GameSession s,byte[] body)
    {
        int group=body.Length==12 ? BitConverter.ToInt32(body,4) : 0;
        int index=body.Length==12 ? BitConverter.ToInt32(body,8) : -1;
        string? kind=(group,index) switch
        {
            (1,>=0 and <4)=>"daily",(1,>=4 and <8)=>"weekly",
            (2,>=0 and <10)=>"challenge",_=>null
        };
        bool ok=kind!=null && await ClaimTreeAsync(stream,s,kind,index,FestivalDay(DateTimeOffset.UtcNow));
        await PublishWorldTree03Async(stream,s);
        if (!ok && CurrentPlayer(s))
            await ActivityFeedbackAsync(stream,s,"精灵传说·世界树 · 本次未发奖，请核对任务进度和已领标记，已达标的未领任务可重试");
        return await ReplyActivity03Async(stream,s,4182,body,ok,"tree");
    }

    private async Task<bool> ReplyActivity03Async(Stream stream,GameSession s,uint id,byte[] body,
        bool ok,string topic)
    {
        var ack=new byte[ok?45:47];
        int offset=ok?1:3;
        ack[0]=ok?(byte)1:(byte)0;
        if (!ok) BitConverter.GetBytes((ushort)19).CopyTo(ack,1);
        BitConverter.GetBytes(id).CopyTo(ack,offset);
        if (body.Length>4 && body.Length<=44 && body.Length%4==0)
            Buffer.BlockCopy(body,4,ack,offset+4,body.Length-4);
        await SendAsync(stream,s,1,681,ack,topic+(ok?"-ok681":"-rejected681"));
        return true;
    }
}
