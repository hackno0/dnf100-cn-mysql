#nullable enable
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json.Nodes;

namespace FreshRoot;

// CN100 itemshop/100000606_mia_chantri.shp. This is a permanent town vendor,
// independent of a player's remaining weekly dungeon clears and GM events.
internal static class RevelationShop
{
    internal const uint Npc=100000606, Id=100000350, Jar=10318088;
    internal const long Shard=10318087, Aiolite=10312876;
    internal sealed record Price(long Currency,int Count,int Limit=0,int Stones=0,uint Restores=0);
    internal static readonly Dictionary<uint,Price> Offers=new()
    {
        [Jar]=new(Shard,615,1,100),
        [10318089]=new(Shard,19,30), [10318090]=new(Shard,10,60),
        [10318091]=new(Shard,20,40), [10318092]=new(Shard,14),
        [10318080]=new(Shard,482), [10318082]=new(Shard,482),
        [10318084]=new(Shard,482), [10318086]=new(Shard,482),
        // Return tab. Only the three limited boxes have [refund purchase item].
        [10318128]=new(10318089,1,Restores:10318089),
        [10318129]=new(10318090,1,Restores:10318090),
        [10318130]=new(10318091,1,Restores:10318091),
        [10318131]=new(10318092,1)
    };

    // 10318088 [int data], in script order. One draw, 198 items at 100 each.
    // The third field here is LegacyJars' equipment kind, not the STK quantity.
    internal static readonly int[] Equipment=
    [
        1,0,19800,
        100170667,100,0,100220667,100,0,100270668,100,0,100070704,100,0,100120696,100,0,100230678,100,0,
        100130711,100,0,100280674,100,0,100080730,100,0,100180675,100,0,100170666,100,0,100220666,100,0,
        100270667,100,0,100070703,100,0,100120695,100,0,100170665,100,0,100220665,100,0,100270666,100,0,
        100070702,100,0,100120694,100,0,100110745,100,0,100160681,100,0,100260725,100,0,100060758,100,0,
        100210705,100,0,100140528,100,0,100190495,100,0,100240502,100,0,100290519,100,0,100090533,100,0,
        100110746,100,0,100160682,100,0,100260726,100,0,100060759,100,0,100210706,100,0,100100783,100,0,
        100050882,100,0,100150753,100,0,100200727,100,0,100250745,100,0,100140529,100,0,100190496,100,0,
        100240503,100,0,100290520,100,0,100090534,100,0,100100792,100,0,100050891,100,0,100150762,100,0,
        100200736,100,0,100250754,100,0,100100793,100,0,100050892,100,0,100150763,100,0,100200737,100,0,
        100250755,100,0,100230676,100,0,100130709,100,0,100280672,100,0,100080728,100,0,100180673,100,0,
        100230677,100,0,100130710,100,0,100280673,100,0,100080729,100,0,100180674,100,0,100110747,100,0,
        100160683,100,0,100260727,100,0,100060760,100,0,100210707,100,0,100060755,100,0,100301129,100,0,
        100345245,100,0,100110742,100,0,100312839,100,0,100353406,100,0,100260722,100,0,100322718,100,0,
        100390333,100,0,100080721,100,0,100301131,100,0,100345247,100,0,100130702,100,0,100312841,100,0,
        100353408,100,0,100280665,100,0,100322720,100,0,100390335,100,0,100070697,100,0,100301130,100,0,
        100345246,100,0,100120689,100,0,100312840,100,0,100353407,100,0,100270661,100,0,100322719,100,0,
        100390334,100,0,100050893,100,0,100301128,100,0,100345244,100,0,100100794,100,0,100312838,100,0,
        100353405,100,0,100250756,100,0,100322717,100,0,100390332,100,0,100301124,100,0,100312834,100,0,
        100322713,100,0,100301125,100,0,100312835,100,0,100322714,100,0,100301126,100,0,100312836,100,0,
        100322715,100,0,100345240,100,0,100353401,100,0,100390328,100,0,100345241,100,0,100353402,100,0,
        100390329,100,0,100345242,100,0,100353403,100,0,100390330,100,0,109040373,100,0,109000565,100,0,
        109010517,100,0,109030492,100,0,102020583,100,0,102040638,100,0,102010681,100,0,102000626,100,0,
        102030575,100,0,104000656,100,0,104010639,100,0,104040650,100,0,104020626,100,0,104030639,100,0,
        106000606,100,0,106020675,100,0,106010631,100,0,106030707,100,0,106040579,100,0,101011025,100,0,
        101040587,100,0,101020806,100,0,101030890,100,0,101000860,100,0,114000304,100,0,114010285,100,0,
        114020187,100,0,114030187,100,0,108000599,100,0,108010588,100,0,108020498,100,0,108040562,100,0,
        108030612,100,0,116010180,100,0,116020182,100,0,116000206,100,0,116030220,100,0,109040374,100,0,
        109000566,100,0,109010518,100,0,109030493,100,0,102020584,100,0,102040639,100,0,102010682,100,0,
        102000627,100,0,102030576,100,0,104000657,100,0,104010640,100,0,104040651,100,0,104020627,100,0,
        104030640,100,0,106000607,100,0,106020676,100,0,106010632,100,0,106030708,100,0,106040580,100,0,
        101011026,100,0,101040588,100,0,101020807,100,0,101030891,100,0,101000861,100,0,114000305,100,0,
        114010286,100,0,114020188,100,0,114030188,100,0,108000600,100,0,108010589,100,0,108020499,100,0,
        108040563,100,0,108030613,100,0,116010181,100,0,116020183,100,0,116000207,100,0,116030221,100,0,
    ];
}

