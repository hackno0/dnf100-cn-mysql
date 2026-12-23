#nullable enable
using System;
using System.Collections.Generic;
using System.Text.Json.Nodes;

namespace FreshRoot;

public sealed partial class CharStore
{
    private const string LandKey="lost_land_day";

    // Daily entry belongs to the selected character. All updates use the
    // same character snapshot as the ticket's slot, lock and stack count.
    private static (int Free,int Extra) LandLeft(JsonObject root,int day)
    {
        if(root[LandKey] is not JsonObject data) return (1,0);
        int date=data["day"]?.GetValue<int>() ?? -1;
        if(date>day) return (-1,0);
        if(date<day) return (1,0);
        return (data["used"]?.GetValue<bool>()==true?0:1,data["ticket"]?.GetValue<bool>()==true?1:0);
    }

    internal static int LandLeft(CharRow row,int day)
    {
        var (free,extra)=LandLeft(JsonNode.Parse(row.StateJson)!.AsObject(),day);
        return Math.Max(0,free+extra);
    }

    internal CharRow? EnterLand(CharRow row,LostLandCN.Run run,int day)
    {
        if(PostgresUp || row.Level<25 || run.Character!=row.Id || run.Account!=row.AccountId) return null;
        var root=JsonNode.Parse(row.StateJson)!.AsObject();
        var (free,extra)=LandLeft(root,day);
        if(free+extra<=0 || root[LandKey]?["visit"]?.GetValue<string>()==run.Entry.ToString("N")) return null;
        root[LandKey]=new JsonObject {["day"]=day,["used"]=true,["ticket"]=free>0 && extra>0,
            ["visit"]=run.Entry.ToString("N")};
        return CommitCharacterState(row,root.ToJsonString());
    }

    internal CharRow? AddLandTicket(CharRow row,int day,ushort slot,long item)
    {
        if(PostgresUp || row.Level<25 || !LostLandCN.Ticket(item) || !AllowedBagPosition(row,item,slot)) return null;
        var root=PrepareBagRemoval(row,[(0u,slot,item,1L)],out var bag);
        if(root==null) return null;
        var (free,extra)=LandLeft(root,day);
        if(free<0 || extra!=0) return null;
        root[LandKey]=new JsonObject {["day"]=day,["used"]=free==0,["ticket"]=true};
        var state=WriteReceivedItems(row,root.ToJsonString(),bag);
        return state==null ? null : CommitCharacterState(row,state);
    }

    // A C44 for a capsule only authorizes the original client to move. Rebuild
    // the cost against the current inventory when its C45 actually arrives.
    internal static string? PrepareLandSupply(CharRow row,LostLandCN.Run run,ushort slot,long item)
    {
        if(!LostLandCN.Supply(item) || !LostLandCN.WithinLevel(item,row.Level) ||
            !HasLandEntry(row,run) || !AllowedBagPosition(row,item,slot) ||
            (LostLandCN.ForestElixir(item) && !LostLandCN.ForestRoom(run.Here.Id))) return null;
        // [need material] is the NPC shop price. Opening a chest or earning
        // a consumable directly must not impose that price on its later use.
        var root=PrepareBagRemoval(row,[(0u,slot,item,1L)],out var bag);
        return root==null ? null : WriteReceivedItems(row,root.ToJsonString(),bag);
    }

    internal CharRow? UseLandSupply(CharRow row,LostLandCN.Run run,ushort slot,long item,Dictionary<int,long> timers)
    {
        if(PostgresUp || !LostLandCN.Supply(item) || run.Expired) return null;
        int key=LostLandCN.Timer(item);
        long now=Environment.TickCount64;
        if(timers.GetValueOrDefault(key)>now || PrepareLandSupply(row,run,slot,item) is not {} state) return null;
        var saved=CommitCharacterState(row,state);
        if(saved!=null) timers[key]=now+LostLandCN.Delay(item);
        return saved;
    }

    internal static bool HasLandEntry(CharRow row,LostLandCN.Run run) =>
        row.Id==run.Character && row.AccountId==run.Account &&
        JsonNode.Parse(row.StateJson)?[LandKey]?["visit"]?.GetValue<string>()==run.Entry.ToString("N");
}
