#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;

namespace FreshRoot;

public sealed partial class CharStore
{
    // May festival task rewards have no purchase price. The caller owns
    // the once-only progress record and commits it with this wallet change.
    internal AuctionEdit? FestivalCredit(CharRow row,long item,int amount)
    {
        if (PostgresUp || amount<=0 || (item is not (490026238 or 490026239 or 490026290 or 490026303 or NeoDimensionCN.Fragment) &&
            !(amount==1 && DestinyRelics.Token(item))))
            return null;
        var before=AdventureMaterials(row.AccountId).Festival;
        if (!before.Change(item,amount,out var after)) return null;
        return new AuctionEdit(row,row) { FestivalCost=(before,after), FestivalGrant=(item,amount) };
    }

    private static bool MayShopProduct(uint item) => FestivalTradeGoods.Prices.ContainsKey(item) || item is
        490026240 or 490026249 or 490026233 or 490026239 or 490026253 or 490026250 or 490026251 or 490026252
        or 490026302 or 490026291 or 490026294 or 490026295 or 490026296 or 490026293 or 490026292 or 490026300 or 490026301
        or 490026352 or 490026420 or 490026540;

    // Select the account amount first. Only the remaining price may come
    // from unlocked old bag stacks. Both sources share the sale's receipt.
    internal AuctionEdit? FestivalExchange(CharRow row,
        (long Id,int Count,int? Slot)[] costs, uint result = 0, int quantity = 1)
    {
        var forest=ForestFestival.Find(result);
        // 次元商店只接受原价、单货币的整单，不能从别的活动挪用次元材料。
        NeoDimensionCN.Goods.TryGetValue(result,out var neo);
        if (neo!=null && (costs.Length!=1 || costs[0].Slot!=null || costs[0].Id!=neo.Currency ||
            costs[0].Count!=(long)neo.Price*quantity)) return null;
        if (neo==null && costs.Any(x=>NeoDimensionCN.Currency(x.Id))) return null;
        if (forest!=null && (costs.Length!=1 || costs[0].Slot!=null || costs[0].Id!=forest.Currency ||
            costs[0].Count!=(long)forest.Price*quantity)) return null;
        if (PostgresUp || costs.Length==0 || costs.Select(x=>x.Id).Distinct().Count()!=costs.Length ||
            quantity<=0 || !FestivalTradeGoods.Valid(result,quantity,costs) || (result is not (0 or 490711015 or 490711078 or 490711079 or 490711080) &&
            forest==null && neo==null && !MayShopProduct(result) && !FestivalRules.ElderShop.Any(x=>x.Item==result))) return null;
        var before=AdventureMaterials(row.AccountId).Festival;
        var wallet=before;
        var bag=GetInventory(row);
        var lines=new List<(uint,int,long,long)>();
        foreach (var cost in costs)
        {
            if (DestinyRelics.Token(cost.Id)) return null;
            bool common=FestivalMaterials.Shared(cost.Id);
            bool fruit=result==0 && cost.Id is >=490008888 and <=490008890;
            if (forest==null && cost.Id==ForestFestival.Fruit) return null;
            // 飞空艇补给仅限在指定格单独消耗一件，不能充当商店货币或合成原料。
            bool air=FestivalSupplies.AirshipSupply(cost.Id);
            if (air && (result!=0 || costs.Length!=1 || quantity!=1 || cost.Count!=1 || cost.Slot==null))
                return null;
            if (cost.Count<=0 || forest==null && !common && !fruit && !air && !FestivalTradeGoods.KnightCost(cost.Id) &&
                cost.Id is not (490025699 or 490026072 or >=490708133 and <=490708135 or 490711013 or 490711014 or 490711015)) return null;
            int need=cost.Count;
            if (common && !cost.Slot.HasValue)
            {
                int use=Math.Min(need,wallet.Count(cost.Id));
                if (use<0 || !wallet.Change(cost.Id,-use,out var less)) return null;
                wallet=less;
                need-=use;
            }
            if (need==0) continue;
            // The classic ten-draw counts all available jars, but must
            // start with the actual source selected in the client's bag.
            bool multi=cost.Id==DanjinClassic.Jar && result==0 && cost.Count==10 && cost.Slot.HasValue;
            foreach (var i in bag.Where(i=>i.ItemId==cost.Id && i.Count>0 &&
                (multi || !cost.Slot.HasValue || cost.Slot.Value==i.Slot))
                .OrderBy(i=>i.Slot==cost.Slot ? 0 : 1).ThenBy(i=>i.Slot))
            {
                if (LockedInBag(row,i.Slot)) continue;
                if (!AllowedBagPosition(row,i.ItemId,i.Slot) &&
                    !((common || cost.Id is 490708134 or 490711014) && i.Slot is >=3 and <=8 or >=65 and <=120)) continue;
                int take=(int)Math.Min(need,i.Count);
                lines.Add((0,i.Slot,i.ItemId,take));
                need-=take;
                if (need==0) break;
            }
            if (need!=0) return null;
        }
        var state=row.StateJson;
        if (lines.Count>0)
        {
            var root=PrepareBagRemoval(row,lines,out bag);
            if (root==null) return null;
            state=root.ToJsonString();
        }
        // The native panda shop also exchanges one panda coin for one
        // bamboo coin. The new coin belongs to the account, never the bag.
        bool bamboo=result==490026239;
        if (bamboo)
        {
            if (costs.Length!=1 || costs[0].Id!=490026238 || costs[0].Count!=quantity ||
                !wallet.Change(result,quantity,out var credited)) return null;
            wallet=credited;
        }
        else if (result!=0 && !PlaceInBag(row,bag,result,quantity,out _)) return null;
        if (lines.Count>0 || result!=0 && !bamboo)
        {
            var written=WriteReceivedItems(row,state,bag);
            if (written==null) return null;
            state=written;
        }
        return new AuctionEdit(row,row with { StateJson=state }) {
            FestivalCost=before==wallet ? null : (before,wallet),
            FestivalGrant=bamboo ? (490026239L,quantity) : null
        };
    }
}

