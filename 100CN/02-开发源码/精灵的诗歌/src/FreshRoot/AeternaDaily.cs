#nullable enable
using System;

namespace FreshRoot;

// CN100 ilrustrea_mission.etc; chn_Ilrustrea_mission_1 resets at 06:00 CN.
internal sealed record AeternaDaily(int Day,int OnlineMs=0,int Crafted=0,int Field=0,int Boss=0,int Claims=0)
{
    internal const int Unlock=50;
    internal const int DurationMs=900_000;
    private static readonly int[] Limits=[1,900,5,10,1,1];
    private bool Valid => Day>0 && OnlineMs is >=0 and <=DurationMs && Crafted is >=0 and <=5 &&
        Field is >=0 and <=10 && Boss is >=0 and <=1 && Claims is >=0 and <64;
    internal static AeternaDaily? For(AeternaProgress profile,int day)
    {
        if(!profile.Valid || profile.Level<Unlock) return null;
        if(profile.Daily is not {} previous) return new(day);
        if(!previous.Valid || previous.Day>day) return null;
        return previous.Day==day ? previous : new(day);
    }

    internal AeternaDaily Clear(bool boss) => boss ? this with {Boss=1} :
        this with {Field=Math.Min(10,Field+1)};
    internal AeternaDaily Manufacture() => this with {Crafted=Math.Min(5,Crafted+1)};

    private int Count(int slot) => slot switch
    {
        0 => 1, // Created by an eligible character actually connected to this channel.
        1 => OnlineMs/1000,
        2 => Crafted,
        3 => Field,
        4 => Boss,
        5 => Crafted>=5 && OnlineMs>=DurationMs && Field>=10 && Boss>=1 ? 1 : 0,
        _ => 0
    };

    internal bool Done(int slot) => slot is >=0 and <6 && Count(slot)>=Limits[slot];
    internal bool Claimed(int slot) => (Claims & (1<<slot))!=0;
    internal static (int Item,int Count)[] Reward(int slot) => slot switch
    {
        0 or 1 => [(490019636,1),(490019299,3)],
        2 => [(490019636,1),(490019641,1)],
        3 or 4 => [(490019636,1),(490019298,2500)],
        5 => [(490019637,1),(490019298,5000)],
        _ => []
    };

    internal byte[] Packet()
    {
        var data=new byte[1+6*6];
        data[0]=6;
        for(int i=0;i<6;i++)
        {
            int p=1+6*i;
            data[p]=(byte)i;
            BitConverter.GetBytes(Count(i)).CopyTo(data,p+1);
            data[p+5]=Claimed(i)?(byte)1:(byte)0;
        }
        return data;
    }
}

public sealed partial class CharStore
{
    internal AeternaDaily? SampleExpeditionDaily(CharRow row,AeternaCN.View view,long tick,
        DateTimeOffset now)
    {
        lock(_gate)
        {
            if(view.Character!=row.Id || !ExpeditionCurrent(row)) return null;
            var team=AdventureData(row.AccountId);
            if(team.Expedition is not {} progress) return null;
            var local=now.ToOffset(TimeSpan.FromHours(8));
            var start=local.AddHours(-6).Date.AddHours(6);
            int day=DateOnly.FromDateTime(start).DayNumber;
            if(AeternaDaily.For(progress,day) is not {} daily) return null;
            // The start of a session never pays for time spent offline. Across the
            // reset only the portion of this live interval after 06:00 is eligible.
            long elapsed=view.OnlineFrom<0 ? 0 : Math.Max(0,tick-view.OnlineFrom);
            long sinceBoundary=Math.Max(0,(long)(local.DateTime-start).TotalMilliseconds);
            int credit=(int)Math.Min(AeternaDaily.DurationMs-daily.OnlineMs,Math.Min(elapsed,sinceBoundary));
            if(credit!=0) daily=daily with {OnlineMs=daily.OnlineMs+credit};
            if(progress.Daily!=daily)
            {
                try { SaveAdventureData(row.AccountId,team with {Expedition=progress with {Daily=daily}}); }
                catch(Exception ex)
                {
                    _log.Write("ilrustrea-online-save "+ex.GetType().Name);
                    return null;
                }
            }
            view.OnlineFrom=tick;
            view.DailyAnchor=day;
            long untilReset=Math.Max(1,(long)(start.AddDays(1)-local.DateTime).TotalMilliseconds);
            long delay=daily.OnlineMs>=AeternaDaily.DurationMs ? 60000 :
                Math.Min(30000,AeternaDaily.DurationMs-daily.OnlineMs);
            view.SampleAt=tick+Math.Min(untilReset,delay);
            return daily;
        }
    }

    internal CharRow? ClaimExpeditionDaily(CharRow row,int slot,out AeternaDaily? result,out string reason)
    {
        lock(_gate)
        {
            result=null;
            reason="委托状态已变化，请重新打开";
            if(!ExpeditionCurrent(row) || slot is <0 or >5) return null;
            var team=AdventureData(row.AccountId);
            if(team.Expedition is not {} progress ||
                AeternaDaily.For(progress,AdventureServiceDay()) is not {} daily || daily!=progress.Daily)
                return null;
            result=daily;
            if(daily.Claimed(slot)) { reason="今天已领取此委托奖励"; return null; }
            if(!daily.Done(slot)) { reason="委托还未完成"; return null; }
            var bag=GetInventory(row);
            foreach(var (item,count) in AeternaDaily.Reward(slot))
                if(!PlaceInBag(row,bag,item,count,out _))
                {
                    reason=$"无法放入{AeternaCN.ItemName(item)}，请检查消耗品和副职业栏空间";
                    return null;
                }
            reason="保存失败，请重新领取";
            var json=WriteReceivedItems(row,row.StateJson,bag);
            if(json==null) return null;
            var taken=daily with {Claims=daily.Claims|(1<<slot)};
            var saved=CommitTeamAndCharacter(row,team with {Expedition=progress with {Daily=taken}},json,row.Level);
            if(saved!=null) result=taken;
            return saved;
        }
    }
}
