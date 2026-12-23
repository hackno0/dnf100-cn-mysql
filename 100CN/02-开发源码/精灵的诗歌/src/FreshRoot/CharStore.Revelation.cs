#nullable enable
using System;
using System.Linq;
using System.Collections.Generic;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace FreshRoot;

public sealed partial class CharStore
{
    internal const uint RevelationDungeon=100000548;
    private const string RevelationRunKey="revelation_run";
    private const string RevelationWonKey="revelation_reward_receipt";
    private const int RevelationColumn=21;

    // dungeonincountinfo.etc limits admission to 2 per character/day and
    // 6 per account/week. dungeonspecialreward.etc separately limits
    // rewards to 6 per account/week. Older saves only recorded rewards.
    private static AdventureAccount RevelationLedger(AdventureAccount account,int day)
    {
        int week=(day+4)/7;
        if(account.RevelationWeek!=week)
            return account with {RevelationWeek=week, RevelationEntries=0, RevelationRewards=0};
        return account.RevelationEntries<0
            ? account with {RevelationEntries=account.RevelationRewards} : account;
    }

    private static int RevelationDay(DateTimeOffset time) =>
        DateOnly.FromDateTime(time.ToOffset(TimeSpan.FromHours(8)).AddHours(-6).Date).DayNumber;

    private static void SetRevelationDaily(JsonObject root,int day,int[] daily) =>
        root[WeeklySpecialKey]=new JsonObject { ["day"]=day, ["counts"]=JsonSerializer.SerializeToNode(daily) };

    internal Dictionary<uint,byte> SpecialRewardRemaining(CharRow row)
    {
        lock(_gate)
        {
            int day=AdventureServiceDay();
            var spent=WeeklyDailyCounts(row,day);
            byte Left(int column,int limit)=>(byte)(limit-Math.Clamp(spent[column],0,limit));
            var counts=new Dictionary<uint,byte>
            {
                [100000002]=Left(AdventureWeeklyRewards.Gent,6),
                [100000176]=Left(10,3), [100000177]=Left(11,3),
                [100000178]=Left(12,2), [100000179]=Left(13,2)
            };
            if (row.Level>=100 && QuestCatalog.EffectiveCompleted(row).Contains(12217u))
                counts[DarkDimensionCN.Trace]=TraceRemaining(row,DateTimeOffset.UtcNow);
            if(!PostgresUp && RevelationUnlocked(row))
            {
                var account=RevelationLedger(AdventureData(row.AccountId),day);
                counts[RevelationDungeon]=(byte)(6-Math.Clamp(account.RevelationRewards,0,6));
            }
            return counts;
        }
    }

    internal byte[] RevelationCounts(CharRow row)
    {
        var used=WeeklySpecialCounts(row);
        var body=new byte[6];
        BitConverter.GetBytes(RevelationDungeon).CopyTo(body,0);
        body[4]=(byte)(GmPanelRates.UnlimitedEntries?2:2-Math.Clamp(used.Daily[RevelationColumn],0,2));
        body[5]=(byte)(GmPanelRates.UnlimitedEntries?6:6-Math.Clamp(used.Weekly,0,6));
        return body;
    }

    internal static bool RevelationUnlocked(CharRow? row) =>
        row is {Level:>=100} && GetCompletedQuests(row).Contains(12380u);

    internal CharRow? EnterRevelation(CharRow row,Guid token,DateTimeOffset time)
    {
        if(PostgresUp || !RevelationUnlocked(row) || token==Guid.Empty) return null;
        lock(_gate)
        {
            int day=RevelationDay(time);
            var data=RevelationLedger(AdventureData(row.AccountId),day);
            var daily=WeeklyDailyCounts(row,day);
            bool unlimited=GmPanelRates.UnlimitedEntries;
            if(daily[RevelationColumn]<0 || data.RevelationEntries<0 ||
                !unlimited && (daily[RevelationColumn]>=2 || data.RevelationEntries>=6)) return null;
            var root=JsonNode.Parse(row.StateJson)!.AsObject();
            if(root[RevelationRunKey]?.GetValue<string>()==token.ToString("N")) return null;
            root[RevelationRunKey]=token.ToString("N");
            root.Remove(RevelationWonKey);
            if(unlimited) return CommitTeamAndCharacter(row,data,root.ToJsonString(),row.Level);
            daily[RevelationColumn]++;
            SetRevelationDaily(root,day,daily);
            return CommitTeamAndCharacter(row,data with {RevelationEntries=data.RevelationEntries+1},root.ToJsonString(),row.Level);
        }
    }

    internal static bool RevelationMatches(CharRow? row,Guid token) =>
        row!=null && token!=Guid.Empty && JsonNode.Parse(row.StateJson)?[RevelationRunKey]?.GetValue<string>()==token.ToString("N");

    // Caller verifies the room and the actual boss. The receipt, account
    // counter and the whole inventory or pending-mail grant commit together.
    internal CharRow? FinishRevelation(CharRow row,Guid token,DateTimeOffset time)
    {
        if(PostgresUp || !RevelationMatches(row,token)) return null;
        lock(_gate)
        {
            if(!_file.Characters.Any(c=>c.Id==row.Id && c.AccountId==row.AccountId &&
                c.StateJson==row.StateJson && c.Level==row.Level)) return null;
            var root=JsonNode.Parse(row.StateJson)!.AsObject();
            if(root[RevelationWonKey]?.GetValue<string>()==token.ToString("N")) return row;
            var data=RevelationLedger(AdventureData(row.AccountId),RevelationDay(time));
            if(data.RevelationRewards is <0 or >6) return null;
            if(data.RevelationRewards<6)
            {
                var offer=AdventureWeeklyRewards.Resolve(RevelationDungeon,1,0);
                if(offer.Column!=RevelationColumn || offer.Count!=1 || offer.Limit!=6) return null;
                root=PrepareWeeklyReward(row,offer.Item);
                if(root==null) return null;
                data=data with {RevelationRewards=data.RevelationRewards+1};
            }
            root[RevelationWonKey]=token.ToString("N");
            return CommitTeamAndCharacter(row,data,root.ToJsonString(),row.Level);
        }
    }

    internal static bool RevelationVoucher(long item)=>item is 10319264 or 10319319;
    internal CharRow? RedeemRevelation(CharRow row,ushort slot,long item,DateTimeOffset time)
    {
        if(PostgresUp || !RevelationVoucher(item) || !AllowedBagPosition(row,item,slot)) return null;
        lock(_gate)
        {
            var root=PrepareBagRemoval(row,[(0u,slot,item,1L)],out var remaining);
            if(root==null) return null;
            int day=RevelationDay(time);
            var daily=WeeklyDailyCounts(row,day);
            var data=RevelationLedger(AdventureData(row.AccountId),day);
            int reward=item==10319319?1:0;
            if(daily[RevelationColumn] is <=0 or >2 || data.RevelationEntries is <=0 or >6 ||
                data.RevelationRewards<reward || data.RevelationRewards>6) return null;
            daily[RevelationColumn]--;
            SetRevelationDaily(root,day,daily);
            var state=WithInventory(root.ToJsonString(),remaining);
            if(GetInventory(row with {StateJson=state}).Any(i=>i.Slot==slot)) return null;
            return CommitTeamAndCharacter(row,data with {RevelationEntries=data.RevelationEntries-1,
                RevelationRewards=data.RevelationRewards-reward},state,row.Level);
        }
    }
}