public sealed partial class GameServer
{
    // Only a caller with an identified native action may supply a plan.
    private sealed record Letter(string Sender,string Title,string Body,long Item,int Count);
    private sealed record Purchase(Festival State, CharStore.AuctionEdit? Cost, Letter[] Letters);
    private async Task<bool> FestivalOperationAsync(Stream stream, GameSession s, ushort eventId,
        Func<CharRow,Festival,int,Purchase?> plan, bool needElfTown = false)
    {
        if (s.Phase != "Town" || !CurrentPlayer(s) || s.Selected is not {} row ||
            row.AccountId != s.Account || _store.PostgresUp) return false;
        var state = await EnsureAuctionStateAsync();
        Purchase? sale;
        await _auctionLock.WaitAsync();
        try
        {
            if (!CurrentPlayer(s) || s.Selected != row || s.Phase != "Town" ||
                (needElfTown && (!InElfTown(s) || !VisibleTogether(WorldTreeStory.PortalEvent,eventId))) ||
                !VisibleTogether(eventId)) return false;
            var current = ReadFestival(state,row.AccountId);
            var now=DateTimeOffset.UtcNow;
            if (eventId==322 &&
                !OnlineWelfare03.MachineAvailable(Activities.Read(),now)) return false;
            sale = plan(row,current,FestivalDay(now));
            if (sale == null || (sale.Cost != null && sale.Cost.Before != row)) return false;
            var change = BeginAuctionChange(state);
            change.Added.Festivals[row.AccountId] = sale.State;
            var rewardSettings=sale.Letters.Length==0 ? null : Activities.Read();
            foreach (var letter in sale.Letters)
            {
                if (letter.Item <= 0 || letter.Count <= 0) return false;
                var mail=QueueAuctionMail(change.Added,row.Id,row.AccountId,letter.Sender,letter.Title,
                    letter.Body,0,0,[(letter.Item,(long)letter.Count)]);
                if (eventId is HoneyTimeCN.Id or GoldenDust.Event)
                    StampOnlineReward(mail,eventId);
                if (rewardSettings!=null && !LimitActivityMail03(rewardSettings,eventId,letter.Item,mail))
                    return false;
                if (eventId==2615) mail.ExpiresAt=mail.CreatedAt+15L*86400;
            }
            if (eventId==DanjinClassic.Event && sale.State.LastClassic is {} opened &&
                opened.Revision!=(current.LastClassic?.Revision??0))
            {
                // Record only the mail IDs allocated for this paid batch, in its existing commit.
                var letters=change.Added.Mails;
                if (opened.Character!=row.Id || letters.Count!=opened.Draws.Length*2 ||
                    letters.Any(m=>m.ToCharId!=row.Id || m.ToAccount!=row.AccountId)) return false;
                change.Added.Festivals[row.AccountId]=sale.State with {
                    LastClassic=opened with { MailIds=letters.Select(m=>m.Id).ToArray() }
                };
            }
            if (sale.Cost is {} edit)
            {
                if (!CommitAuctionChange(state,change,edit)) return false;
                ApplyTicketRow(s,edit.After);
            }
            else if (!CommitAuctionChange(state,change)) return false;
            if (eventId==4180 && sale.State.Song.Character==row.Id &&
                sale.State.Song.Play!=current.Song.Play)
                s.ElfDefensePlay=sale.State.Song.Play;
            if (eventId==4181) RememberRing(s,row.AccountId,sale.State.ActiveRing);
        }
        finally { _auctionLock.Release(); }
        if (sale.Cost != null) await SendQuestInventoryChangesAsync(stream,s,row,sale.Cost.After);
        if (sale.Cost?.FestivalCost!=null && s.AdventureOwner==row.Id)
            await UpdateAdventureProgressAsync(stream,s);
        if (sale.Letters.Length>0)
        {
            await AlarmMailboxAsync(row.Id);
            if (s.Selected?.Id==row.Id && s.Account==row.AccountId)
                await MailReceiptAsync(stream,s,sale.Letters);
        }
        if (eventId==4181 && s.Selected?.Id==row.Id && s.Account==row.AccountId)
            await JewelReceiptAsync(stream,s,sale.State,sale.Cost!=null);
        return true;
    }
}
