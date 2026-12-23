#nullable enable
using System;
using System.IO;
using System.Collections.Generic;
using System.Linq;

namespace FreshRoot;

public sealed partial class CharStore
{
    internal sealed record AuctionEdit(CharRow Before, CharRow After)
    {
        // In-memory only. The pending file records the change key, never a session.
        [System.Text.Json.Serialization.JsonIgnore]
        internal GameSession? TraceClear { get; init; }
        // The renewal window's final tier is the only weekly claim that
        // advances S8. Its claim mask and letter share this pending change.
        internal bool WeeklyFinal { get; init; }
        internal (FestivalMaterials Before,FestivalMaterials After)? FestivalCost { get; init; }
        // Explicit server-side credit, separate from every debit. Only the
        // four original May currencies can be credited by this receipt.
        internal (long Item,int Amount)? FestivalGrant { get; init; }
    }

    // Prepare the gold, points and the exact inventory change against one character revision.
    internal static AuctionEdit? AuctionWallet(CharRow row,long gold,long cera,string? inventory=null)
    {
        int oldGold=GetGold(row),oldCera=GetCera(row);
        if(gold < -(long)oldGold || gold > int.MaxValue-(long)oldGold ||
           cera < -(long)oldCera || cera > int.MaxValue-(long)oldCera)return null;
        string state=inventory??row.StateJson;
        if(gold!=0)state=WithGold(state,(int)(oldGold+gold));
        if(cera!=0)state=WithCera(state,(int)(oldCera+cera));
        var after=row with {StateJson=state};
        return GetGold(after)==oldGold+gold && GetCera(after)==oldCera+cera
            ? new AuctionEdit(row,after) : null;
    }

    internal static AuctionEdit? PlanListing(CharRow row,long item,long count,long fee)
    {
        if(item<=0 || count is <=0 or >int.MaxValue || fee is <=0 or >int.MaxValue ||
           GetGold(row)<fee || DailyShopItem(item) || VoucherDays(item)>0 || SpecialWeekly(item) || MondayCashItem(item) || MonthlyCashItem(item) || PcRoomRental.IsRental(item) || PrivilegeRentals.Contains(item))return null;
        string? state=PrepareListingRemoval(row,item,count,out _);
        return state==null?null:AuctionWallet(row,-fee,0,state);
    }

    internal static AuctionEdit[]? ConsignmentExchange(CharRow buyer,CharRow seller,
        int direction,long gold,long points)
    {
        if(direction is not (0 or 1) || buyer.Id==seller.Id ||
           gold is <=0 or >int.MaxValue || points is <=0 or >int.MaxValue)return null;
        // The seller's side was reserved at registration. Credit both parties here once.
        var pay=direction==0 ? AuctionWallet(buyer,gold,-points) : AuctionWallet(buyer,-gold,points);
        var receive=direction==0 ? AuctionWallet(seller,0,points) : AuctionWallet(seller,gold,0);
        return pay==null || receive==null ? null : [pay,receive];
    }

    internal static CharRow? PlanAuctionReturn(CharRow row,long item,long count)
    {
        if(JadeInventory.IsJade(item) || JadeInventory.IsCompass(item) ||
           MedalDaphne.Dedicated(item) || AdventureRules.Currency(item)!=TeamCurrency.None)return null;
        var inv=GetInventory(row);
        if(!PlaceInBag(row,inv,item,count,out _,quickFirst:CategoryRange(item).Start==65))return null;
        string? state=WriteReceivedItems(row,row.StateJson,inv);
        return state==null?null:row with {StateJson=state};
    }

    // The auction lock serializes these writes. Keep one receipt in the same flushed
    // file as the affected characters, including when a character is later deleted.
    internal bool HasAuctionReceipt(Guid key)
    {
        lock(_gate)return key!=Guid.Empty && _file.LatestAuctionChange==key;
    }

