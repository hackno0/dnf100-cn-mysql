#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;

namespace FreshRoot;

public sealed partial class GameServer
{
    // Both original event objects must be present (DNF 38.9.12.0, C3E970).
    // One account ledger and one GM setting are shared by the two panels.
    internal sealed record JourneyView(int Character,int Day,long Schedule,long Version,int[] Taken,
        long Dismantled=0,bool Refresh=false);

    private static void MarkJourneyChange(GameSession s,int character)
    {
        if (s.JourneyShown is {Refresh:false} view && view.Character==character)
            s.JourneyShown=view with {Refresh=true};
    }

    private static bool ReadableJourney(JourneyBook j,int day) =>
        j.Day<=day && j.Version is >=0 and < long.MaxValue && j.Power>=0 &&
        j.Taken is { Length:12 } && j.Taken.All(k=>k is >=0 and <=9) &&
        j.Progress is { Length:12 } && j.Progress.All(n=>n>=0) &&
        j.PeriodClaims!=null && (j.Gifts>>27)==0;

    private static long JourneyValue(Festival f,int slot) =>
        // The native UI multiplies both fields by 1000 for the online
        // counter, then divides elapsed milliseconds by 1000 for display.
        slot==6 ? Math.Max(0,f.ExploreTime.TotalMs/1000) : f.Journey.Progress[slot];

    // N1785 is a fixed header and twelve (progress, number already taken) pairs.
    // The UI asks for (stage - 1); 10 means all nine stages are complete.
    private static byte[] JourneyChallenges(Festival f)
    {
        var j=f.Journey;
        var bytes=new List<byte>(78);
        Wire.PutU32(bytes,(uint)j.Power);
        int level=1+DanjinJourneyTable.Gifts.Count(g=>g.Slot%3==2 && j.Power>=g.Power);
        Wire.PutU16(bytes,checked((ushort)Math.Min(level,DanjinJourneyTable.PowerStepForSendAll)));
        for (int slot=0;slot<12;slot++)
        {
            Wire.PutU32(bytes,(uint)Math.Min(int.MaxValue,JourneyValue(f,slot)));
            Wire.PutU16(bytes,(ushort)j.Taken[slot]);
        }
        return bytes.ToArray();
    }

    // Original event_312_abaddon_msg1..9. The normal tab contains daily
    // and weekly rows. The optional PC-room tab is not a second weekly tab.
    private static int[] JourneyRegularValues(JourneyBook j)
    {
        int[] values=[j.LoginDay==j.Day ? 1 : 0,j.TodayProper,j.TodayMonsters,0,
            j.WeekLogins,j.WeekProper,j.WeekGrowth,j.WeekRaids,0];
        // [mission complete] counts only its named prerequisites. Do not
        // count the meta mission itself, a previous period or a PC-room row.
        foreach (var i in new[]{0,1,2,4,5,6,7})
            if (values[i]>=DanjinJourneyTable.PeriodTasks[i].Goal) values[i<3?3:8]++;
        return values;
    }

    private static string JourneyKey(JourneyBook j,int slot) =>
        (slot<4 ? "D"+j.Day : "W"+j.Week)+"/"+slot;

    // N1292 carries a count followed by byte index, byte taken, ushort value.
    private static byte[] JourneyRegular(JourneyBook j)
    {
        int[] values=JourneyRegularValues(j);
        var bytes=new List<byte>(1+4*values.Length){(byte)values.Length};
        for (int i=0;i<values.Length;i++)
        {
            bytes.Add((byte)i);
            bytes.Add(j.PeriodClaims.Contains(JourneyKey(j,i)) ? (byte)1 : (byte)0);
            Wire.PutU16(bytes,(ushort)Math.Clamp(values[i],0,ushort.MaxValue));
        }
        return bytes.ToArray();
    }

