#nullable enable
using System;
using System.Collections.Generic;

namespace FreshRoot;

public sealed partial class CharStore
{
    // Lemiedia_Basilica_Majar.shp, all sixteen job tabs. The four boxes
    // still use C160. Their quantities must not be credited on purchase.
    private static (int Material,int Price,int Daily) GuidanceCost(uint item) => item switch
    {
        10312874 => (10312873,1,0),
        10313408 => (3330,20,0),
        10313409 => (10305821,2,0),
        10313410 or 10313411 => (10158124,1,0),
        10306639 or 10309050 => (10158124,1,10),
        10305821 => (10305820,1,0),
        3330 => (3331,1,0),
        10158124 => (10088692,5,0),
        _ => default
    };

    private NpcBuyResult? BuyGuidanceMaterial(CharRow row,uint item,uint quantity,DateTimeOffset now)
    {
        var price=GuidanceCost(item);
        if (PostgresUp || price.Price<=0 || quantity is 0 or >65535 ||
            quantity>StackCapacity(item) || row.Job is <0 or >=16) return null;
        lock (_gate)
        {
            AdventureAccount? account=null;
            if (price.Daily!=0)
            {
                string day=LimitPeriodKey("daily",now);
                account=AdventureData(row.AccountId);
                var counts=new Dictionary<long,ShopCounter>(account.PalacePurchases??new());
                int used=counts.TryGetValue(item,out var seen) && seen.Period==day ? seen.Used : 0;
                if (used<0 || used+quantity>price.Daily) return null;
                counts[item]=new(day,used+(int)quantity);
                account=account with { PalacePurchases=counts };
            }
            var take=new List<(uint,int,long,long)>();
            if (!PlanLandMaterial(row,price.Material,(long)quantity*price.Price,take) ||
                PrepareBagRemoval(row,take,out var bag) is not {} root ||
                !PlaceInBag(row,bag,item,quantity,out var grant) || LockedInBag(row,grant.Slot) ||
                WriteReceivedItems(row,root.ToJsonString(),bag) is not {} state) return null;
            var saved=account==null ? CommitCharacterState(row,state) :
                CommitTeamAndCharacter(row,account,state,row.Level);
            return saved==null ? null : new(saved,grant.Slot,item,grant.Count);
        }
    }
}
