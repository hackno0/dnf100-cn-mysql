#nullable enable
using System;
using System.Collections.Generic;
using System.Linq;
using static FreshRoot.AradCampaignData;

namespace FreshRoot;

internal static partial class AradCampaign
{
    // Day 0 started at UTC+8 06:00 on Thursday, 1970-01-01.
    private static int ServiceDay(long seconds) => (int)((seconds+2*3600)/86400);

    // Apply elapsed time once, including offline time on the first account
    // read after login. Do not award or claim a finished campaign here.
    internal static void Advance(AradCampaignState state, DateTimeOffset now, bool wasOnline)
    {
        long at=now.ToUnixTimeSeconds();
        int day=ServiceDay(at);
        int week=day/7;
        // Carry genuine settlements from earlier saves before Thursday
        // clears the weekly set. A running or unclaimed party is not one.
        foreach (int id in state.Cleared)
            if (Resolve(id)?.Raid != null) state.SettledConquests.Add(id);
        if (day>state.Day)
        {
            state.Day=day;
            state.LimitClears=0;
            state.LimitDungeon=0;
            state.LimitRegion=0;
            LimitedRegion(state);
            state.DailyAttributes.Clear();
            foreach (var area in Areas.Where(a=>a.Mode==0)) Attributes(state,area.Start);
            foreach (var raid in Raids) Attributes(state,raid.Id);
        }
        // Thursday 06:00 clears the lock, rewards already consumed and
        // prerequisites. Pending results remain bound to their original run.
        if (week>state.Week)
        {
            state.Week=week;
            state.Cleared.Clear();
            state.Claims.Clear();
            state.RestCount.Clear();
            state.Formation.Clear();
            state.ConquerArea=0;
            foreach (var raid in Raids) Monster(state,raid.Id);
        }

        foreach(var run in state.Runs)
        {
            if (run.Ready || Resolve(run.Dungeon)?.Raid is not { } raid || at<=run.LastAt) continue;
            if (wasOnline)
            {
                // Two seconds of progress per second online. Stop counting
                // exactly at completion even if the next packet arrives late.
                long remaining=Math.Max(0,run.EndsAt-run.LastAt);
                long online=Math.Min(at-run.LastAt,(remaining+1)/2);
                run.OnlineSeconds+=online;
                run.EndsAt-=Math.Min(online,remaining/2);
            }
            run.LastAt=at;
            Grade(run,raid);
            if (at>=run.EndsAt)
            {
                run.Ready=true;
                Rest(state,run,run.EndsAt);
            }
        }
        foreach (int key in state.RestUntil.Where(p=>p.Value<=at).Select(p=>p.Key).ToArray())
            state.RestUntil.Remove(key);
    }

    private static void Grade(AradRun run, AradRaid raid)
    {
        int minutes=(int)Math.Min(OnlineLimit,run.OnlineSeconds/60);
        int span=raid.ExcessPower-raid.Power;
        int surplus=span<=0 ? 0 : Math.Clamp(run.Power-raid.Power,0,span);
        run.Score=minutes*PerMinute+run.Matches*MatchScore+(span<=0 ? 0 : PowerScore*surplus/span);
        run.Rank=Array.FindLastIndex(raid.Thresholds,threshold=>run.Score>=threshold);
    }

    private static void Rest(AradCampaignState state, AradRun run, long at)
    {
        foreach (var seat in run.Seats)
        {
            int id=MemberKey(seat);
            if (id==0) continue;
            int index=Math.Clamp(state.RestCount.GetValueOrDefault(id),0,Cooldown.Length-1);
            state.RestUntil[id]=Math.Max(state.RestUntil.GetValueOrDefault(id),at+Cooldown[index]);
            if (ServiceDay(at)/7==state.Week) state.RestCount[id]=Math.Min(index+1,Cooldown.Length-1);
        }
    }