    private async Task PublishJourneyAsync(Stream stream,GameSession s,bool rollover=false)
    {
        if (_store.PostgresUp || s.Phase!="Town" || !CurrentPlayer(s) ||
            s.Selected is not { Level:>=1 } row || !VisibleTogether(312,389))
        { s.JourneyShown=null; return; }
        int day=FestivalDay(DateTimeOffset.UtcNow);
        long schedule=Activities.Read().Revision;
        bool samePeriod=s.JourneyShown is {} previous && previous.Character==row.Id &&
            previous.Day==day && previous.Schedule==schedule;
        long dismantled=_store.JourneyDismantledTotal(row.AccountId);
        if (rollover && samePeriod && s.JourneyShown is {Refresh:false} displayed &&
            displayed.Dismantled>=dismantled) return;
        if (rollover && !samePeriod) await UpdateJourneyAsync(s,JourneyFact.Login);
        s.JourneyShown=null;
        var state=await EnsureAuctionStateAsync();
        Festival f;
        await _auctionLock.WaitAsync();
        try
        {
            if (!CurrentPlayer(s) || s.Selected?.Id!=row.Id || s.Account!=row.AccountId ||
                s.Phase!="Town" || Activities.Read().Revision!=schedule || !VisibleTogether(312,389)) return;
            f=ReadFestival(state,row.AccountId);
            if (!ReadableJourney(f.Journey,day)) return;
            var history=f.Journey;
            if(history.DismantledApplied>=0 && dismantled>history.DismantledApplied)
            {
                long added=dismantled-history.DismantledApplied;
                if(history.Progress[11]>long.MaxValue-added)return;
                long[] progress=[..history.Progress];
                progress[11]+=added;
                f=f with {Journey=history with {Progress=progress,DismantledApplied=dismantled,
                    Version=history.Version+1}};
                var change=BeginAuctionChange(state);
                change.Added.Festivals[row.AccountId]=f;
                if(!CommitAuctionChange(state,change))
                {
                    _log.Write($"journey-disassembly-sync-deferred char={row.Id}");
                    return;
                }
            }
        }
        finally { _auctionLock.Release(); }
        var j=f.Journey.At(day);
        await SendAsync(stream,s,0,1292,JourneyRegular(j),"journey-period1292");
        await SendAsync(stream,s,0,1785,JourneyChallenges(f),"journey-challenges1785");
        if (s.Selected?.Id==row.Id && s.Account==row.AccountId)
            s.JourneyShown=new(row.Id,day,schedule,j.Version,[..j.Taken],j.DismantledApplied);
    }

    // Only an actual increase across the PVF threshold generates a letter.
    // Mail, task step, power and the receipt bitmap are committed together.
    private static Purchase? AddJourneyPower(Festival f,JourneyBook changed,int points,
        DanjinJourneyTable.Regular? mission=null)
    {
        if (points<=0 || changed.Power>int.MaxValue-points || changed.Version==long.MaxValue) return null;
        int power=changed.Power+points;
        uint flags=changed.Gifts;
        var letters=new List<Letter>();
        void Award(long item,int count) =>
            letters.Add(new("土罐","阿拉德流浪之旅","[与土罐携手 阿拉德流浪之旅]活动奖励已送达， 请注意查收。",
                item,count));
        if (mission!=null) Award(mission.Item,mission.Count);
        foreach (var gift in DanjinJourneyTable.Gifts)
        {
            if (gift.Power<=changed.Power || gift.Power>power || (flags&(1u<<gift.Slot))!=0) continue;
            flags|=1u<<gift.Slot;
            Award(gift.Item,gift.Quantity);
        }
        return new(f with {Journey=changed with {Power=power,Gifts=flags,Version=changed.Version+1}},null,letters.ToArray());
    }