    internal bool CommitAuctionEdits(Guid key,params AuctionEdit[] edits)
    {
        if(key==Guid.Empty || PostgresUp ||
           edits.Select(e=>e.Before.Id).Distinct().Count()!=edits.Length)return false;
        lock(_gate)
        {
            if(_file.LatestAuctionChange==key)return false;
            var next=_file.StageRoster();
            if (edits.Any(e=>e.WeeklyFinal))
            {
                if (edits.Length!=1 || edits[0].Before!=edits[0].After ||
                    edits[0].FestivalCost.HasValue || !ActivitySwitches.Enabled(2615)) return false;
                if (ActivitySwitches.Enabled(2520))
                {
                    var account=edits[0].Before.AccountId;
                    var current=_file.BattlePass.GetValueOrDefault(account);
                    var pass=current==null ? new BattlePassState {AccountId=account} : CopyPass(current);
                    if (pass.AccountId==account && pass.Revision<long.MaxValue &&
                        GameServer.ApplyCommittedPassFact(pass,68,1,-1))
                    {
                        pass.Revision++;
                        next.BattlePass=new(_file.BattlePass){[account]=pass};
                    }
                }
            }
            if (edits.Any(e=>e.FestivalCost.HasValue))
                next.AdventureAccounts=new(_file.AdventureAccounts);
            foreach(var edit in edits)
            {
                if (edit.FestivalGrant.HasValue && !edit.FestivalCost.HasValue) return false;
                int index=next.Characters.FindIndex(c=>c.Id==edit.Before.Id);
                if(index<0 || next.Characters[index]!=edit.Before ||
                   (edit.After with { StateJson=edit.Before.StateJson })!=edit.Before)return false;
                if (edit.FestivalCost is {} cost)
                {
                    string account=edit.Before.AccountId;
                    var data=next.AdventureAccounts.GetValueOrDefault(account) ?? new AdventureAccount();
                    if (data.Materials.Festival!=cost.Before) return false;
                    var debited=cost.After;
                    if (edit.FestivalGrant is {} grant)
                    {
                        if (grant.Amount<=0 || (grant.Item is not (490026238 or 490026239 or 490026290 or 490026303 or NeoDimensionCN.Fragment) &&
                    !(grant.Amount==1 && DestinyRelics.Token(grant.Item))) ||
                            !cost.After.Change(grant.Item,-grant.Amount,out debited)) return false;
                    }
                    if (cost.Before!=debited ? !FestivalMaterials.IsSpend(cost.Before,debited)
                        : !edit.FestivalGrant.HasValue) return false;
                    next.AdventureAccounts[account]=data with {
                        Materials=data.Materials with { Festival=cost.After }
                    };
                }
                if (edit.TraceClear is {} session)
                {
                    if (edits.Length!=1 || edit.WeeklyFinal || edit.FestivalCost.HasValue ||
                        session.Selected!=edit.Before || session.Account!=edit.Before.AccountId ||
                        !session.SettlementStarted || session.SettlementPublished ||
                        session.DungeonId!=DarkDimensionCN.Trace ||
                        session.DarkRun is not { Floor:0 } run || !run.Won(session)) return false;
                    // Join the trace reward and the challenge ledger under LatestAuctionChange.
                    // Neither the live roster nor the previous ledger changes on a failed save.
                    run.ChallengeNotice=null;
                    string owner=edit.Before.AccountId;
                    var data=AdventureData(owner);
                    var updated=PlanAdventureDungeon(session,edit.Before,data);
                    if (!ReferenceEquals(data,updated))
                        next.AdventureAccounts=new(_file.AdventureAccounts) {
                            [owner]=WithAccountChallenges(_file.AdventureAccounts.GetValueOrDefault(owner),updated)
                        };
                }
                next.Characters[index]=edit.After;
            }
            next.LatestAuctionChange=key;
            try { SaveFile(next); return true; }
            catch(Exception) { return false; }
        }
    }
}

public sealed partial class GameServer
{
    // Store only the proposed difference. None of its listings, refunds or letters
    // are visible until the character file records the matching transaction.
    private sealed class AuctionChange
    {
        public Guid Key { get; set; }
        public ulong Replaces { get; set; }
        public HashSet<ulong> Closed { get; set; } = new();
        public AuctionState Added { get; set; } = new();
    }

    private static AuctionChange BeginAuctionChange(AuctionState st,ulong replaces=0) => new()
    {
        Key=Guid.NewGuid(), Replaces=replaces,
        Added=new AuctionState { NextId=st.NextId, BotGoldPool=st.BotGoldPool }
    };

