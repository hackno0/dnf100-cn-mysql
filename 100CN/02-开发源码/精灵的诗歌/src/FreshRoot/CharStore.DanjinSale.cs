#nullable enable
using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;

namespace FreshRoot;

public sealed partial class CharStore
{
    // FIX-0009 第149批。国服 (r)cerashop.etc [item etc] 与
    // chn_cerashop_multibonus.etc 的 bonus item。同一笔交易要同时放下三样。
    internal static (long Item,int Count,int Gold,int Cera) DanjinSale(uint product) => product switch
    {
        106198 => (490711012,1,0,300),
        106199 => (490711012,10,0,2800),
        106200 => (490711012,50,0,11800),
        106201 => (490711012,100,0,23000),
        106202 => (490711014,1,1200000,0),
        _ => default
    };

    internal CharRow? PurchaseDanjin(CharRow row,uint[] products,out string reason)
    {
        reason="请重新选择土罐商品";
        if (row.Level<1 || products.Length is <1 or >32) return null;
        int gold=GetGold(row),cera=GetCera(row),potion=0,keys=0;
        foreach (uint product in products)
        {
            var sale=DanjinSale(product);
            if (sale.Count<=0 || !CashShopCatalog.TryGet(product,out var offer) || offer==null ||
                offer.Item!=sale.Item || offer.Cera!=sale.Cera || offer.Count!=sale.Count) return null;
            if (gold<sale.Gold) { reason="金币不足"; return null; }
            if (cera<sale.Cera) { reason="点券不足"; return null; }
            gold-=sale.Gold;
            cera-=sale.Cera;
            if (sale.Item==490711012) potion+=sale.Count;
            keys+=sale.Count; // Each potion includes one notebook and one key.
        }

        // Plan the whole cart on a copy. A bonus that does not fit cancels
        // all five products, including separately purchased gold keys.
        var bag=GetInventory(row);
        reason="请整理消耗品栏和材料栏，给商品和赠品留出位置";
        if (potion!=0 && (!PlaceInBag(row,bag,490711012,potion,out _,quickFirst:true) ||
            !PlaceInBag(row,bag,490711013,potion,out _))) return null;
        if (!PlaceInBag(row,bag,490711014,keys,out _,quickFirst:potion==0)) return null;
        reason="背包或余额已变化，请重新购买";
        var json=WriteReceivedItems(row,row.StateJson,bag);
        if (json==null) return null;
        if (gold!=GetGold(row)) json=WithGold(json,gold);
        if (cera!=GetCera(row)) json=WithCera(json,cera);
        var next=row with {StateJson=json};
        if (GetGold(next)!=gold || GetCera(next)!=cera) return null;
        return CommitCharacterState(row,json);
    }
}

public sealed partial class GameServer
{
    private async Task<bool> BuyDanjinAsync(Stream stream,GameSession s,byte[] body)
    {
        if (body.Length<19 || body[1]!=0 || body[3]!=0 || body[2] is <1 or >32 ||
            body.Length<4+15*body[2]) return false;
        var products=Enumerable.Range(0,body[2]).Select(i=>BitConverter.ToUInt32(body,7+15*i)).ToArray();
        if (!products.Any(id=>CharStore.DanjinSale(id).Item!=0)) return false;
        var before=s.Selected;
        string reason=!Activities.Enabled(DanjinClassic.Event) ? "活动未开启" :
            !CanUseDanjin(s) ? "请回到普通城镇再试" : "请只选择土罐商品后重试";
        var next=before!=null && CanUseDanjin(s) && body.Length==4+15*products.Length &&
            products.All(id=>CharStore.DanjinSale(id).Item!=0)
            ? _store.PurchaseDanjin(before,products,out reason) : null;
        int total=products.Length>1 ? products.Length : 0;
        if (next==null || before==null)
        {
            await SendAsync(stream,s,1,64,Packets.CashShopRejected(20,products[0],total,total),"danjin-sale-denied64");
            if (CurrentPlayer(s)) await ActivityFeedbackAsync(stream,s,$"土罐商城 · 未扣款。{reason}。");
        }
        else
        {
            ApplyTicketRow(s,next);
            int completed=0;
            foreach (var group in products.GroupBy(x=>x))
            {
                completed+=group.Count();
                await SendAsync(stream,s,1,64,Packets.CashShopPurchased(group.Key,total,total==0 ? 0 : completed),"danjin-sale64");
            }
            await SendQuestInventoryChangesAsync(stream,s,before,next);
            int gold=CharStore.GetGold(before)-CharStore.GetGold(next);
            int cera=CharStore.GetCera(before)-CharStore.GetCera(next);
            string payment=gold==0 ? cera+"点券" : cera==0 ? gold+"金币" : cera+"点券、"+gold+"金币";
            await PublishBagReceiptAsync(stream,s,"土罐商城 · 已用"+payment,before,next,DanjinRewardName);
        }
        if (s.Selected!=null)
        {
            await SendAsync(stream,s,0,14,Packets.GoldWallet14((uint)Math.Max(0,CharStore.GetGold(s.Selected))),"danjin-gold14");
            await SendAsync(stream,s,0,53,Packets.CeraWallet53(CharStore.GetCera(s.Selected)),"danjin-cera53");
        }
        return true;
    }
}
