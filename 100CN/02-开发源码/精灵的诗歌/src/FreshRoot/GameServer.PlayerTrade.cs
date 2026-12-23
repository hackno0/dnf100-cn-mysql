#nullable enable
using System;
using System.IO;
using System.Linq;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;

namespace FreshRoot;

public sealed partial class GameServer
{
    private sealed record PlayerTradeInvite(GameSession From,GameSession To,int FromActor,int ToActor,uint Token,long Deadline);
    private sealed class PlayerTrade(GameSession first,GameSession second)
    {
        internal readonly Guid Id=Guid.NewGuid();
        internal readonly GameSession[] Players=[first,second];
        internal readonly CharRow[] Before=[first.Selected!,second.Selected!];
        internal readonly long[] Gold=[0,0];
        internal readonly SortedDictionary<int,CharStore.TradeItem>[] Offers=[[],[]];
        internal readonly bool[] Locked=[false,false],Confirmed=[false,false];
        internal int Side(GameSession session)=>Players[0]==session?0:Players[1]==session?1:-1;
    }
    private readonly SemaphoreSlim _playerTradeGate=new(1,1);
    private readonly Dictionary<int,PlayerTrade> _playerTrades=[];
    private readonly Dictionary<int,PlayerTradeInvite> _playerTradeInvites=[];
    private bool PlayerTradeLocation(GameSession first,GameSession second)=>CurrentPlayer(first)&&CurrentPlayer(second)&&
        first.Account!=second.Account&&first.Phase=="Town"&&second.Phase=="Town"&&SharesTown(first,second);
    private bool PlayerTradeCurrent(PlayerTrade trade)=>PlayerTradeLocation(trade.Players[0],trade.Players[1])&&Enumerable.Range(0,2).All(side=>
        trade.Players[side].Selected?.Id==trade.Before[side].Id&&_store.FindCharacter(trade.Before[side].Id)==trade.Before[side]);
    private static byte[] TradeMovementFailure(byte[] body)=>[0,4,0,body.Length>0?body[0]:(byte)0,body.Length>11?body[11]:(byte)4,0,0,0,0];
    private async Task CancelPlayerTradeLockedAsync(PlayerTrade trade)
    {
        for(int side=0;side<2;side++)_playerTrades.Remove(trade.Before[side].Id);
        for(int side=0;side<2;side++) {
            var session=trade.Players[side];if(session.Stream==null||session.TransportFailed)continue;
            using var bytes=new MemoryStream();using var writer=new BinaryWriter(bytes);writer.Write((ushort)trade.Offers[side].Count);
            foreach(var item in trade.Offers[side].Values){writer.Write((ushort)item.TradeSlot);writer.Write((byte)0);writer.Write((short)item.Source);}
            await SendToSessionAsync(session,0,16,bytes.ToArray(),"player-trade-cancel16");
            if(_store.FindCharacter(trade.Before[side].Id) is {} current&&current.AccountId==session.Account)ApplyTicketRow(session,current);
            if(session.Stream!=null&&CurrentPlayer(session))await SendItemMain13Async(session.Stream,session);
        }
    }
    private async Task ClearPlayerTradeAsync(GameSession session)
    {
        await _playerTradeGate.WaitAsync();
        try {
            foreach(var key in _playerTradeInvites.Where(pair=>pair.Value.From==session||pair.Value.To==session).Select(pair=>pair.Key).ToArray())_playerTradeInvites.Remove(key);
            if(_playerTrades.Values.FirstOrDefault(trade=>trade.Players.Contains(session)) is {} active)await CancelPlayerTradeLockedAsync(active);
        }finally{_playerTradeGate.Release();}
    }
    private async Task<bool> TryPlayerTradeAsync(Stream stream,GameSession session,ushort opcode,byte[] body)
    {
        bool invite=opcode==10&&body.Length>=3&&body[2]==1,answer=opcode==11&&body.Length>=3&&body[2]==1;
        bool movement=opcode==19&&body.Length>=12&&(body[0]==4||body[11]==4),stateCommand=opcode==24;
        await _playerTradeGate.WaitAsync();
        try {
            foreach(var key in _playerTradeInvites.Where(pair=>pair.Value.Deadline<Environment.TickCount64).Select(pair=>pair.Key).ToArray())_playerTradeInvites.Remove(key);
            _playerTrades.TryGetValue(session.Selected?.Id??0,out var trade);
            async Task Reply(ushort op,byte[] packet)=>await SendAsync(stream,session,1,op,packet,"player-trade");
            if(invite) {
                if(body.Length<11||!NativeAuction.Padding(body,11)||!CurrentPlayer(session)||session.Selected is not {} origin||
                    !_online.TryGetValue(BitConverter.ToUInt16(body),out var target)||!PlayerTradeLocation(session,target)||trade!=null||
                    _playerTrades.ContainsKey(target.Selected!.Id)||_playerTradeInvites.Values.Any(value=>value.From==session||value.To==session||value.From==target||value.To==target)) {
                    await Reply(10,Packets.Fail(19));return true;
                }
                uint token=BitConverter.ToUInt32(body,3);_playerTradeInvites[target.Selected!.Id]=new(session,target,origin.Id,target.Selected.Id,token,Environment.TickCount64+30000);
                var notice=new byte[11];BitConverter.GetBytes((ushort)origin.Id).CopyTo(notice,0);notice[2]=1;BitConverter.GetBytes(token).CopyTo(notice,3);
                BitConverter.GetBytes((uint)DateTimeOffset.UtcNow.ToUnixTimeSeconds()).CopyTo(notice,7);
                await SendToSessionAsync(target,0,7,notice,"player-trade-invite7");await Reply(10,Packets.Ack());return true;
            }
            if(answer) {
                int id=session.Selected?.Id??0;
                if(body.Length<7||!CurrentPlayer(session)||!_playerTradeInvites.Remove(id,out var pending)||pending.To!=session||
                    pending.FromActor!=BitConverter.ToUInt16(body)||pending.ToActor!=id||pending.From.Selected?.Id!=pending.FromActor||
                    !PlayerTradeLocation(pending.From,session)||_playerTrades.ContainsKey(pending.FromActor)||_playerTrades.ContainsKey(id)) {
                    await Reply(11,[0,19,0,1]);return true;
                }
                if(body.Length>=9&&BitConverter.ToUInt16(body,7)==0x85&&body.AsSpan(9).IndexOfAnyExcept((byte)0)<0) {
                    await SendToSessionAsync(pending.From,0,16,[0,0],"player-trade-declined16");return true;
                }
                if(body.AsSpan(7).IndexOfAnyExcept((byte)0)>=0){await Reply(11,[0,19,0,1]);return true;}
                var opened=new PlayerTrade(pending.From,session);_playerTrades[pending.FromActor]=opened;_playerTrades[id]=opened;
                var accepted=new byte[12];BitConverter.GetBytes((ushort)id).CopyTo(accepted,0);accepted[2]=1;BitConverter.GetBytes(pending.Token).CopyTo(accepted,3);
                BitConverter.GetBytes((uint)DateTimeOffset.UtcNow.ToUnixTimeSeconds()).CopyTo(accepted,8);
                await SendToSessionAsync(pending.From,0,8,accepted,"player-trade-accepted8");
                await Reply(11,[1,(byte)pending.FromActor,(byte)(pending.FromActor>>8),1]);return true;
            }
            if(trade==null) {
                if(movement){await Reply(19,TradeMovementFailure(body));return true;}
                if(stateCommand){await Reply(24,Packets.Fail(1));return true;}
                return false;
            }
            if(!PlayerTradeCurrent(trade)) {
                await CancelPlayerTradeLockedAsync(trade);
                if(movement){await Reply(19,TradeMovementFailure(body));return true;}
                if(stateCommand){await Reply(24,Packets.Fail(1));return true;}
                return false;
            }
            int side=trade.Side(session);var other=trade.Players[1-side];
            if(movement) {
                if(!NativeAuction.Padding(body,28)||trade.Locked[side]){await Reply(19,TradeMovementFailure(body));return true;}
                byte from=body[0],to=body[11];int source=BitConverter.ToUInt16(body,1),destination=BitConverter.ToUInt16(body,12);
                long item=BitConverter.ToUInt32(body,3),amount=BitConverter.ToUInt32(body,7);byte[] notice;
                bool withdraw=from==4&&to==0;
                if(amount<=0||amount>int.MaxValue||!withdraw&&!(from==0&&to==4)){await Reply(19,TradeMovementFailure(body));return true;}
                if(source==0&&item==0) {
                    long total=trade.Gold[side]+(withdraw?-amount:amount);
                    if(destination!=0||BitConverter.ToUInt32(body,14)!=0||total<0||total>CharStore.GetGold(trade.Before[side])){await Reply(19,TradeMovementFailure(body));return true;}
                    trade.Gold[side]=total;notice=Packets.GoldWallet14((uint)total)[3..];destination=0;
                }else if(withdraw) {
                    if(!trade.Offers[side].TryGetValue(source,out var quote)||quote.Item!=item||amount>quote.Count){await Reply(19,TradeMovementFailure(body));return true;}
                    long left=quote.Count-amount;destination=quote.Source;
                    if(left==0){trade.Offers[side].Remove(source);notice=Packets.UpdateItem14(source,uint.MaxValue,0)[3..];}
                    else {trade.Offers[side][source]=quote with {Count=left};notice=TradeQuoteRow(trade.Before[side],source,quote.Source,item,left);}
                }else {
                    var existing=trade.Offers[side].Values.FirstOrDefault(quote=>quote.Source==source);
                    long total=(existing?.Count??0)+amount;
                    int slot=existing?.TradeSlot??Enumerable.Range(3,9).FirstOrDefault(position=>!trade.Offers[side].ContainsKey(position),-1);
                    if(slot<0||CharStore.PlanAuctionSource(trade.Before[side],source,item,total,0,out _,out _)==null){await Reply(19,TradeMovementFailure(body));return true;}
                    trade.Offers[side][slot]=new(slot,source,item,total);destination=slot;notice=TradeQuoteRow(trade.Before[side],slot,source,item,total);
                }
                var ack=new byte[11];ack[0]=1;ack[1]=from;BitConverter.GetBytes((ushort)source).CopyTo(ack,2);BitConverter.GetBytes((uint)amount).CopyTo(ack,4);
                ack[8]=to;BitConverter.GetBytes((ushort)destination).CopyTo(ack,9);await Reply(19,ack);await SendToSessionAsync(other,0,15,notice,"player-trade-offer15");return true;
            }
            if(stateCommand) {
                if(body.Length!=4||body.AsSpan(1).IndexOfAnyExcept((byte)0)>=0){await Reply(24,Packets.Fail(1));return true;}
                byte state=body[0];
                if(state is not (1 or 5)){await Reply(24,Packets.Ack());await CancelPlayerTradeLockedAsync(trade);return true;}
                if(state==5) {
                    bool changed=!trade.Locked[side];trade.Locked[side]=true;await Reply(24,Packets.Ack());
                    if(changed) {
                        await SendToSessionAsync(other,0,17,[(byte)session.Selected!.Id,(byte)(session.Selected.Id>>8),5],"player-trade-lock17");
                        if(trade.Locked.All(value=>value))foreach(var player in trade.Players)await SendToSessionAsync(player,0,642,[],"player-trade-register642");
                    }
                    return true;
                }
                if(!trade.Locked.All(value=>value)||trade.Confirmed[side]){await Reply(24,Packets.Fail(1));return true;}
                trade.Confirmed[side]=true;await Reply(24,Packets.Ack());
                foreach(var player in trade.Players)await SendToSessionAsync(player,0,17,[(byte)session.Selected!.Id,(byte)(session.Selected.Id>>8),1],"player-trade-confirm17");
                if(!trade.Confirmed.All(value=>value))return true;
                var saved=_store.CommitNativeTrade(trade.Id,trade.Before,trade.Gold,trade.Offers.Select(offers=>offers.Values.ToArray()).ToArray());
                if(saved==null){await CancelPlayerTradeLockedAsync(trade);return true;}
                for(int index=0;index<2;index++)_playerTrades.Remove(trade.Before[index].Id);
                for(int index=0;index<2;index++) {
                    var player=trade.Players[index];ApplyTicketRow(player,saved.Rows[index]);
                    using var bytes=new MemoryStream();using var writer=new BinaryWriter(bytes);writer.Write((ushort)saved.Received[index].Length);
                    foreach(var entry in saved.Received[index]){writer.Write((ushort)entry.TradeSlot);writer.Write((short)entry.Destination);}
                    await SendToSessionAsync(player,0,18,bytes.ToArray(),"player-trade-finish18");
                    if(player.Stream!=null)await SendItemMain13Async(player.Stream,player);
                }
                return true;
            }
            if(opcode is 3 or 4 or 7 or 15 or 16 or 19 or 36 or 38 or 42 or 43 or 64 or 95 or 183 or 334)await CancelPlayerTradeLockedAsync(trade);
            return false;
        }finally{_playerTradeGate.Release();}
    }
    private static byte[] TradeQuoteRow(CharRow owner,int tradeSlot,int source,long item,long count)
    {
        var row=Packets.UpdateItem14(source,item,count,CharStore.GetUnsealed(owner),CharStore.GetDurability(owner));
        Packets.ApplyCraftAttributes(row,3,source,CharStore.GetCraftState(owner),CharStore.GetChangeAbility(owner));
        BitConverter.GetBytes((ushort)tradeSlot).CopyTo(row,3);return row[3..];
    }
}
