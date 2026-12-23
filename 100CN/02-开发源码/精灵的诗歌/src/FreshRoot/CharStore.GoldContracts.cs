#nullable enable
using System;
using System.IO;
using System.Threading.Tasks;

namespace FreshRoot;

public sealed partial class CharStore
{
    // CN100 etc/(r)cerashop.etc [premium]. Gold and CERA are separate
    // columns. Match the ordinary catalog as well to avoid repricing variants.
    internal static (long Item,int Gold) GoldContract(uint product) => product switch
    {
        105770 => (490706833,2_000_000),
        105771 => (490706834,4_000_000),
        105772 => (490706835,2_000_000),
        103061 => (10000389,1_500_000),
        _ => default
    };

    internal CharRow? PurchaseGoldContract(CharRow row,uint product,int quantity)
    {
        var (item,price)=GoldContract(product);
        if (price<=0 || quantity is <1 or >32 || !CashShopCatalog.TryGet(product,out var offer) ||
            offer is not {Cera:0,Count:1} || offer.Item!=item ||
            !PremiumContracts.Rules.TryGetValue(item,out var rule) || rule.Seconds!=7*86400) return null;
        long cost=(long)price*quantity;
        int balance=GetGold(row);
        if (balance<cost) return null;
        string paid=WithGold(row.StateJson,balance-(int)cost);
        if (GetGold(row with { StateJson=paid })!=balance-cost) return null;
        return CommitPremiumGift(row,paid,[new GiftCatalog.Reward(item,quantity,"premium")]);
    }
}

public sealed partial class GameServer
{
    private async Task<bool> BuyGoldContractAsync(Stream stream,GameSession s,uint product,int quantity)
    {
        if (CharStore.GoldContract(product).Item==0) return false;
        var saved=CurrentPlayer(s) && s.Selected!=null && s.Selected.AccountId==s.Account
            ? _store.PurchaseGoldContract(s.Selected,product,quantity) : null;
        if (saved==null)
            await SendAsync(stream,s,1,64,Packets.CashShopRejected(20,product),"contract-gold-reject64");
        else
        {
            ApplyTicketRow(s,saved);
            int multiple=quantity>1 ? quantity : 0;
            await SendAsync(stream,s,1,64,Packets.CashShopPurchased(product,multiple,multiple),"contract-gold64");
            await SendPremiumContractsAsync(stream,s);
        }
        if (s.Selected!=null)
        {
            await SendAsync(stream,s,0,14,Packets.GoldWallet14((uint)Math.Max(0,CharStore.GetGold(s.Selected))),"contract-gold14");
            await SendAsync(stream,s,0,53,Packets.CeraWallet53(CharStore.GetCera(s.Selected)),"contract-cera53");
        }
        return true;
    }
}
