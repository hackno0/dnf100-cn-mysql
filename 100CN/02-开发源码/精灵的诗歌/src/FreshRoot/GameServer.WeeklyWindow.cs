#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading.Tasks;

namespace FreshRoot;

public sealed partial class GameServer
{
    // 38.9.12.0, 0914 WeeklyMissionSystemRenewal. The client reads one
    // 225-byte structure. Each task is identified by its table index, each
    // reward by its zero-based button. Only this character's flags go here.
    private static byte[] WeeklyMissionView(GameSession s,CharRow row,WeeklyFacts log)
    {
        var body=new byte[225];
        void Write(int at,int value) => BitConverter.TryWriteBytes(body.AsSpan(at,4),value);
        Write(0,log.Points);
        uint mask=log.Claimed.GetValueOrDefault(row.Id);
        for (int tier=0;tier<FestivalRules.WeeklyPoints.Length;tier++)
            body[4+tier]=(byte)((mask>>tier)&1);
        foreach (var task in FestivalRules.WeeklyMissions)
        {
            int pos=9+12*(task.Id-1);
            Write(pos,task.Id);
            Write(pos+4,Math.Clamp(log.Counts[task.Id-1],0,task.Goal));
        }
        int slot=0;
        foreach (var claim in log.Claimed)
        {
            if (claim.Key<=0 || claim.Value==0 || slot>=FestivalRules.WeeklyCharacterCap) continue;
            int pos=105+40*slot++;
            Write(pos+4,claim.Key);
            // Compare with the current roster first to pick up renames.
            // A removed character's slot is still reserved for this week.
            string? name=claim.Key==row.Id ? row.Name :
                s.Roster.FirstOrDefault(c=>c.Id==claim.Key && c.AccountId==row.AccountId)?.Name
                ?? log.ClaimNames?.GetValueOrDefault(claim.Key);
            if (string.IsNullOrEmpty(name)) continue;
            var bytes=Encoding.GetEncoding(54936).GetBytes(name);
            if (bytes.Length<=31) bytes.CopyTo(body,pos+8);
        }
        return body;
    }

    private async Task PublishWeeklyAsync(Stream stream,GameSession s)
    {
        if (_store.PostgresUp || !CurrentPlayer(s) || s.Selected is not {} row ||
            row.AccountId!=s.Account || !VisibleTogether(2615)) { s.WeeklyView=null; return; }
        long revision=Activities.Read().Revision;
        int week=FestivalRules.ThursdayWeek(DateTimeOffset.UtcNow);
        var state=await EnsureAuctionStateAsync();
        byte[] body;
        await _auctionLock.WaitAsync();
        try
        {
            if (!CurrentPlayer(s) || s.Selected?.Id!=row.Id || s.Account!=row.AccountId ||
                !VisibleTogether(2615) || Activities.Read().Revision!=revision) return;
            var log=ReadFestival(state,row.AccountId).Weekly;
            if (log.Week>week || log.Claimed==null || log.Counts is not {Length:8}) return;
            body=WeeklyMissionView(s,row,log.Week==week ? log : new WeeklyFacts {Week=week});
        }
        finally { _auctionLock.Release(); }
        await SendAsync(stream,s,0,2110,body,"weekly-mission-2110");
        if (s.Selected?.Id==row.Id && s.Account==row.AccountId)
            s.WeeklyView=(row.Id,week,revision);
    }

    private async Task RefreshWeeklyPeriodAsync(Stream stream,GameSession s)
    {
        if (s.Selected is not {} row || !VisibleTogether(2615))
        {
            s.WeeklyView=null;
            return;
        }
        if (s.WeeklyView is {} view && view.Character==row.Id &&
            view.Week==FestivalRules.ThursdayWeek(DateTimeOffset.UtcNow) &&
            view.Revision==Activities.Read().Revision) return;
        // Reopening GM or crossing Thursday refreshes the window, never a login.
        await PublishWeeklyAsync(stream,s);
    }

    private async Task ClaimWeeklyButtonAsync(Stream stream,GameSession s,byte[] body)
    {
        // Original button sends a 21-byte structure. Its two request fields
        // start at 13. The preceding bytes carry no right to a different role.
        int tier=body.Length==21 && BitConverter.ToInt32(body,13)==0
            ? BitConverter.ToInt32(body,17) : -1;
        bool ok=tier>=0 && tier<FestivalRules.WeeklyPoints.Length &&
            s.WeeklyView is {} view && s.Selected?.Id==view.Character &&
            Activities.Read().Revision==view.Revision &&
            await ClaimWeeklyAsync(stream,s,view.Week,tier,view.Character,view.Revision);
        if (ok)
        {
            // Success flag followed by the original twelve-byte reply.
            byte[] reply=new byte[13];
            reply[0]=1;
            BitConverter.TryWriteBytes(reply.AsSpan(5,4),tier);
            await SendAsync(stream,s,1,1919,reply,"weekly-claim-1919");
            if (tier==FestivalRules.WeeklyPoints.Length-1) await RefreshPassViewAsync(stream,s);
        }
        else
        {
            await SendAsync(stream,s,1,1919,Packets.Fail(20),"weekly-claim-denied-1919");
            if (CurrentPlayer(s) && s.Phase=="Town")
                await ExplainWeeklyFailureAsync(stream,s,tier);
        }
        if (CurrentPlayer(s) && s.Phase=="Town") await PublishWeeklyAsync(stream,s);
    }

    private async Task ExplainWeeklyFailureAsync(Stream stream,GameSession s,int tier)
    {
        if (s.Selected is not {} row) return;
        string reason="活动、角色或周次已变化，请重新打开每周任务。";
        if (tier>=0 && tier<FestivalRules.WeeklyPoints.Length && VisibleTogether(2615) &&
            s.WeeklyView is {} view && view.Character==row.Id && view.Week==ActiveMissionWeek() &&
            view.Revision==Activities.Read().Revision)
        {
            var state=await EnsureAuctionStateAsync();
            WeeklyFacts log;
            await _auctionLock.WaitAsync();
            try { log=ReadFestival(state,row.AccountId).Weekly; }
            finally { _auctionLock.Release(); }
            if (log.Week==view.Week && log.Claimed!=null && log.Counts is {Length:8})
            {
                int goal=FestivalRules.WeeklyPoints[tier].Threshold;
                reason=(log.Claimed.GetValueOrDefault(row.Id)&(1u<<tier))!=0
                    ? "当前角色本周已领取这档，奖励通过邮箱发放。"
                    : log.Points<goal ? $"当前 {log.Points} 分，领取这档需要 {goal} 分。"
                    : !log.Claimed.ContainsKey(row.Id) && log.Claimed.Count>=FestivalRules.WeeklyCharacterCap
                    ? $"本周已有 {FestivalRules.WeeklyCharacterCap} 名角色绑定，请使用已绑定角色。"
                    : "奖励保存没有完成，请稍后重试。";
            }
        }
        if (s.Selected?.Id==row.Id && s.Account==row.AccountId)
            await ActivityFeedbackAsync(stream,s,"每周任务 · "+reason);
    }
}
