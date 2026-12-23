#nullable enable
using System;
using System.Globalization;
using System.IO;
using System.Threading.Tasks;

namespace FreshRoot;

public sealed partial class CharStore
{
    // 105773 is a box. Its purchase limit and lifetime are independent.
    internal const long KingContractBox=490706836;
    internal static bool DailyShopItem(long item) => FatiguePotions.CashShop(item) ||
        HarlemDaily(item) || item is 490709062 or 490709061 or 490708240 || item==KingContractBox || PcDailyItem(item) || RuneGifts.Daily(item) || CrowDailyTicket(item) || ChesterReset(item);

    private static string ShopWeek(DateTimeOffset at)
    {
        // [buy restrict item] 101 is the group shared by the Monday
        // [每周] products 106051..106055, independent of the raid calendar.
        var local=at.ToOffset(TimeSpan.FromHours(8)).AddHours(-6);
        int elapsed=((int)local.DayOfWeek+6)%7;
        return local.AddDays(-elapsed).ToString("yyyyMMdd",CultureInfo.InvariantCulture);
    }

    internal PurchasedItem? PurchaseKingBox(CharRow row,int quantity,DateTimeOffset at)
    {
        if (quantity!=1 || !CashShopCatalog.TryGet(105773,out var offer) ||
            offer is not {Item:KingContractBox,Count:1,Cera:0} || !GiftCatalog.Contains(KingContractBox)) return null;
        const int price=1_500_000;
        int gold=GetGold(row);
        var bag=GetInventory(row);
        if (gold<price || !PlaceInBag(row,bag,KingContractBox,1,out var grant)) return null;
        string? state=WriteReceivedItems(row,WithGold(row.StateJson,gold-price),bag);
        if (state==null || GetGold(row with {StateJson=state})!=gold-price) return null;
        string week=ShopWeek(at);
        var saved=CommitService(row,at,service=>
            string.CompareOrdinal(service.KingBoxWeek,week)>=0 ? null :
                new(service with {KingBoxWeek=week},state));
        return saved==null ? null : new(saved,grant.Slot,grant.Count,grant.IsNew,at.ToUnixTimeSeconds());
    }
}

public sealed partial class GameServer
{
    private async Task BuyKingBoxAsync(Stream stream,GameSession s,int quantity)
    {
        var grant=CurrentPlayer(s) && s.Selected!=null && s.Selected.AccountId==s.Account
            ? _store.PurchaseKingBox(s.Selected,quantity,DateTimeOffset.UtcNow) : null;
        if (grant==null)
            await SendAsync(stream,s,1,64,Packets.CashShopRejected(20,105773),"king-box-rejected64");
        else
        {
            ApplyTicketRow(s,grant.Row);
            await SendAsync(stream,s,1,64,Packets.CashShopPurchased(105773,0,0),"king-box64");
            if (grant.IsNew)
                await SendAsync(stream,s,0,916,Packets.NewItem916(grant.Slot,CharStore.KingContractBox,grant.Count),"king-box916");
            else
                await SendAsync(stream,s,0,14,Packets.UpdateItem14(grant.Slot,CharStore.KingContractBox,grant.Count),"king-box14");
        }
        if (s.Selected!=null)
        {
            await SendAsync(stream,s,0,14,Packets.GoldWallet14((uint)CharStore.GetGold(s.Selected)),"king-box-gold14");
            await SendAsync(stream,s,0,53,Packets.CeraWallet53(CharStore.GetCera(s.Selected)),"king-box-cera53");
        }
    }
}
