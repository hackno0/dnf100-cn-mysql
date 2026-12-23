#nullable enable
using System;
using System.IO;
using System.Linq;
using System.Collections.Generic;
using System.Threading.Tasks;

namespace FreshRoot;

public sealed partial class GameServer
{
    private async Task<bool> TryNativeAuctionAsync(Stream stream,GameSession actor,ushort opcode,byte[] body)
    {
        if(opcode is not (>=182 and <=190 or 334)||!AuctionServicesEnabled)return false;
        async Task Reply(byte[] packet)=>await SendAsync(stream,actor,1,opcode==187?(ushort)186:opcode,packet,"native-auction");
        async Task Reject()=>await Reply(opcode is 183 or 184 or 185 or 334?NativeAuction.Mutation(opcode,false):Packets.Fail(210));
        if(!CurrentPlayer(actor)||actor.Selected is not {} before||actor.Phase!="Town") {await Reject();return true;}
        var state=await EnsureAuctionStateAsync();
        if(opcode==182) {
            if(body.Length<5||body[0]!=0||!NativeAuction.Padding(body,5)||BitConverter.ToUInt32(body,1)==0){await Reject();return true;}
            uint item=BitConverter.ToUInt32(body,1),price;
            await _auctionLock.WaitAsync();try{price=AverageUnitPrice(state,item);}finally{_auctionLock.Release();}
            if(price==0)price=(uint)Math.Max(1,EquipmentMetadata.Price(item));
            await Reply(NativeAuction.Average(price));return true;
        }
        if(opcode is 186 or 187 or 188) {
            if(NativeAuction.ReadQuery(opcode,body) is not {} query){await Reject();return true;}
            await _auctionLock.WaitAsync();
            try {
                long now=AuctionNow();
                var all=state.Listings.Where(listing=>!listing.IsConsignment&&listing.ExpiresAt>now&&
                    (!query.Own||listing.SellerCharId==before.Id&&listing.SellerAccount==before.AccountId)&&
                    (query.Items.Length==0||query.Items.Contains((int)listing.ItemId))).OrderBy(listing=>listing.UnitPrice).ThenBy(listing=>listing.Id).ToArray();
                var rows=all.Skip(query.Offset).Take(query.Own?255:10).ToArray();
                using var result=new MemoryStream();using var writer=new BinaryWriter(result);
                writer.Write((byte)1);
                if(query.Own){writer.Write((ushort)0);writer.Write((byte)rows.Length);}
                else {writer.Write((byte)0);writer.Write(all.Length);writer.Write((ushort)rows.Length);}
                foreach(var listing in rows)writer.Write(NativeAuction.Row(NativeAuction.Key(listing.Id,listing.ExpiresAt),listing.ItemId,listing.Count,
                    listing.StartingPrice==0?listing.UnitPrice:listing.StartingPrice,listing.TotalPrice==0?uint.MaxValue:listing.TotalPrice,listing.TopBidPrice,listing.RawItem,query.Own));
                await Reply(result.ToArray());actor.AuctionSearchRequest=(byte[])body.Clone();actor.AuctionSearchOpcode=opcode;
            }finally{_auctionLock.Release();}
            return true;
        }
        if(opcode==183) {
            var request=NativeAuction.ReadRegistration(body);
            if(request==null||request.Slot<3||request.Item<=0||request.Quantity<=0||request.Starting is 0 or < -1||
                (request.Buyout==-1 ? request.Unit!=-1 || request.Starting<=0 : request.Buyout<=0 || request.Unit<=0 || request.Unit!=request.Buyout/request.Quantity || request.Starting>request.Buyout)||
                request.Hours is not (6 or 12 or 24 or 48)||_cfg.Market.RegistrationDeposit<0){await Reject();return true;}
            CharStore.AuctionEdit? edit=null;
            await _auctionLock.WaitAsync();
            try {
                var current=_store.FindCharacter(before.Id);
                if(!CurrentPlayer(actor)||current!=actor.Selected||state.Listings.Count(listing=>listing.SellerAccount==before.AccountId&&listing.ExpiresAt>AuctionNow())>=_cfg.Market.MaximumListings||
                    state.NextId>uint.MaxValue){await Reject();return true;}
                edit=CharStore.PlanAuctionSource(current!,request.Slot,request.Item,request.Quantity,_cfg.Market.RegistrationDeposit,out var raw,out var transfer);
                if(edit==null){await Reject();return true;}
                var change=BeginAuctionChange(state);long now=AuctionNow();
                change.Added.Listings.Add(new AuctionListing{Id=change.Added.NextId++,SellerAccount=before.AccountId,SellerCharId=before.Id,SellerName=before.Name,
                    ItemId=request.Item,Count=request.Quantity,UnitPrice=(uint)Math.Max(0,request.Unit),TotalPrice=(uint)Math.Max(0,request.Buyout),
                    StartingPrice=(uint)(request.Starting<0?request.Buyout:request.Starting),ListedAt=now,ExpiresAt=now+request.Hours*3600,
                    RawItem=raw,Transfer=transfer,SourceSlot=request.Slot,Deposit=(uint)_cfg.Market.RegistrationDeposit,
                    Level=EquipmentMetadata.Level(request.Item),Rarity=EquipmentMetadata.Rarity(request.Item)});
                if(!CommitAuctionChange(state,change,edit)){await Reject();return true;}
            }finally{_auctionLock.Release();}
            RefreshAuctionSelected(actor,edit.After);await Reply(NativeAuction.Mutation(opcode,true));await SendItemMain13Async(stream,actor);return true;
        }
        if(opcode==184) {
            if(!NativeAuction.Padding(body,9)||body[0]!=0){await Reject();return true;}
            ulong key=BitConverter.ToUInt64(body,1);AuctionClose? closed;
            await _auctionLock.WaitAsync();
            try {
                var listing=state.Listings.FirstOrDefault(row=>!row.IsConsignment&&NativeAuction.Key(row.Id,row.ExpiresAt)==key&&row.SellerCharId==before.Id&&row.SellerAccount==before.AccountId);
                closed=listing==null?null:PlanAuctionClose(state,[listing],true,AuctionNow(),_store.FindCharacter);
                if(closed==null||!CommitAuctionChange(state,closed.Change,closed.Returns)){await Reject();return true;}
                foreach(var edit in closed.Returns)RefreshAuctionOnline(edit.After.Id,edit.After);
            }finally{_auctionLock.Release();}
            await Reply(NativeAuction.Mutation(opcode,true));await SendItemMain13Async(stream,actor);
            foreach(var target in closed.Change.Added.Mails.Select(mail=>mail.ToCharId).Distinct())await AlarmMailboxAsync(target);
            return true;
        }
        if(opcode is 185 or 334) {
            int size=opcode==185?17:20;
            if(!NativeAuction.Padding(body,size)||opcode==185&&body[0]!=0){await Reject();return true;}
            uint amount=BitConverter.ToUInt32(body,opcode==185?1:0);uint count=opcode==334?BitConverter.ToUInt32(body,4):0;
            ulong key=BitConverter.ToUInt64(body,opcode==185?5:8);uint template=BitConverter.ToUInt32(body,opcode==185?13:16);
            if(amount is 0 or >int.MaxValue||opcode==334&&count==0){await Reject();return true;}
            AuctionTrade? trade;
            await _auctionLock.WaitAsync();
            try {
                var listing=state.Listings.FirstOrDefault(row=>!row.IsConsignment&&NativeAuction.Key(row.Id,row.ExpiresAt)==key&&row.ItemId==template);
                var current=_store.FindCharacter(before.Id);
                trade=listing!=null&&current!=null&&current.AccountId==before.AccountId&&CurrentPlayer(actor)
                    ?PlanAuctionTrade(state,listing,current,opcode==185?listing.Count:count,amount,opcode==185,AuctionNow()):null;
                if(trade==null||!CommitAuctionChange(state,trade.Change,trade.Payment)){await Reject();return true;}
            }finally{_auctionLock.Release();}
            RefreshAuctionSelected(actor,trade.Payment.After);await Reply(NativeAuction.Mutation(opcode,true));await SendItemMain13Async(stream,actor);
            foreach(var target in trade.Change.Added.Mails.Select(mail=>mail.ToCharId).Distinct())await AlarmMailboxAsync(target);
            return true;
        }
        // Query callbacks without a confirmed listing format receive a real
        // unavailable result and cannot enter the obsolete inferred writers.
        await Reject();return true;
    }
}