    internal static bool Cancel(AradCampaignState state,int dungeon,DateTimeOffset now)
    {
        var run=state.Runs.FirstOrDefault(r=>r.Dungeon==dungeon);
        if (run==null || run.Ready || run.StartedAt>now.ToUnixTimeSeconds()) return false;
        if (Resolve(dungeon)?.Raid!=null)
        {
            if (now.ToUnixTimeSeconds()>=run.EndsAt) return false;
            Rest(state,run,now.ToUnixTimeSeconds());
        }
        return state.Runs.Remove(run);
    }

    private static int AdventureCoins(AradStage d,AradRun run,bool pcRoom,out int attributeCoins)
    {
        attributeCoins=0;
        if (d.Mode==2) return LimitedCoins[d.Floor-1];
        int[] awards=pcRoom ? PcBonus : StageBonus;
        int bonus=0;
        for (int i=0;i+1<awards.Length;i+=2)
            if (awards[i]==d.Floor) { bonus=awards[i+1]; break; }
        decimal traits=run.MatchedMembers==0 ? 1m : TokenWeight[Math.Min(run.MatchedMembers,TokenWeight.Length)-1];
        decimal basic=d.Area!.Weight+d.Floor*StageWeight;
        int weighted=(int)(basic*traits);
        attributeCoins=weighted-(int)basic;
        return weighted+bonus;
    }

    // The caller must already have the matching, live server-owned run and
    // an actual clear report for adventure. Power alone never causes a win.
    // Apply the returned items, XP and wallets to the SAME account copy.
    internal static AradSettlement? Finish(AradCampaignState state,int dungeon,bool won,
        DateTimeOffset now,bool pcRoom=false)
    {
        var d=Resolve(dungeon);
        var run=state.Runs.FirstOrDefault(r=>r.Dungeon==dungeon);
        if (d==null || run==null || now.ToUnixTimeSeconds()<run.StartedAt) return null;
        int coins=0,attributeCoins=0;
        bool newRecord=false;
        var items=new Dictionary<int,int>();
        if (d.Raid is { } raid)
        {
            if (!won || !run.Ready || now.ToUnixTimeSeconds()<run.EndsAt) return null;
            if (run.Week==state.Week)
            {
                int claimed=state.Claims.GetValueOrDefault(d.RewardGroup);
                if (claimed>=d.WeeklyLimit) return null;
                state.Claims[d.RewardGroup]=claimed+1;
                state.Cleared.Add(dungeon);
            }
            state.SettledConquests.Add(dungeon);
            items[raid.Reward]=raid.Quantity;
            items[raid.Ruby]=raid.Rubies;
            // The .con file provides one grade-dependent box id but no
            // grade-to-quantity table. Do not invent extra copies.
            items[raid.Box]=1;
            if (HasSoryun(raid,run)) items[SoryunReward]=1;
        }
        else if (won)
        {
            if (d.Mode==2)
            {
                if (state.LimitClears>=DailyLimit) return null;
                state.LimitClears++;
                state.LimitDungeon=d.Id;
                items[Ticket]=LimitedItems[d.Floor-1];
            }
            else
            {
                int key=d.Region+(d.Mode==1?10000:0);
                newRecord=d.Floor>state.Best.GetValueOrDefault(key);
                state.Best[key]=Math.Max(state.Best.GetValueOrDefault(key),d.Floor);
                state.LastCleared=dungeon;
            }
            coins=AdventureCoins(d,run,pcRoom,out attributeCoins);
            state.SessionCoins=(int)Math.Min(int.MaxValue,(long)state.SessionCoins+coins);
        }
        state.Runs.Remove(run);
        return new(dungeon,won,run.Seats,coins,run.Rank,run.Score,items)
        {
            Hidden=d.Raid!=null && items.ContainsKey(SoryunReward),
            NewRecord=newRecord,
            Seconds=(int)Math.Min(int.MaxValue,now.ToUnixTimeSeconds()-run.StartedAt),
            AttributeCoins=attributeCoins,
            SessionCoins=d.Raid==null ? state.SessionCoins : 0
        };
    }
}
