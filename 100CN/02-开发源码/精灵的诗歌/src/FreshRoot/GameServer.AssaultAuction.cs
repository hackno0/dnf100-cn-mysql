#nullable enable annotations
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Runtime.CompilerServices;
using System.Threading.Tasks;

namespace FreshRoot;

public sealed partial class GameServer
{
    // CN100 client: N2069=419090, N2068=418ed0, N2067=4192a0,
    // C1901=41c7f0, result=418be0. The receiving session, character
    // and paid final, never a client-provided item, identify the lot.
    private sealed class SingleBid(int actor,int port,long entered,AssaultAuction.Lot[] lots)
    {
        internal readonly int Actor=actor;
        internal readonly int Port=port;
        internal readonly long Entered=entered;
        internal readonly AssaultAuction.Lot[] Lots=lots;
        internal int Index=-1;
        internal DateTimeOffset Until;
        internal bool Sold;
        internal bool Open => Index>=0 && Index<Lots.Length && !Sold && DateTimeOffset.UtcNow<Until;
    }
    private readonly ConditionalWeakTable<GameSession,SingleBid> _singleBids=new();

    private static SingleBid? CollectLots(GameSession s)
    {
        if (s.Selected is not {} row || s.SpecialRunMembers!=1 || !s.SettlementStarted ||
            s.DungeonEnteredAt==default || !CharStore.RaidCardSaved(row,s.DungeonEnteredAt,true))return null;
        int pool=s.SpecialRunKind switch
        {
            10 when s.Sirocco is {Finished:true,Admission.Paid:490018323} si &&
                si.CompletedAt(s.DungeonId) && si.Admission.Members.Length==1 => 0,
            8 when s.Ozma is {Finished:true,Admission.Paid:490021188,ChaosLevel: >=1 and <=3} oz &&
                oz.CompletedAt(s.DungeonId) && oz.Admission.Members.Length==1 => oz.ChaosLevel,
            _ => -1
        };
        if (pool<0)return null;
        var lots=AssaultAuction.Roll(pool,CharStore.PreyWeek(DateTimeOffset.UtcNow));
        return new(row.Id,s.GamePort,s.DungeonEnteredAt.UtcTicks,lots);
    }

    private bool AtAuction(GameSession s,SingleBid bid) =>
        CurrentPlayer(s) && s.Selected.Id==bid.Actor && s.GamePort==bid.Port && s.Phase=="Town" &&
        s.SpecialRunKind==0 && _singleBids.TryGetValue(s,out var active) && ReferenceEquals(active,bid);

    private async Task OpenAuctionAsync(GameSession s,SingleBid bid)
    {
        if (!CurrentPlayer(s) || s.Selected.Id!=bid.Actor || s.Phase!="Town")return;
        _singleBids.Remove(s);
        _singleBids.Add(s,bid);
        var roster=new List<byte>();
        Wire.PutU32(roster,1);Wire.PutU16(roster,(ushort)bid.Actor);roster.Add(1);
        await SendAsync(s.Stream,s,0,2069,roster.ToArray(),"raid-auction-eligible");
        var goods=new List<byte>();
        Wire.PutU32(goods,(uint)bid.Lots.Length);
        foreach(var lot in bid.Lots)
        {
            Wire.PutU32(goods,lot.Item);Wire.PutU32(goods,1);
            goods.Add(0);goods.Add(lot.Kind==1 ? (byte)1 : (byte)0);goods.Add(lot.Kind==2 ? (byte)1 : (byte)0);
        }
        await SendAsync(s.Stream,s,0,2068,goods.ToArray(),"raid-auction-list");
        await ActivityFeedbackAsync(s.Stream,s,$"攻坚竞拍 · 共{bid.Lots.Length}件，10秒后开始。单人出价即成交，不出价不扣款。");
        _log.Write($"DIAG raid-auction-open actor={bid.Actor} final={bid.Entered} lots={bid.Lots.Length}");
        _=AdvanceAuctionAsync(s,bid);
    }

    private static byte[] BidItem(uint item,int price)
    {
        var start=new List<byte>();
        Wire.PutU32(start,item);Wire.PutU32(start,item==0 ? 0u : 1u);Wire.PutI32(start,price);
        return start.ToArray();
    }

