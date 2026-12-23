#nullable enable
using System;
using System.Linq;
using System.Threading.Tasks;

namespace FreshRoot;

public sealed partial class GameServer
{
    // A short-lived comparison for the original windows. The stored Festival
    // is authoritative. This is never a request to replay a clear or a reward.
    private sealed record RecommendedClear03(int Day, Festival? Previous);

    private sealed partial record Festival
    {
        public long RecommendedThrough03 { get; init; }
    }

    // withClear is used only by the two local commits which accept the win.
    // Dedicated instances with another final check keep their own later edge.
    private CharStore.RecommendedWin03? CaptureRecommendedWin03(GameSession s,bool withClear,byte rankPoint=0)
    {
        if (_store.PostgresUp || !s.SettlementStarted || s.DungeonEnteredAt==default ||
            s.ForestRun!=null || !CurrentPlayer(s) || s.Selected is not {} row || s.Account!=row.AccountId)
            return null;
        if (withClear)
        {
            if (s.SpecialRunKind!=0 || s.SiroccoChallenge!=null || s.SanctuaryRun!=null ||
                s.GrowthRun!=null || s.MiangRun!=null || s.DarkRun!=null || s.Neo!=null ||
                CosmoFiendWarRun.IsNormalSpaceMap(s.DungeonId) || CharStore.SeparateClearCounter03(s.DungeonId))
                return null;
            var run=EventCampaign(s);
            if (!AdventureRules.RecommendedDungeon(s.DungeonId,run?.Level??row.Level) &&
                (run is not {Fought:true} || run.Quest!=0 && !IsOrdinaryStory(s)))return null;
        }
        else if(!s.SettlementPublished || !ActivityRecommended(s,row,clear:true))return null;

        var now=DateTimeOffset.UtcNow;
        var snapshot=Activities.Read();
        var enabled=ActivityControl.VisibleEventIds(snapshot);
        bool May(ushort id) => row.Level>=1 && snapshot.MasterEnabled &&
            snapshot.Events.FirstOrDefault(x=>x.Id==id) is {} config &&
            ActivityControl.MayPeriod(config,now,out _);
        bool jar=May(JarEvent03), panda=May(PandaEvent03);
        bool flower=row.Level>=17 && enabled.Contains((ushort)2370);
        bool stamp=row.Level>=17 && enabled.Contains((ushort)2208);
        bool sky=enabled.Contains((ushort)2557);
        bool tree=withClear && enabled.Contains((ushort)4182);
        bool journey=withClear && row.Level>=1 && enabled.Contains((ushort)389);
        bool weekly=withClear && enabled.Contains((ushort)2615);
        bool pass=withClear && snapshot.MasterEnabled && snapshot.Events.Any(e=>e.Id==2520 && e.Enabled);
        if(!jar && !panda && !flower && !stamp && !sky && !tree && !journey && !weekly && !pass)return null;
        return new(row.Id,s.DungeonEnteredAt.UtcTicks,s.DungeonId,FestivalDay(now),jar,panda,flower,stamp,sky,
            stamp ? snapshot.Events.FirstOrDefault(x=>x.Id==2208)?.StartUtc : null,
            Tree:tree,Journey:journey,Weekly:weekly){PassRank=pass ? rankPoint : null};
    }

    private static Festival ApplyRecommendedWin03(Festival old,CharStore.RecommendedWin03 win,int day)
    {
        int id=win.Character;
        long entry=win.Entry;
        bool today=day==win.Day;
        var next=old;
        if(win.Panda && today && day>=old.Panda03.Day)
            next=next with {Panda03=old.Panda03.At(day).Clear(id,entry)};
        if(win.Jar && day>=old.Jar03.Day)
            next=next with {Jar03=old.Jar03.At(day).Clear(id,entry,win.Day)};
        if(win.Flower && today && day>=old.Flower03.Day && day>=old.FlowerDay)
        {
            var p=old.Flower03.At(day,old.FlowerCount);
            if(p.Proper<2 && (p.Character!=id || p.Entry<entry))
                next=next with {Flower03=p with {Proper=p.Proper+1,Character=id,Entry=entry}};
        }
        if(win.Stamp && (day-3)/7==(win.Day-3)/7 && CardForWeek03(old,day,win.StampStart) is { Live:true } card)
        {
            if(card.Proper<card.ClearLimit && (card.Character!=id || card.Entry<entry))
                card=card with {Proper=card.Proper+1,Character=id,Entry=entry};
            next=next with {Weekly03=card};
        }
        if(win.Sky && today && day>=old.Air2557.Day && day>=old.Ship.Day)
        {
            var log=old.Ship.Add(2557,day,"login",0,1);
            if(entry>log.LastClearAt)
                log=log.Add(2557,day,"clear proper dungeon",0,1) with {LastClearAt=entry};
            var fleet=old.Air2557.At(day);
            if(fleet!=old.Air2557)fleet=fleet with {Version=checked(old.Air2557.Version+1)};
            next=next with {Air2557=fleet,Ship=log};
        }
        return ApplyRecommendedTasks03(next,win,day);
    }

    private async Task<RecommendedClear03?> SaveRecommendedClear03Async(GameSession s,bool booked,bool entering=false)
    {
        if(_store.PostgresUp || !CurrentPlayer(s) || s.Selected is not {} row || row.AccountId!=s.Account ||
            !entering && (!s.SettlementPublished || s.ForestRun!=null || s.DungeonEnteredAt==default))return null;
        var direct=booked || entering ? null : CaptureRecommendedWin03(s,withClear:false);
        var pending=_store.RecommendedReceipts03(row.AccountId);
        if(pending.Length==0 && direct==null)return null;
        var entered=s.DungeonEnteredAt;
        var state=await EnsureAuctionStateAsync();
        await _auctionLock.WaitAsync();
        try
        {
            if(!CurrentPlayer(s) || s.Selected?.Id!=row.Id || s.Account!=row.AccountId ||
                !entering && (entered!=s.DungeonEnteredAt || !s.SettlementPublished))return null;
            int day=FestivalDay(DateTimeOffset.UtcNow);
            var old=ReadFestival(state,row.AccountId);
            var next=old;
            bool show=direct!=null;
            foreach(var win in pending)
            {
                if(win.Sequence<=next.RecommendedThrough03)continue;
                if(win.Day>day || win.Day<=0 || win.Character<=0 || win.Entry<=0)break;
                next=ApplyRecommendedWin03(next,win,day) with {RecommendedThrough03=win.Sequence};
                if(!entering && win.Character==row.Id && win.Entry==entered.UtcTicks &&
                    (win.Jar || win.Panda || win.Flower || win.Stamp || win.Sky))show=true;
            }
            if(direct!=null)next=ApplyRecommendedWin03(next,direct,day);
            if(next!=old)
            {
                var change=BeginAuctionChange(state);
                change.Added.Festivals[row.AccountId]=next;
                if(!CommitAuctionChange(state,change))
                {
                    _log.Write($"recommended-clear-save-deferred char={row.Id} dungeon={s.DungeonId} day={day}");
                    return show ? new(day,null) : null;
                }
                if(next.Journey.Version!=old.Journey.Version)MarkJourneyChange(s,row.Id);
            }
            if(pending.Length>0)_store.AcknowledgeRecommended03(row.AccountId,next.RecommendedThrough03);
            return show ? new(day,old) : null;
        }
        finally { _auctionLock.Release(); }
    }
}