    private async Task<bool> ClaimJourneyAsync(Stream stream,GameSession s,uint id,int slot,JourneyView shown)
    {
        string reason="进度已变化，请按刷新后的任务列表领取。";
        int points=0,total=0;
        bool mailed=false;
        bool ok=await FestivalOperationAsync(stream,s,389,(row,f,day)=>
        {
            if (row.Id!=shown.Character || row.Level<1 || day!=shown.Day || !ReadableJourney(f.Journey,day) ||
                shown.Version!=f.Journey.Version || shown.Schedule!=Activities.Read().Revision ||
                !VisibleTogether(312,389)) return null;
            var j=f.Journey.At(day);
            Purchase? Complete(JourneyBook changed,int added,DanjinJourneyTable.Regular? mission=null)
            {
                reason="奖励未保存，请刷新后重试。";
                var result=AddJourneyPower(f,changed,added,mission);
                if (result!=null)
                {
                    points=added;
                    total=result.State.Journey.Power;
                    mailed=result.Letters.Length!=0;
                }
                return result;
            }
            if (id==389 && (uint)slot<12)
            {
                int tier=j.Taken[slot];
                if (tier!=shown.Taken[slot]) return null;
                if (tier>=9) { reason="该挑战的9档奖励已全部领取。"; return null; }
                var rule=DanjinJourneyTable.Tasks[slot];
                long value=JourneyValue(f,slot);
                if (value<rule.Goals[tier])
                {
                    reason=slot==6 ? $"还需在线{(rule.Goals[tier]-value+59)/60}分钟才能领取下一档。" :
                        $"第{tier+1}档进度为{value}/{rule.Goals[tier]}，尚未达标。";
                    return null;
                }
                int[] next=[..j.Taken];
                next[slot]++;
                return Complete(j with {Taken=next},rule.Power[tier]);
            }
            if (id==312 && (uint)slot<DanjinJourneyTable.PeriodTasks.Length)
            {
                var rule=DanjinJourneyTable.PeriodTasks[slot];
                string key=JourneyKey(j,slot);
                if (j.PeriodClaims.Contains(key))
                {
                    reason=slot<4 ? "今天已领取该任务奖励。" : "本周已领取该任务奖励。";
                    return null;
                }
                int value=JourneyRegularValues(j)[slot];
                if (value<rule.Goal) { reason=$"任务进度为{value}/{rule.Goal}，尚未达标。"; return null; }
                return Complete(j with {PeriodClaims=[..j.PeriodClaims,key]},rule.Power,rule);
            }
            return null;
        });
        if (CurrentPlayer(s) && s.Selected?.Id==shown.Character)
        {
            if (!ok) await ActivityFeedbackAsync(stream,s,"阿拉德流浪之旅 · "+reason);
            else
            {
                string progress=$"阿拉德流浪之旅 · 探索度 +{points}，累计{total}。";
                // FestivalOperationAsync already reports every committed attachment.
                if (mailed) await ActivityTextAsync(stream,s,progress);
                else await ActivityFeedbackAsync(stream,s,progress);
            }
        }
        return ok;
    }

    private async Task HandleJourneyAsync(Stream stream,GameSession s,ushort op,byte[] body)
    {
        uint id=BitConverter.ToUInt32(body,0);
        bool open=CurrentPlayer(s) && s.Phase=="Town" && !_store.PostgresUp &&
            VisibleTogether(312,389);
        bool ok=false;
        if (open && (op==681 && body.Length==4 || op==680 && body.Length==8))
        {
            await RecordFestivalTimeAsync(s,flush:true);
            await UpdateJourneyAsync(s,JourneyFact.Login);
            if (op==681) ok=true;
            else if (s.JourneyShown is {} shown)
                ok=await ClaimJourneyAsync(stream,s,id,BitConverter.ToInt32(body,4),shown);
            else await ActivityFeedbackAsync(stream,s,"阿拉德流浪之旅 · 请按刷新后的任务列表领取。");
        }
        else if (op==680 && CurrentPlayer(s))
            await ActivityFeedbackAsync(stream,s,!VisibleTogether(312,389) ?
                "阿拉德流浪之旅当前未开启。" : "请在城镇重新打开流浪之旅，选择已完成的任务。");
        await SendBladeSongReplyAsync(stream,s,op,ok,eventId:id);
        if (open) await PublishJourneyAsync(stream,s);
    }
}
