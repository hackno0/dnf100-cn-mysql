#nullable enable
using System;
using System.Linq;
using System.Text.Json.Nodes;

namespace FreshRoot;

public sealed partial class CharStore
{
    // CN100 operationhopedungeoninfo.etc and dungeonincountinfo.etc.
    internal const uint HopeDungeon=8523;
    internal const int HopeDailyLimit=6,HopeWeekLimit=30,HopeCost=4;
    private const string HopeStamp="hope_admission";
    internal static bool HopeUnlocked(CharRow? row)=>row is {Level:>=95} && GetCompletedQuests(row).Contains(6170u);

    private static (int Daily,int Weekly) HopeUsage(JsonObject root,DateTimeOffset now)
    {
        int daily=root["hope_day"]?.GetValue<string>()==DungeonCountsDay(now)?ReadCount(root,"hope_daily"):0;
        int week=root["hope_week"]?.GetValue<string>()==DungeonCountsWeek(now)?ReadCount(root,"hope_weekly"):0;
        return (daily,week);
    }

    internal static (int Daily,int Weekly) HopeSpent(CharRow row,DateTimeOffset now) =>
        HopeUsage(JsonNode.Parse(row.StateJson)!.AsObject(),now);

    private static void WriteHopeUsage(JsonObject root,int daily,int weekly,DateTimeOffset now)
    {
        root["hope_day"]=DungeonCountsDay(now);
        root["hope_week"]=DungeonCountsWeek(now);
        root["hope_daily"]=daily;
        root["hope_weekly"]=weekly;
    }

    internal static byte[] HopeEntryCounts(CharRow row,DateTimeOffset now)
    {
        var used=HopeSpent(row,now);
        var packet=new byte[6];
        BitConverter.GetBytes(HopeDungeon).CopyTo(packet,0);
        packet[4]=(byte)Math.Clamp(HopeDailyLimit-used.Daily,0,HopeDailyLimit);
        packet[5]=(byte)Math.Clamp(HopeWeekLimit-used.Weekly,0,HopeWeekLimit);
        return packet;
    }

    internal CharRow? EnterHope(CharRow row,Guid ticket,int maze,DateTimeOffset now)
    {
        if(!HopeUnlocked(row) || ticket==Guid.Empty || maze is <0 or >4) return null;
        var root=JsonNode.Parse(NormalizeFatigueState(row.StateJson,now))!.AsObject();
        var used=HopeUsage(root,now);
        if(root.ContainsKey(HopeQueue) || used.Daily>=HopeDailyLimit || used.Weekly>=HopeWeekLimit ||
            ReadCount(root,"fatigue")<GmPanelRates.Cost(HopeCost) || root[HopeStamp]?.GetValue<string>()==ticket.ToString("N"))return null;
        WriteHopeUsage(root,used.Daily+1,used.Weekly+1,now);
        root[HopeStamp]=ticket.ToString("N");
        root["hope_maze"]=maze;
        root["hope_area_paid"]=0;
        root.Remove("hope_settled");
        return CommitCharacterState(row,root.ToJsonString());
    }

    internal static bool HopePaid(CharRow? row,Guid ticket,int maze)
    {
        if(row==null || ticket==Guid.Empty || maze is <0 or >4)return false;
        var root=JsonNode.Parse(row.StateJson)!.AsObject();
        return root[HopeStamp]?.GetValue<string>()==ticket.ToString("N") && root["hope_maze"]?.GetValue<int>()==maze;
    }

    // Every path has four different areas, with one [Use Fatigue] map
    // each. Do not charge the area twice on a repeated room transition.
    internal CharRow? ChargeHopeArea(CharRow row,Guid ticket,int maze,int area,DateTimeOffset now)
    {
        if(!HopePaid(row,ticket,maze) || area is <0 or >8)return null;
        var root=JsonNode.Parse(row.StateJson)!.AsObject();
        if(root.ContainsKey("hope_settled"))return null;
        int mask=ReadCount(root,"hope_area_paid");
        if((mask & (1<<area))!=0)return row;
        int stage=area switch {0=>0,1 or 2=>1,3 or 4 or 5=>2,_=>3};
        if(System.Numerics.BitOperations.PopCount((uint)mask)!=stage)return null;
        root["hope_area_paid"]=mask | (1<<area);
        var charged=ChargeFatigueInState(root.ToJsonString(),HopeCost,now);
        return CommitCharacterState(row,charged.State);
    }

    internal static bool HopeAreasPaid(CharRow row,int mask) =>
        System.Numerics.BitOperations.PopCount((uint)mask)==4 &&
        ReadCount(JsonNode.Parse(row.StateJson)!.AsObject(),"hope_area_paid")==mask;

    internal static bool HopeUseTicket(long item) =>
        item is 10158125 or 10158126 or 10158692 or 10314141 or 10316422;

    internal CharRow? RestoreHope(CharRow row,ushort slot,long item,DateTimeOffset now)
    {
        if((item!=10307551 && !HopeUseTicket(item)) || !AllowedBagPosition(row,item,slot) ||
            row.Level<(item==10307551?1:95))return null;
        var root=PrepareBagRemoval(row,[(0u,slot,item,1L)],out var remaining);
        if(root==null)return null;
        var used=HopeUsage(root,now);
        if(used.Daily is <=0 or >HopeDailyLimit || used.Weekly is <=0 or >HopeWeekLimit)return null;
        if(HopeUseTicket(item))
        {
            // Only the five [total usable count] 2 scripts carry a
            // ten-second cooldown, each recorded on the receiving character.
            string key="hope_ticket_"+item;
            int count=ReadCount(root,key);
            if(count>=2 || (root[key+"_after"]?.GetValue<long>()??0)>now.ToUnixTimeMilliseconds())return null;
            root[key]=count+1;
            root[key+"_after"]=now.AddSeconds(10).ToUnixTimeMilliseconds();
        }
        WriteHopeUsage(root,used.Daily-1,used.Weekly-1,now);
        var state=WithInventory(root.ToJsonString(),remaining);
        return GetInventory(row with {StateJson=state}).OrderBy(v=>v.Slot).SequenceEqual(remaining.OrderBy(v=>v.Slot))
            ? CommitCharacterState(row,state) : null;
    }
}
