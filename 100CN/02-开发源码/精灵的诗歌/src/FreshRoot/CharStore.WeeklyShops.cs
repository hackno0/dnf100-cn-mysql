#nullable enable
using System;
using System.Collections.Generic;

namespace FreshRoot;

public sealed partial class CharStore
{
    // FIX-0016 / FIX-0017. CN100 Lucille_Chantri, Lucille_Raid, Helga and
    // Lobato_Alliance_Camp. Keep payment, item placement and any account
    // counter in the same store commit. Return boxes cost unopened goods.
    private static (int Item,int Units,int Second,int Other,int AccountLimit) WeeklyPrice(uint shop,uint item)
        => shop switch
        {
            100000348 or 100000349 or 100000362 => item switch
            {
                10317419 => (490023251,1,0,0,0),
                10317915 or 10317916 => (10317908,1,0,0,0),
                10317917 => (10317419,36,0,0,0),
                10317918 => (10317419,18,10317908,4,0),
                490019755 => (10317419,235,0,0,0),
                490019984 => (10317419,120,0,0,0),
                >=10317935 and <=10317938 => ((int)item-20,1,0,0,0),
                490019756 when shop==100000348 => (490019755,1,0,0,0),
                490023433 when shop is 100000349 or 100000362 => (490019755,1,0,0,0),
                >=490020001 and <=490020017 => ((int)item-17,1,0,0,0),
                _ => default
            },
            100000305 => item switch
            {
                10313061 => (490023246,1,0,0,0),
                10313618 => (10313061,468,10312876,100,0),
                10315128 => (10315126,600,0,0,0),
                490015808 => (10315126,500,0,0,2),
                490015809 => (10315126,2000,0,0,1),
                490015998 => (10315126,150,0,0,3),
                _ => default
            },
            _ => default
        };

    private NpcBuyResult? BuyWeeklyGoods(CharRow row,uint town,uint area,uint npc,uint shop,uint item,uint quantity,DateTimeOffset now)
    {
        var price=WeeklyPrice(shop,item);
        if (PostgresUp || price.Units<=0 || quantity is 0 or >65535 ||
            quantity>StackCapacity(item) || row.Job is <0 or >=16 || row.Level<(town==40?17:100)) return null;
        var done=QuestCatalog.EffectiveCompleted(row);
        bool vendor=(town,area,npc,shop) switch
        {
            (92,0,100000602 or 100000636,100000348) or (92,0,100000672,100000362) => done.Contains(12353u) || done.Contains(12363u),
            (93,1,100000608 or 100000650,100000349) => true,
            (40,3,100000322 or 100000395,100000305) => done.Contains(3159u) && done.Contains(12151u),
            (81,1,100000386,100000305) => true,
            _ => false
        };
        if (!vendor) return null;
        lock (_gate)
        {
            AdventureAccount? account=null;
            if (price.AccountLimit>0)
            {
                string period=item==490015998 ? DungeonCountsWeek(now) : LimitPeriodKey("monthly",now);
                account=AdventureData(row.AccountId);
                var counts=new Dictionary<long,ShopCounter>(account.PalacePurchases??new());
                int used=counts.TryGetValue(item,out var seen) && seen.Period==period ? seen.Used : 0;
                if (used<0 || used+quantity>price.AccountLimit) return null;
                counts[item]=new(period,used+(int)quantity);
                account=account with { PalacePurchases=counts };
            }
            var take=new List<(uint,int,long,long)>();
            if (!PlanLandMaterial(row,price.Item,(long)quantity*price.Units,take) ||
                price.Other>0 && !PlanLandMaterial(row,price.Second,(long)quantity*price.Other,take) ||
                PrepareBagRemoval(row,take,out var bag) is not {} root ||
                !PlaceInBag(row,bag,item,quantity,out var grant) || LockedInBag(row,grant.Slot) ||
                WriteReceivedItems(row,root.ToJsonString(),bag) is not {} state) return null;
            var saved=account==null ? CommitCharacterState(row,state) :
                CommitTeamAndCharacter(row,account,state,row.Level);
            return saved==null ? null : new(saved,grant.Slot,item,grant.Count);
        }
    }
}