    private static void ApplyAuctionChange(AuctionState st,AuctionChange change)
    {
        var delta=change.Added;
        if(change.Closed.Count!=0)
        {
            st.Listings.RemoveAll(l=>change.Closed.Contains(l.Id));
            st.Bids.RemoveAll(b=>change.Closed.Contains(b.ListingId));
        }
        if(change.Replaces!=0)
        {
            st.Listings.RemoveAll(l=>l.Id==change.Replaces);
            if(delta.Bids.Count==0)st.Bids.RemoveAll(b=>b.ListingId==change.Replaces);
            else foreach(var bid in st.Bids.Where(b=>b.ListingId==change.Replaces))bid.Refunded=true;
        }
        st.NextId=delta.NextId;
        st.BotGoldPool=delta.BotGoldPool;
        st.Listings.AddRange(delta.Listings);
        st.Mails.AddRange(delta.Mails);
        foreach (var entry in delta.Festivals) st.Festivals[entry.Key] = entry.Value;
        st.Bids.AddRange(delta.Bids);
        st.History.AddRange(delta.History);
        if(st.History.Count>2000)st.History.RemoveRange(0,st.History.Count-2000);
    }

    private static void RecoverAuctionChange(AuctionState st,CharStore store)
    {
        if(st.Pending==null)return;
        var change=st.Pending;
        if(change.Key==Guid.Empty || change.Closed==null || change.Added==null || change.Added.Pending!=null ||
           change.Added.NextId<st.NextId || change.Added.Listings==null || change.Added.History==null ||
           change.Added.Bids==null || change.Added.Mails==null)
            throw new InvalidDataException("拍卖结算记录不完整，保留原文件。");
        if(store.HasAuctionReceipt(change.Key))ApplyAuctionChange(st,change);
        st.Pending=null;
    }


    private sealed record AuctionTrade(AuctionChange Change,CharStore.AuctionEdit Payment,bool Bought);

    // Both C185 (bid or whole-stack buyout) and C334 (quoted quantity) draw
    // from the same listing. Only C185 may settle an outstanding bid.
    private static AuctionTrade? PlanAuctionTrade(AuctionState st,AuctionListing listing,
        CharRow buyer,long count,uint price,bool bidRequest,long now)
    {
        if(listing.Id==0 || listing.IsConsignment || listing.ItemId<=0 || listing.ExpiresAt<=now ||
           (!listing.IsBot && (listing.SellerCharId==buyer.Id||listing.SellerAccount==buyer.AccountId)) ||
           count is <=0 or >int.MaxValue || count>listing.Count || price==0 ||
           (listing.TotalPrice>0 && listing.UnitPrice==0) || (!bidRequest && listing.TotalPrice==0) ||
           (bidRequest && count!=listing.Count) || (listing.TopBidPrice==0)!=(listing.TopBidderCharId==0) ||
           (listing.TopBidderCharId==buyer.Id && listing.TopBidderAccount!=buyer.AccountId))
            return null;
        long total=count==listing.Count?listing.TotalPrice:(long)listing.TotalPrice/listing.Count*count;
        if(bidRequest)
        {
            if(listing.TotalPrice>0 && listing.TopBidPrice>=total || price<(listing.StartingPrice==0?listing.UnitPrice:listing.StartingPrice))return null;
        }
        else if(total!=price || listing.TopBidPrice!=0)return null;
        bool purchase=listing.TotalPrice>0 && (!bidRequest || price>=listing.TotalPrice);
        if(!purchase && (listing.IsBot || (listing.TopBidPrice!=0 &&
            (long)price < listing.TopBidPrice+ (long)AuctionBotMinBidStep)))return null;
        long held=listing.TopBidderCharId==buyer.Id ? listing.TopBidPrice : 0;
        long debit=(purchase?total:price)-held;
        if(debit<=0 || (purchase?total:price)>int.MaxValue)return null;
        var edit=CharStore.AuctionWallet(buyer,-debit,0);
        if(edit==null)return null;

        var change=BeginAuctionChange(st,listing.Id);
        var draft=change.Added;
        if(listing.TopBidderCharId!=0 && listing.TopBidderCharId!=buyer.Id)
            QueueAuctionMail(draft,listing.TopBidderCharId,listing.TopBidderAccount,"拍卖行",
                purchase?"出价已退回":"出价被超过",$"挂单 {listing.Id} 的托管出价已退至本邮件。",
                listing.TopBidPrice,0,null);
        if(!purchase)
        {
            var updated=listing.Copy();
            updated.TopBidPrice=price;
            updated.TopBidderCharId=buyer.Id;
            updated.TopBidderAccount=buyer.AccountId;
            draft.Listings.Add(updated);
            draft.Bids.Add(new AuctionBid{Id=draft.NextId++,ListingId=listing.Id,
                BidderCharId=buyer.Id,BidderAccount=buyer.AccountId,Price=price,At=now});
            AddAuctionHistory(draft,buyer.Id,"bid",listing.ItemId,1,price,0,$"listing={listing.Id}");
            return new(change,edit,false);
        }

        byte[]? raw=listing.RawItem;
        if(JadeInventory.IsJade(listing.ItemId))
        {
            if(count!=1 || listing.Count!=1)return null;
            try { raw=JadeInventory.Validate(listing.ItemId,raw??JadeInventory.Create(listing.ItemId)); }
            catch(InvalidDataException){ return null; }
        }
        long proceeds=total*(1000-AuctionDealFeePermille)/1000,fee=total-proceeds;
        if(listing.IsBot)
        {
            if(draft.BotGoldPool>long.MaxValue-proceeds)return null;
            draft.BotGoldPool+=proceeds;
        }
        else
        {
            QueueAuctionMail(draft,listing.SellerCharId,listing.SellerAccount,"拍卖行","你的物品已售出",
                $"你在拍卖行上架的物品 {listing.ItemId}×{count} 已售出，成交价 {total} 金币，扣除 5% 手续费 {fee} 金币，实得 {proceeds} 金币。",
                proceeds,0,null);
            AddAuctionHistory(draft,listing.SellerCharId,"sell",listing.ItemId,count,proceeds,0,$"listing={listing.Id} fee={fee}");
        }
        var bought=QueueAuctionMail(draft,buyer.Id,buyer.AccountId,"拍卖行","你买到了物品",
            $"你在拍卖行以 {total} 金币买到了物品 {listing.ItemId}×{count}（单价 {listing.UnitPrice} 金币）。请到邮箱领取。",
            0,0,[(listing.ItemId,count)],raw);
        if(bought.Items.Count==1)bought.Items[0].Transfer=listing.Transfer;
        AddAuctionHistory(draft,buyer.Id,"buy",listing.ItemId,count,total,0,$"listing={listing.Id}");
        if(count<listing.Count)
        {
            var remainder=listing.Copy();
            remainder.Count-=count;
            remainder.TotalPrice=checked((uint)(listing.TotalPrice-total));
            remainder.UnitPrice=checked((uint)(remainder.TotalPrice/remainder.Count));
            remainder.StartingPrice=(uint)Math.Min(remainder.TotalPrice,Math.Max(1,
                listing.StartingPrice-(long)listing.StartingPrice/listing.Count*count));
            draft.Listings.Add(remainder);
        }
        return new(change,edit,true);
    }


