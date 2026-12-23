#nullable enable annotations
using System;
using System.IO;
using System.Linq;
using System.Text.Json.Nodes;

namespace FreshRoot;

public sealed partial class CharStore
{
    // 490025403/423/431/440 also use this material. Do not re-date their
    // contents or try to guess the source of any pre-existing stack.
    internal const long SharedGuidanceStone=490024545;
    internal const long DestinyStone=490022159;
    private static bool SharedStone(long id) => id is SharedGuidanceStone or DestinyStone;
    internal static long StoneProduct(long source) => source switch
    {
        >=490026074 and <=490026083 => SharedGuidanceStone,
        490023516 => DestinyStone,
        _ => 0
    };

    private static long StoneEnd(JsonObject root,int key) =>
        root[AdventureExpiry] is JsonObject map && map[key.ToString()] is JsonArray {Count:2} pair &&
        pair[0] is JsonValue id && id.TryGetValue<long>(out var item) && SharedStone(item) &&
        pair[1] is JsonValue end && end.TryGetValue<long>(out var value) &&
        value>0 && value<=DateTimeOffset.MaxValue.ToUnixTimeSeconds() ? value : 0;

    private static void SetStoneEnd(JsonObject root,int key,long item,long until)
    {
        if (until==0)
        {
            if (root[AdventureExpiry] is JsonObject map && StoneEnd(root,key)>0)
                map.Remove(key.ToString());
            return;
        }
        (root[AdventureExpiry]??=new JsonObject())[key.ToString()]=new JsonArray(item,until);
    }

    private static string? StampJarContents(CharRow row,GiftCatalog.Plan plan,string state)
    {
        long product=StoneProduct(plan.Source);
        if (product==0) return plan.StoneEnd==0 ? state : null;
        if ((plan.StoneEnd!=0 && plan.StoneEnd<=DateTimeOffset.UtcNow.ToUnixTimeSeconds()) ||
            plan.Rewards.Any(x=>x.Item!=product || x.Count<=0 || product==DestinyStone && x.Count!=50)) return null;
        var before=GetInventory(row);
        var root=JsonNode.Parse(state)!.AsObject();
        long left=plan.Rewards.Sum(x=>x.Count);
        if (left<=0) return null;
        foreach (var stack in plan.Inventory.Where(i=>i.ItemId==product))
        {
            var old=before.FirstOrDefault(i=>i.Slot==stack.Slot && i.ItemId==stack.ItemId);
            if (old.Count==stack.Count) continue;
            if (old.Count>stack.Count || old.Count>0 && StoneEnd(root,stack.Slot)!=plan.StoneEnd)
                return null;
            left-=stack.Count-old.Count;
            SetStoneEnd(root,stack.Slot,product,plan.StoneEnd);
        }
        return left==0 ? root.ToJsonString() : null;
    }

    // C27 split/stack and personal storage use the same rule. Empty
    // destinations inherit the deadline and different deadlines never merge.
    private static string? MoveStoneCount(CharRow before,string state,int from,int to,
        bool sourceRemains,bool targetExisted,long item)
    {
        var original=JsonNode.Parse(before.StateJson)!.AsObject();
        long end=StoneEnd(original,from);
        if (targetExisted && StoneEnd(original,to)!=end ||
            end>0 && end<=DateTimeOffset.UtcNow.ToUnixTimeSeconds()) return null;
        var root=JsonNode.Parse(state)!.AsObject();
        SetStoneEnd(root,from,item,sourceRemains ? end : 0);
        SetStoneEnd(root,to,item,end);
        return root.ToJsonString();
    }

    private static bool DatedJarStone(CharRow row,int slot) =>
        row.StateJson.Contains(AdventureExpiry,StringComparison.Ordinal) &&
        StoneEnd(JsonNode.Parse(row.StateJson)!.AsObject(),slot)>0;
}

public sealed partial class GameServer
{
    private long JarGuidanceEnd(long source,DateTimeOffset now)
    {
        if (CharStore.StoneProduct(source)==0) return 0;
        if (!Activities.Enabled(source==490023516 ? DestinyCN.Event : (ushort)615))
            throw new InvalidDataException("对应活动尚未开启，已保留原礼盒。");
        // 新开出的引导石无档期。旧限时堆仍按原期限分开放置。
        return 0;
    }
}
