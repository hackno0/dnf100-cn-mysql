#nullable enable
using System;
using System.Collections.Generic;
using System.Linq;
using System.IO;

namespace FreshRoot;

public sealed partial class CharStore
{
    internal static int CashExpansion(uint product)=>product switch {101098=>0,102046=>1,102531=>2,_=>-1};
    internal static int CashCargo(uint product)=>product switch {
        100063=>0,100064=>1,100065=>2,100066=>3,100067=>4,100068=>5,100069=>6,101062=>7,101063=>8,
        103662=>9,103663=>10,103664=>11,104889=>12,104890=>13,104891=>14,104892=>15,_=>-1
    };
    internal static bool SpecialCashProduct(uint product,CashShopCatalog.Offer offer)=>
        ServiceProduct(product)||DanjinSale(product).Item!=0||GoldContract(product).Item!=0||
        product is 105773 or ElfResolveOrb.Product or 9002484||Array.IndexOf(AccountCargoSales,product)>=0||
        AvatarExpansionTarget(offer.Item)>0||NameTagDays(product)>0||
        offer.Item==BattlePassCatalog.Value.Certificate||offer.Item==BattlePassCatalog.Value.Package;

    private DevilService? PlanCashLimits(DevilService service,CashShopCatalog.Offer offer,DateTimeOffset at)
    {
        if(WeeklyCashBag(offer.Item)) {
            uint product=(uint)(106051+offer.Item-490710156);
            if(offer.Count!=1||!GiftCatalog.Contains(offer.Item)||!CashShopCatalog.TryGet(product,out var catalog)||catalog!=offer)return null;
            string week=ShopWeek(at);
            if(week!=ShopWeek(DateTimeOffset.UtcNow)||string.CompareOrdinal(service.WeeklyBagWeek,week)>0)return null;
            var counts=service.WeeklyBagWeek==week&&service.WeeklyBags is {} prior?new Dictionary<long,int>(prior):[];
            int limit=product<=106052?2:1,bought=counts.GetValueOrDefault(offer.Item);
            if(bought<0||bought>=limit)return null;
            counts[offer.Item]=bought+1;return service with {WeeklyBagWeek=week,WeeklyBags=counts};
        }
        if(MonthlyCashProduct(offer.Item) is >0 and var monthly) {
            if(offer.Count!=1||!CashShopCatalog.TryGet(monthly,out var catalog)||catalog!=offer||monthly>=106045&&!GiftCatalog.Contains(offer.Item))return null;
            string month=CashShopMonth(at);
            if(month!=CashShopMonth(DateTimeOffset.UtcNow))return null;
            var purchases=service.MonthlyCashPurchases is {} prior?new Dictionary<long,string>(prior):[];
            if(purchases.TryGetValue(monthly,out var stamp)&&string.CompareOrdinal(stamp,month)>=0)return null;
            purchases[monthly]=month;return service with {MonthlyCashPurchases=purchases};
        }
        return service;
    }
    internal CharRow? PurchaseCashCart(CharRow expected,NativeCashCart.Request cart,DateTimeOffset now,out ushort error)
    {
        error=20;
        if(cart.Currency is not (0 or 2)||cart.Gift!=0||cart.Lines.Length is <1 or >64||cart.Lines.Any(line=>!line.Plain))return null;
        bool sewing=cart.Lines.Any(line=>SewingProduct(line.Product));
        if(sewing&&(!ActivitySwitches.Enabled(427)||cart.PcRoom!=0||
            cart.Lines.Any(line=>SewingProduct(line.Product)&&(line.Ability!=0||line.Period!=0))))return null;
        lock(_gate) {
            int index=_file.Characters.FindIndex(row=>row.Id==expected.Id&&row.AccountId==expected.AccountId&&row==expected);
            if(index<0)return null;
            string day=FatigueDay(now);
            var terms=(_file.DevilServices.GetValueOrDefault(expected.AccountId)??new DevilService(day)).Today(day);
            if(terms.Day!=day||terms.Repairs is <0 or >6||terms.JarLimit is <8 or >30||terms.Jars<0||terms.Jars>terms.JarLimit)return null;
            var row=expected;
            int initialCargo=_file.AccountCargoCapacity.GetValueOrDefault(expected.AccountId),accountCargo=initialCargo;
            var contracts=new List<GiftCatalog.Reward>();
            BattlePassState? pass=null;
            foreach(var line in cart.Lines) {
                CashShopCatalog.Offer? offer=null;bool avatar=false;
                if(CashShopCatalog.TryGet(line.Product,out var item)&&item!=null) {
                    offer=item;
                }else if(CashShopCatalog.TryGetAvatar(line.Product,out var style)&&style!=null&&line.Period==style.Period) {
                    offer=new(style.Item,1,style.Cera);avatar=true;
                }
                if(offer==null)return null;
                if(!avatar&&GoldContract(line.Product) is {Item:>0,Gold:>0} gold) {
                    if(offer.Item!=gold.Item||offer.Cera!=0||offer.Count!=1||!PremiumContracts.Rules.TryGetValue(gold.Item,out var rule)||rule.Seconds!=7*86400)return null;
                    if(GetGold(row)<gold.Gold){error=11;return null;}
                    row=row with {StateJson=WithGold(row.StateJson,GetGold(row)-gold.Gold)};
                    contracts.Add(new(gold.Item,1,"premium"));continue;
                }
                if(!avatar&&line.Product==105773) {
                    string week=ShopWeek(now);const int price=1_500_000;
                    if(offer is not {Item:KingContractBox,Cera:0,Count:1}||!GiftCatalog.Contains(KingContractBox)||string.CompareOrdinal(terms.KingBoxWeek,week)>=0)return null;
                    if(GetGold(row)<price){error=11;return null;}
                    var bag=GetInventory(row);
                    if(!PlaceInBag(row,bag,KingContractBox,1,out _)||WriteReceivedItems(row,WithGold(row.StateJson,GetGold(row)-price),bag) is not {} state)return null;
                    terms=terms with {KingBoxWeek=week};row=row with {StateJson=state};continue;
                }
                if(!avatar&&line.Product==ElfResolveOrb.Product) {
                    if(offer is not {Item:ElfResolveOrb.Ticket,Cera:0,Count:1})return null;
                    if(GetGold(row)<ElfResolveOrb.Gold){error=11;return null;}
                    var bag=GetInventory(row);
                    if(!PlaceInBag(row,bag,offer.Item,1,out _,quickFirst:true)||WriteReceivedItems(row,WithGold(row.StateJson,GetGold(row)-ElfResolveOrb.Gold),bag) is not {} state)return null;
                    row=row with {StateJson=state};continue;
                }
                if(!avatar&&DanjinSale(line.Product) is {Item:>0} danjin) {
                    if(offer.Item!=danjin.Item||offer.Count!=danjin.Count||offer.Cera!=danjin.Cera)return null;
                    if(GetGold(row)<danjin.Gold||GetCera(row)<danjin.Cera){error=11;return null;}
                    var bag=GetInventory(row);
                    if(danjin.Item==490711012&&(!PlaceInBag(row,bag,490711012,danjin.Count,out _,quickFirst:true)||!PlaceInBag(row,bag,490711013,danjin.Count,out _)))return null;
                    if(!PlaceInBag(row,bag,490711014,danjin.Count,out _)||WriteReceivedItems(row,row.StateJson,bag) is not {} state)return null;
                    row=row with {StateJson=WithGold(WithCera(state,GetCera(row)-danjin.Cera),GetGold(row)-danjin.Gold)};continue;
                }
                if(offer.Cera<=0)return null;
                if(offer.Cera>GetCera(row)){error=11;return null;}
                if(ServiceProduct(line.Product)) {
                    if(!KnownDevilOffer(line.Product,offer)||RenewDevilService(terms,line.Product,1,now) is not {} renewed)return null;
                    terms=renewed;row=row with {StateJson=WithCera(row.StateJson,GetCera(row)-(int)offer.Cera)};continue;
                }
                int cargoIndex=Array.IndexOf(AccountCargoSales,line.Product);
                if(cargoIndex>=0) {
                    int capacityBefore=cargoIndex==0?8:24+cargoIndex*8;
                    if(row.Level<60||accountCargo!=capacityBefore)return null;
                    accountCargo=cargoIndex==0?16:32+cargoIndex*8;
                    row=row with {StateJson=WithCera(row.StateJson,GetCera(row)-(int)offer.Cera)};continue;
                }
                if(AvatarExpansionTarget(offer.Item)>0) {
                    if(PlanAvatarExpansion(row,offer) is not {} expanded)return null;
                    row=expanded;continue;
                }
                if(NameTagDays(line.Product)>0) {
                    if(PlanNameTag(row,line.Product,offer,1,now.ToUnixTimeSeconds()) is not {} named)return null;
                    row=named;continue;
                }
                if(!avatar&&(offer.Item==BattlePassCatalog.Value.Certificate||offer.Item==BattlePassCatalog.Value.Package))
                {
                    if(!ActivitySwitches.Enabled(2520)||offer.Count!=1)return null;
                    pass??=GetBattlePass(expected.AccountId);
                    if(!GameServer.PlanBattlePassPurchase(pass,offer.Item==BattlePassCatalog.Value.Package))return null;
                    row=row with {StateJson=WithCera(row.StateJson,GetCera(row)-(int)offer.Cera)};
                    continue;
                }
                if(!avatar&&line.Product==9002484)return null;
                if(PlanCashLimits(terms,offer,now) is not {} limited)return null;
                terms=limited;
                var planned=PlanPurchaseItem(row,offer,1,CashExpansion(line.Product),CashCargo(line.Product),avatar,line.Period,line.Ability,now.ToUnixTimeSeconds());
                if(planned==null)return null;
                row=planned.Row;
            }
            if(row.StateJson==expected.StateJson||FatigueDay(now)!=FatigueDay(DateTimeOffset.UtcNow))return null;
            var next=_file.StageRoster();next.Characters[index]=row;
            if(pass!=null)
            {
                if(!ActivitySwitches.Enabled(2520))return null;
                pass.Revision=checked(pass.Revision+1);
                next.BattlePass=new(_file.BattlePass){[expected.AccountId]=pass};
            }
            if(terms!=(_file.DevilServices.GetValueOrDefault(expected.AccountId)??new DevilService(day)))
                next.DevilServices=new(_file.DevilServices){[expected.AccountId]=terms};
            if(accountCargo!=initialCargo)next.AccountCargoCapacity=new(_file.AccountCargoCapacity){[expected.AccountId]=accountCargo};
            if(contracts.Count>0) {
                var previous=_file.PremiumExpirations.GetValueOrDefault(expected.AccountId)??new();
                var expires=PremiumContracts.Extend(previous,contracts,now.ToUnixTimeSeconds());
                if(expires.Values.Any(until=>until<0||until>uint.MaxValue))return null;
                next.PremiumExpirations=new(_file.PremiumExpirations){[expected.AccountId]=expires};
            }
            if(sewing&&!ActivitySwitches.Enabled(427))return null;
            try {SaveFile(next);error=0;return row;}
            catch(Exception failure)when(failure is MySqlConnector.MySqlException or IOException or InvalidOperationException) {
                _log.Write("cash cart persistence rejected type="+failure.GetType().Name);return null;
            }
        }
    }
}
