#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;

namespace FreshRoot;

public sealed partial class GameServer
{
    private sealed partial record Festival
    {
        // 同一商品在不同港口阶段只占一份限购。关开活动不重置账号购买数。
        public Dictionary<uint,ShopCount> SidePurchases03 { get; init; } = new();
    }

    // 商人和商品必须同时匹配。价格由公共的原始物品表 FestivalTradeGoods 提供。
    private sealed record SideOffer03(ushort Activity,int Limit=0,bool Weekly=false,int Ports=0);
    private static readonly Dictionary<uint,SideOffer03> SideOffers03 = new()
    {
        [490020766]=new(601,2), [490020767]=new(601,1),
        [490020769]=new(601,1), [490020770]=new(601,1,true),
        [490020772]=new(601,3), [490020773]=new(601,1,true),
        [490020776]=new(601,1),
        [490022049]=new(2557,1), [490022050]=new(2557,2),
        [490022051]=new(2557,2), [490022052]=new(2557,1,true),
        [490022053]=new(2557,1), [490022057]=new(2557,1),
        [490022059]=new(2557), [490022060]=new(2557,1),
        [490022047]=new(2557,1,Ports:7), [490022048]=new(2557,1,Ports:7),
        [490022046]=new(2557,1,Ports:8),
        [490009181]=new(2365), [490009182]=new(2365),
        [490009185]=new(2365), [490009186]=new(2365),
        [490009187]=new(2365), [490009188]=new(2365)
    };

    private async Task<bool> BuySideItem03Async(Stream stream,GameSession s,byte[] body,uint npc,uint shop)
    {
        ushort activity=(npc,shop) switch
        {
            (400001218,400000158)=>601,
            (400001249,400000187) or (400001262,400000188) or (400001263,400000189)=>2557,
            (20325,101262)=>2365,
            _=>0
        };
        uint item=BitConverter.ToUInt32(body,0), quantity=BitConverter.ToUInt32(body,4);
        int slot=0;
        long count=0;
        var before=s.Selected;
        bool ok=body.Length==17 && body[16]==0 && activity!=0 && before!=null &&
            SideOffers03.TryGetValue(item,out var offer) && offer.Activity==activity &&
            FestivalTradeGoods.Prices.TryGetValue(item,out var price) && price.Amount>0 &&
            quantity>0 && quantity<=int.MaxValue/price.Amount &&
            await FestivalOperationAsync(stream,s,activity,(row,old,day)=>
            {
                if (row!=before || row.Level<1 || s.Town!=38 || s.Area!=1) return null;
                if (activity==2365)
                {
                    // 新购支援晶体需要完整的参与礼。已有晶体和爆竹仍可兑换可用的原版礼盒。
                    if (KnightPeriod03(DateTimeOffset.UtcNow)==null || !ModCatalog.HasRepair("2365") ||
                        (item is 490009181 or 490009182) && !KnightPrizeReady03() ||
                        FestivalTradeGoods.JoustBox(item) && !GiftCatalog.Contains(item)) return null;
                }
                if (activity==2557)
                {
                    if (!AirDate03(day,out _)) return null;
                    int visited=FestivalRules.Ports.Count(port=>old.Air2557.Visited.Contains(port.Id));
                    int stage=shop switch { 400000187=>8,400000188=>7,_=>0 };
                    // 旧商店仍可买它列出的基础商品，不可提前买锁住的物品。
                    // open npc shop city 和原窗都按八个到港位的合计判定，不额外限定城市顺序。
                    if (stage>visited || offer.Ports>stage) return null;
                }
                int period=offer.Weekly?(day-3)/7:0;
                var prior=old.SidePurchases03.GetValueOrDefault(item);
                if (prior!=null && prior.Period>period) return null;
                int used=prior?.Period==period ? prior.Quantity : 0;
                if (offer.Limit>0 && (used<0 || quantity>offer.Limit-used)) return null;
                var edit=_store.FestivalExchange(row,[(price.Currency,price.Amount*(int)quantity,null)],
                    item,(int)quantity);
                if (edit==null) return null;
                var bag=CharStore.GetInventory(row);
                var gained=CharStore.GetInventory(edit.After).Where(i=>i.ItemId==item && !bag.Contains(i)).ToArray();
                if (gained.Length!=1) return null;
                slot=gained[0].Slot;
                count=gained[0].Count;
                var next=offer.Limit==0?old:old with
                {
                    SidePurchases03=new(old.SidePurchases03){[item]=new(period,used+(int)quantity)}
                };
                return new(next,edit,[]);
            });
        await SendActivitySale03Async(stream,s,ok,item,slot,count,"side");
        if (activity==2365 && before!=null && CurrentPlayer(s) && s.Selected?.Id==before.Id)
        {
            if (ok)
                await ActivityFeedbackAsync(stream,s,$"艾莉亚 · {FestivalName(item)} ×{quantity} 已放入{RewardTab(slot)}。");
            else
            {
                string why=!VisibleTogether(2365) ? "活动未开启" :
                    s.Town!=38 || s.Area!=1 ? "请回到赛丽亚房间找艾莉亚" :
                    !ModCatalog.HasRepair("2365") || item is 490009181 or 490009182 && !KnightPrizeReady03()
                        ? "本次启动的马战资料不完整" :
                    FestivalTradeGoods.Prices.TryGetValue(item,out var cost) && SideOffers03.TryGetValue(item,out var goods) &&
                        goods.Activity==2365 && quantity>0
                        ? $"请核对未锁定的{FestivalName(cost.Currency)} ×{(long)quantity*cost.Amount} 和背包空位"
                        : "请重新选择商品和数量";
                await ActivityFeedbackAsync(stream,s,$"艾莉亚 · {why}，本次未扣材料。");
            }
        }
        if (activity is 601 or 2557 && CurrentPlayer(s) && s.Selected?.Id==before?.Id)
        {
            string title=activity==601 ? "像素勇士大创造" : "飞空艇传说";
            string check=!VisibleTogether(activity) ? "活动未开启" : activity==601
                ? "请核对复古像素碎片、限购次数和背包空间" : "请核对到港城市数、周年印章、限购次数和背包空间";
            await ActivityFeedbackAsync(stream,s,ok
                ? $"{title} · {FestivalName(item)} ×{quantity} 已放入{RewardTab(slot)}。"
                : $"{title} · {check}，本次未扣材料。");
        }
        return true;
    }
}