    // The timer never charges or delivers an item. Login, a character change,
    // leaving the channel, the next dungeon or a timeout voids unclaimed lots.
    private async Task AdvanceAuctionAsync(GameSession s,SingleBid bid)
    {
        try
        {
            for(int i=0;i<bid.Lots.Length;i++)
            {
                await Task.Delay(TimeSpan.FromSeconds(10));
                if(!AtAuction(s,bid))return;
                var lot=bid.Lots[i];
                lock(bid)
                {
                    bid.Index=i;
                    bid.Sold=false;
                    bid.Until=DateTimeOffset.UtcNow.AddSeconds(18);
                }
                await SendAsync(s.Stream,s,0,2067,BidItem(lot.Item,lot.Cost),"raid-auction-start");
                await ActivityFeedbackAsync(s.Stream,s,
                    $"竞拍 {i+1}/{bid.Lots.Length} · {lot.Text}×1，起拍{lot.Cost}金币。可在18秒内输入“竞拍 {lot.Cost}”。");
                _log.Write($"DIAG raid-auction-lot actor={bid.Actor} n={i} item={lot.Item} gold={lot.Cost} kind={lot.Kind}");
                await Task.Delay(TimeSpan.FromSeconds(18));
                if(!AtAuction(s,bid))return;
                bool sold;
                lock(bid){bid.Until=default;sold=bid.Sold;}
                if(!sold)
                {
                    await SendAsync(s.Stream,s,1,1901,BidResult(null,i,0,2),"raid-auction-passed");
                    await ActivityTextAsync(s.Stream,s,$"竞拍 · {lot.Text}无人出价，已流拍。");
                }
            }
            if(AtAuction(s,bid))
            {
                await SendAsync(s.Stream,s,0,2067,BidItem(0,0),"raid-auction-end");
                await ActivityTextAsync(s.Stream,s,"攻坚竞拍已结束。");
            }
        }
        catch(Exception ex){_log.Write($"DIAG raid-auction-stop actor={bid.Actor} reason={ex.GetType().Name}");}
        finally
        {
            lock(bid){bid.Until=default;bid.Index=bid.Lots.Length;}
        }
    }

    private static byte[] BidResult(CharRow? row,int index,int gold,byte result)
    {
        var data=new List<byte>{1};
        Wire.PutU16(data,(ushort)(row?.Id??0));
        PutDStr(data,row?.Name??"",31);
        data.Add((byte)index);
        Wire.PutI32(data,gold);Wire.PutI32(data,0);Wire.PutI32(data,gold);
        data.Add(result);
        return data.ToArray();
    }

    // Local equivalent for a raid lobby without the original matchmaking UI.
    // Both input routes require a real paid final and the current timed item.
    private bool LocalBid(GameSession s,byte[] body,out int price)
    {
        price=0;
        int at=7;
        if (body.Length<15 || body[0] is not (2 or 3) || !_singleBids.TryGetValue(s,out var bid) ||
            !AtAuction(s,bid) || !NativeSocialText.Read(body,ref at,24,out var text) || at!=body.Length ||
            !text.StartsWith("竞拍 ",StringComparison.Ordinal))return false;
        return int.TryParse(text.AsSpan(3),NumberStyles.None,CultureInfo.InvariantCulture,out price);
    }

    private async Task HandleBidAsync(Stream stream,GameSession s,byte[] body,int? local=null)
    {
        int price=local??(body.Length==5 && body[0] is 0 or 1 ? BitConverter.ToInt32(body,1) : 0);
        var before=s.Selected;
        CharRow? won=null;
        int index=-1;
        var lot=default(AssaultAuction.Lot);
        if (price is >0 and <=100000000 && _singleBids.TryGetValue(s,out var bid) && AtAuction(s,bid))
        {
            lock(bid)
            {
                if (bid.Open && AtAuction(s,bid))
                {
                    index=bid.Index;
                    lot=bid.Lots[index];
                    if (price>=lot.Cost && price<=CharStore.GetGold(before))
                    {
                        string key=$"raid-bid:{bid.Entered}:{index}";
                        var saved=_store.GrantDungeonLoot(before,key,[(lot.Item,1L)],goldCost:price);
                        if (saved!=null && saved!=before && CharStore.GetGold(saved)==CharStore.GetGold(before)-price)
                        {
                            bid.Sold=true;
                            ApplyTicketRow(s,saved);
                            won=saved;
                        }
                    }
                }
            }
        }
        if (won==null)
        {
            if(local==null)await SendAsync(stream,s,1,1901,Packets.Fail(20),"raid-auction-denied");
            if(CurrentPlayer(s))await ActivityTextAsync(stream,s,index<0
                ? "竞拍 · 当前没有可出价的拍品，未扣金币。"
                : $"竞拍 · 未扣金币，请检查起拍价{lot.Cost}、金币余额和背包空间。");
            return;
        }
        await SendAsync(stream,s,1,1901,BidResult(won,index,price,1),"raid-auction-won");
        await SendQuestInventoryChangesAsync(stream,s,before,won);
        await SendAsync(stream,s,0,14,Packets.GoldWallet14((uint)CharStore.GetGold(won)),"raid-auction-wallet");
        await ActivityFeedbackAsync(stream,s,$"竞拍成交 · {lot.Text}×1已入包，扣除{price}金币。");
        _log.Write($"DIAG raid-auction-win actor={won.Id} n={index} item={lot.Item} price={price}");
    }
}

