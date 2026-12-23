#nullable enable
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;

namespace FreshRoot;

// itemshop/chn_2022_laborday_shop.shp. Only the 11 + 2 original products.
// The two optional gold tabs continue to use the active LevelShops rules.
internal static class ForestFestival
{
    internal const int Fruit=490710872;
    internal const uint Background=490710904;
    internal sealed record Offer(string Name,int Price,int Limit=0,int Currency=Fruit);
    private static readonly Dictionary<uint,Offer> Goods = new()
    {
        [490710906]=new("神兽神器装扮升级券",30,1),
        [490710886]=new("神器克隆装扮升级券",30,1),
        [490710905]=new("精灵之声宝珠称号套装礼盒",12,1),
        [Background]=new("精灵咏叹调特殊背景画面更换券",8,1),
        [490710885]=new("玲珑徽章自选礼盒",8,1),
        [490710903]=new("梦想白金徽章礼盒",8,1),
        [490710902]=new("[黑色典藏]精灵咏叹调装扮套装礼盒",8,1),
        [490710882]=new("灿烂的徽章自选礼盒 (黄色/绿色)",3,2),
        [490710901]=new("[黑色典藏]精灵咏叹调光环礼盒",2,1),
        [490710900]=new("精灵咏叹调武器装扮自选礼盒",2),
        [490710899]=new("大容量强化增幅支援自选礼袋",1),
        [490710873]=new("世界树果实礼盒 (1个)",1,0,490710864),
        [490710874]=new("世界树果实礼盒 (1个)",1,0,490710865)
    };
    internal static Offer? Find(uint item)=>Goods.GetValueOrDefault(item);
}

public sealed partial class GameServer
{
    private sealed partial record Festival
    {
        public Dictionary<uint,int> ForestPurchases { get; init; }=new();
    }

    private bool InForestShopTown(GameSession s) =>
        !_store.PostgresUp && CurrentPlayer(s) && s.Selected is { Level:>=1 } row && row.AccountId==s.Account &&
        s.Phase=="Town" && s.SpecialRunKind==0 && s.SpecialRunPartyId==0 && !IsAnyRaidChannel(s);

    private async Task<(CharStore.NpcBuyResult? Item,string Reason)> BuyForestFestivalAsync(
        GameSession s,uint item,uint qty,ForestFestival.Offer offer)
    {
        if (!InForestShopTown(s) || !DestinyCN.AtInn(s) || s.Selected is not {} row)
            return (null,"请到赛丽亚房间的森中仙灵处兑换。");
        if (qty is 0 or >ushort.MaxValue || qty>int.MaxValue/offer.Price ||
            (item is not (490710906 or 490710886 or ForestFestival.Background) && !GiftCatalog.Contains(item)))
            return (null,"兑换数量或商品资料不完整，未扣材料。");

        var state=await EnsureAuctionStateAsync();
        await _auctionLock.WaitAsync();
        try
        {
            if (s.Selected!=row || !InForestShopTown(s) || !DestinyCN.AtInn(s))
                return (null,"角色或地点已变化，请重新打开商店。");
            var old=ReadFestival(state,row.AccountId);
            int used=old.ForestPurchases.GetValueOrDefault(item);
            if (offer.Limit>0 && (used<0 || qty>offer.Limit-used))
                return (null,$"{offer.Name} 每账号限兑 {offer.Limit} 件，已兑换 {used} 件。");
            int price=checked((int)qty*offer.Price);
            var edit=_store.FestivalExchange(row,[(offer.Currency,price,null)],item,(int)qty);
            if (edit==null)
            {
                string payment=offer.Currency switch
                {
                    490710864 => "未开启的精灵咏叹调宠物自选礼盒",
                    490710865 => "未开启的世界树之叶纹章礼盒",
                    _ => "世界树果实"
                };
                return (null,$"需要{payment} ×{price}，请检查材料数量、锁定状态和背包空位。");
            }
            var bag=CharStore.GetInventory(row);
            var gains=CharStore.GetInventory(edit.After).Where(i=>i.ItemId==item && !bag.Contains(i)).ToArray();
            if (gains.Length!=1 || gains[0].Count-bag.Where(i=>i.ItemId==item && i.Slot==gains[0].Slot)
                    .Sum(i=>i.Count)!=qty || item==490710901 && gains[0].Count>1000)
                return (null,"背包无法放下这些商品，未扣材料。");
            var change=BeginAuctionChange(state);
            if (offer.Limit>0)
                change.Added.Festivals[row.AccountId]=old with
                    {ForestPurchases=new(old.ForestPurchases){[item]=used+(int)qty}};
            if (!CommitAuctionChange(state,change,edit))
                return (null,"兑换未保存，请重新打开商店后重试。");
            return (new CharStore.NpcBuyResult(edit.After,gains[0].Slot,item,gains[0].Count),"");
        }
        finally { _auctionLock.Release(); }
    }
}
