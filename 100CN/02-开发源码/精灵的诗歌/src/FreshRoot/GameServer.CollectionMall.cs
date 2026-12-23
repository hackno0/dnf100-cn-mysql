#nullable enable
using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using CN100.Mods;

namespace FreshRoot;

public sealed partial class CharStore
{
    // MOD-0002. 商品号与物品号分离，授权来自本次 PVF 对应的规则。整单只写一次。
    internal CharRow? PurchaseCollectionBasket(CharRow row,uint[] sales,out string reason)
    {
        reason="请将典藏礼盒与其他商品分开购买";
        if(sales.Length is <1 or >32 || row.Level<1 || sales.Any(id=>ModRules.CollectionItem(id)==0))
            return null;
        reason="本次未上架这批礼盒，请核对典藏 MOD";
        var rules=ModCatalog.Data;
        if(rules.CollectionMall || rules.CollectionCera!=ModRules.CollectionPrice)return null;
        // 同一根盒只在当前启用的一个货架结算。旧版组合仍按该版已编译的柜台售卖。
        if(sales.Any(sale=>rules.Shop.Any(s=>s.Item==ModRules.CollectionItem(sale))))
        {
            reason="礼盒已移至森中仙灵商店，请重新选择商品";
            return null;
        }
        int cost=checked(sales.Length*rules.CollectionCera);
        int cera=GetCera(row);
        int gold=GetGold(row);
        if(cera<cost){reason=$"点券不足，每盒 {rules.CollectionCera} 点券，本次需 {cost} 点券";return null;}

        var bag=GetInventory(row);
        foreach(uint sale in sales)
        {
            uint item=ModRules.CollectionItem(sale);
            if(!rules.Gifts.ContainsKey(item) || !rules.StackLimits.TryGetValue(item,out int limit) ||
                limit!=99 || CashShopCatalog.TryGet(sale,out _) || CashShopCatalog.TryGetAvatar(sale,out _))
                return null;
            if(!PlaceInBag(row,bag,item,1,out var gain) || gain.Count>limit || LockedInBag(row,gain.Slot))
            {
                reason="请整理消耗品栏，给整单礼盒留出空间";
                return null;
            }
        }
        reason="背包或余额已变化，请重新购买";
        string? state=WriteReceivedItems(row,row.StateJson,bag);
        if(state==null)return null;
        state=WithCera(state,cera-cost);
        var next=row with {StateJson=state};
        if(GetGold(next)!=gold || GetCera(next)!=cera-cost)return null;
        return CommitCharacterState(row,state);
    }
}

public sealed partial class GameServer
{
    // 国服 C64，特别礼包与普通商品使用同一购物车，每条 15 字节。
    private async Task<bool> BuyCollectionBasketAsync(Stream stream,GameSession s,byte[] body)
    {
        if(body.Length<19 || body[1]!=0 || body[3]!=0 || body[2] is <1 or >32 ||
            body.Length<4+15*body[2])return false;
        var sales=Enumerable.Range(0,body[2]).Select(i=>BitConverter.ToUInt32(body,7+i*15)).ToArray();
        if(!sales.Any(id=>ModRules.CollectionItem(id)!=0))return false;
        var before=s.Selected;
        string reason=body.Length!=4+15*sales.Length ? "请重新选择商品" : "请回到城镇再购买";
        var saved=before!=null && CurrentPlayer(s) && s.Phase=="Town" &&
            s.SpecialRunKind==0 && s.SpecialRunPartyId==0 && body.Length==4+15*sales.Length
            ? _store.PurchaseCollectionBasket(before,sales,out reason) : null;
        int total=sales.Length>1 ? sales.Length : 0;
        if(saved==null || before==null)
        {
            await SendAsync(stream,s,1,64,Packets.CashShopRejected(20,sales[0],total,total),"collection-denied64");
            if(CurrentPlayer(s))await ActivityFeedbackAsync(stream,s,$"典藏商城 · 未扣款。{reason}。");
        }
        else
        {
            ApplyTicketRow(s,saved);
            // A64 只在最后一组满足总数等于已处理数，单件仍为 0/0。
            int completed=0;
            foreach(var group in sales.GroupBy(x=>x))
            {
                completed+=group.Count();
                await SendAsync(stream,s,1,64,Packets.CashShopPurchased(group.Key,total,total==0 ? 0 : completed),"collection-bought64");
            }
            // 发送变动格，随后用 53 回报点券余额，物品名称随客户端原有的物品号显示。
            await SendQuestInventoryChangesAsync(stream,s,before,saved);
            await ActivityFeedbackAsync(stream,s,$"典藏商城 · 已花费 {sales.Length*ModRules.CollectionPrice} 点券，{sales.Length} 个装扮礼盒已放入背包。");
        }
        if(s.Selected!=null)
            await SendAsync(stream,s,0,53,Packets.CeraWallet53(CharStore.GetCera(s.Selected)),"collection-cera53");
        return true;
    }
}