public sealed partial class CharStore
{
    private const string RevelationShopKey="chantri_mia_purchases";
    private static bool ReserveRevelationPurchase(JsonObject root,uint item,
        RevelationShop.Price price,int count,int week)
    {
        if (price.Limit==0 && price.Restores==0) return true;
        if ((root[RevelationShopKey]??=new JsonObject()) is not JsonObject purchases) return false;
        string key=(price.Restores==0 ? item : price.Restores).ToString(System.Globalization.CultureInfo.InvariantCulture);
        int seen=0;
        if (purchases[key] is {} value && (value is not JsonValue n ||
            !n.TryGetValue<int>(out seen) || seen<0)) return false;
        if (item==RevelationShop.Jar)
        {
            // Keep the week number rather than carrying a count past Thursday 06:00.
            if (count!=1 || seen>=week) return false;
            purchases[key]=week;
        }
        else if (price.Restores!=0)
        {
            // A traded or legacy box can be returned, but never create negative spending.
            purchases[key]=Math.Max(0,seen-count);
        }
        else
        {
            if (count>price.Limit-seen) return false;
            purchases[key]=seen+count;
        }
        return true;
    }

    internal NpcBuyResult? BuyRevelationItem(CharRow row,uint item,uint quantity,DateTimeOffset now)
    {
        if (row.Level<100 || !RevelationShop.Offers.TryGetValue(item,out var price) ||
            quantity==0 || quantity>int.MaxValue/price.Count ||
            price.Limit!=0 && quantity>price.Limit ||
            quantity>StackCapacity(item) ||
            item is >=10318089 and <=10318092 or >=10318128 and <=10318131 &&
            !GiftCatalog.Contains(item)) return null;
        var completed=QuestCatalog.EffectiveCompleted(row);
        if (!completed.Contains(12353u) && !completed.Contains(12363u)) return null;

        var bag=GetInventory(row).OrderBy(e=>e.Slot).ToArray();
        var costs=new List<(uint,int,long,long)>();
        bool Charge(long currency,int required)
        {
            foreach (var entry in bag)
            {
                if (entry.ItemId!=currency || entry.Count<1 ||
                    !AllowedBagPosition(row,currency,entry.Slot) || LockedInBag(row,entry.Slot)) continue;
                int used=(int)Math.Min(required,entry.Count);
                costs.Add((0,entry.Slot,currency,used));
                required-=used;
                if (required==0) return true;
            }
            return false;
        }

        int count=checked((int)quantity);
        if (!Charge(price.Currency,count*price.Count) ||
            price.Stones>0 && !Charge(RevelationShop.Aiolite,checked(count*price.Stones))) return null;
        var root=PrepareBagRemoval(row,costs,out var after);
        if (root==null || !ReserveRevelationPurchase(root,item,price,count,(RevelationDay(now)+4)/7) ||
            !PlaceInBag(row,after,item,count,out var result)) return null;
        string? state=WriteReceivedItems(row,root.ToJsonString(),after);
        if (state==null || !GetInventory(row with {StateJson=state}).OrderBy(e=>e.Slot)
            .SequenceEqual(after.OrderBy(e=>e.Slot))) return null;
        var saved=CommitCharacterState(row,state);
        return saved==null ? null : new NpcBuyResult(saved,result.Slot,item,result.Count);
    }
}