    private sealed record AuctionClose(AuctionChange Change,CharStore.AuctionEdit[] Returns);

    // All expiring player lots share a single staged set of bag changes. Reuse the
    // staged bag on the seller's next lot so multiple returns cannot overwrite one another.
    private static AuctionClose? PlanAuctionClose(AuctionState st,AuctionListing[] lots,bool cancel,
        long now,Func<int,CharRow?> lookup)
    {
        if(lots.Length==0 || cancel && lots.Length!=1)return null;
        var change=BeginAuctionChange(st);
        var draft=change.Added;
        var rows=new Dictionary<int,CharStore.AuctionEdit>();
        foreach(var lot in lots)
        {
            if(lot.Id==0 || (cancel ? lot.IsBot || lot.ExpiresAt<=now : lot.ExpiresAt>now) ||
               !change.Closed.Add(lot.Id) || lot.Count is <=0 or >int.MaxValue ||
               (lot.TopBidPrice==0)!=(lot.TopBidderCharId==0))return null;
            string description=cancel?"已取消":"已到期";
            string kind=cancel?"refund":"expire";
            if(lot.IsConsignment)
            {
                if(lot.IsBot || lot.ConsignDir is not (0 or 1) || lot.TopBidderCharId!=0 ||
                   lot.GoldAmount<=0 || lot.CeraAmount<=0)return null;
                bool gold=lot.ConsignDir==0;
                string amount=gold?$"{lot.GoldAmount} 金币":$"{lot.CeraAmount} 点券";
                QueueAuctionMail(draft,lot.SellerCharId,lot.SellerAccount,"金币寄售行","寄售"+description,
                    $"寄售单{description}，{amount}已退回邮箱。挂单费不退。",
                    gold?lot.GoldAmount:0,gold?0:lot.CeraAmount,null);
                AddAuctionHistory(draft,lot.SellerCharId,kind,0,1,lot.GoldAmount,lot.CeraAmount,$"consign {lot.Id}");
                continue;
            }
            if(lot.ItemId<=0)return null;
            if(!cancel && lot.TopBidderCharId!=0)
            {
                long proceeds=(long)lot.TopBidPrice*(1000-AuctionDealFeePermille)/1000,fee=lot.TopBidPrice-proceeds;
                var winner=QueueAuctionMail(draft,lot.TopBidderCharId,lot.TopBidderAccount,"拍卖行","你拍到了物品",
                    $"竞拍成交，物品 {lot.ItemId}×{lot.Count} 已放入邮件附件。",0,0,[(lot.ItemId,lot.Count)],lot.RawItem);
                if(winner.Items.Count==1)winner.Items[0].Transfer=lot.Transfer;
                if(lot.IsBot)draft.BotGoldPool=checked(draft.BotGoldPool+proceeds);
                else
                {
                    QueueAuctionMail(draft,lot.SellerCharId,lot.SellerAccount,"拍卖行","你的物品已拍出",
                        $"竞拍成交 {lot.TopBidPrice} 金币，手续费 {fee}，实得 {proceeds} 金币。",proceeds,0,null);
                    AddAuctionHistory(draft,lot.SellerCharId,"sell",lot.ItemId,lot.Count,proceeds,0,$"bid-win listing={lot.Id}");
                }
                AddAuctionHistory(draft,lot.TopBidderCharId,"buy",lot.ItemId,lot.Count,lot.TopBidPrice,0,$"bid-win listing={lot.Id}");
                continue;
            }
            if(lot.IsBot)continue;
            var prior=rows.GetValueOrDefault(lot.SellerCharId);
            var seller=prior?.After??lookup(lot.SellerCharId);
            bool returned=false;
            if(seller?.AccountId==lot.SellerAccount && seller!=null)
            {
                var after=CharStore.PlanAuctionDetailedReturn(seller,lot.ItemId,lot.Count,lot.Transfer);
                if(after!=null)
                {
                    rows[lot.SellerCharId]=new(prior?.Before??seller,after);
                    returned=true;
                }
            }
            var returnedMail=QueueAuctionMail(draft,lot.SellerCharId,lot.SellerAccount,"拍卖行","挂单"+description,
                $"挂单{description}，物品 {lot.ItemId}×{lot.Count} 已退回{(returned?"背包":"邮箱，请在邮箱领取")}。",
                0,0,returned?null:[(lot.ItemId,lot.Count)],lot.RawItem);
            returnedMail.Claimed=returned;
            if(returnedMail.Items.Count==1)returnedMail.Items[0].Transfer=lot.Transfer;
            if(lot.TopBidderCharId!=0)
                QueueAuctionMail(draft,lot.TopBidderCharId,lot.TopBidderAccount,"拍卖行","出价已退回",
                    $"挂单 {lot.Id} 被卖家取消，你的出价 {lot.TopBidPrice} 金币已退回。",lot.TopBidPrice,0,null);
            AddAuctionHistory(draft,lot.SellerCharId,kind,lot.ItemId,lot.Count,0,0,$"listing={lot.Id}");
        }
        return new(change,rows.Values.ToArray());
    }

    // Called under _auctionLock. A failure to flatten the last write is safe.
    // The prepared file plus the matching roster receipt recovers it once at load.
    private bool CommitAuctionChange(AuctionState st,AuctionChange change,params CharStore.AuctionEdit[] edits)
    {
        if(st.Pending!=null || change.Added.NextId<st.NextId ||
           (change.Replaces!=0 && st.Listings.Count(l=>l.Id==change.Replaces)!=1))return false;
        if(change.Closed.Count!=0 &&
           st.Listings.Count(l=>change.Closed.Contains(l.Id))!=change.Closed.Count)return false;
        if(edits.Length==0)
        {
            var next=st.StageMarket(false);
            ApplyAuctionChange(next,change);
            if(!SaveAuctionState(next))return false;
            st.PublishMarket(next);
            return true;
        }
        st.Pending=change;
        try { if(!SaveAuctionState(st))return false; }
        finally { st.Pending=null; }
        bool saved=_store.CommitAuctionEdits(change.Key,edits);
        if(saved)ApplyAuctionChange(st,change);
        if(!SaveAuctionState(st))_log.Write($"DIAG auction-commit pending key={change.Key} paid={saved}");
        return saved;
    }
}
