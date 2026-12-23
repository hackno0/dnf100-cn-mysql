#nullable enable
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json.Nodes;

namespace FreshRoot;

// Original 62/0 Stadium.map and Void_Ron_TheEvildomgathering.shp.
// Narrow support for the evidenced box/return pair; all other goods stay unchanged.
internal static class GatheringRonShop
{
    internal const uint Npc=100000077, Id=100000032, Box=490012794, Return=490012797;
    internal const int Currency=10309367, Price=24, Limit=40, TownLevel=94;
}

public sealed partial class CharStore
{
    private const string GatheringRonPurchases="gathering_ron_490012794";

    internal NpcBuyResult? BuyGatheringRonItem(CharRow row,uint item,uint quantity)
    {
        if(PostgresUp || row.Level<GatheringRonShop.TownLevel ||
           item is not (GatheringRonShop.Box or GatheringRonShop.Return) ||
           quantity is 0 or >ushort.MaxValue || quantity>StackCapacity(item) ||
           !GiftCatalog.Contains(item)) return null;

        bool refund=item==GatheringRonShop.Return;
        int count=(int)quantity;
        long material=refund ? GatheringRonShop.Box : GatheringRonShop.Currency;
        long remain=refund ? count : (long)count*GatheringRonShop.Price;
        var costs=new List<(uint Reason,int Slot,long TemplateId,long Count)>();
        foreach(var entry in GetInventory(row).OrderBy(x=>x.Slot))
        {
            if(entry.ItemId!=material || entry.Count<1 ||
               !AllowedBagPosition(row,material,entry.Slot) || LockedInBag(row,entry.Slot)) continue;
            long take=Math.Min(remain,entry.Count);
            costs.Add((0,entry.Slot,material,take));
            remain-=take;
            if(remain==0) break;
        }

        if(remain!=0 || PrepareBagRemoval(row,costs,out var after) is not {} root) return null;
        int used=0;
        if(root[GatheringRonPurchases] is {} value &&
           (value is not JsonValue number || !number.TryGetValue<int>(out used) ||
            used<0 || used>GatheringRonShop.Limit)) return null;
        if(!refund && count>GatheringRonShop.Limit-used) return null;
        // As with other original [refund purchase item] shelves, a real traded
        // box may be returned, but the recorded use never goes below zero.
        root[GatheringRonPurchases]=refund ? Math.Max(0,used-count) : used+count;
        if(!PlaceInBag(row,after,item,count,out var destination) || LockedInBag(row,destination.Slot))
            return null;
        string? state=WriteReceivedItems(row,root.ToJsonString(),after);
        if(state==null || !GetInventory(row with {StateJson=state}).OrderBy(e=>e.Slot)
            .SequenceEqual(after.OrderBy(e=>e.Slot))) return null;
        return CommitCharacterState(row,state) is {} saved
            ? new NpcBuyResult(saved,destination.Slot,item,destination.Count) : null;
    }
}
