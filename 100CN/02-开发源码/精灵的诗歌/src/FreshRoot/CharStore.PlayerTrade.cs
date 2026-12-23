#nullable enable
using System;
using System.IO;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace FreshRoot;

public sealed partial class CharStore
{
    internal sealed record TradeItem(int TradeSlot,int Source,long Item,long Count);
    internal sealed record TradeCommit(CharRow[] Rows,(int TradeSlot,int Destination)[][] Received);
    internal TradeCommit? CommitNativeTrade(Guid operation,CharRow[] expected,long[] gold,TradeItem[][] offers)
    {
        if(operation==Guid.Empty||expected.Length!=2||gold.Length!=2||offers.Length!=2||expected[0].Id==expected[1].Id||
            expected[0].AccountId==expected[1].AccountId||gold.Any(value=>value is <0 or >int.MaxValue)||
            offers.Any(side=>side.Length>9||side.Select(item=>item.Source).Distinct().Count()!=side.Length||side.Select(item=>item.TradeSlot).Distinct().Count()!=side.Length))return null;
        lock(_gate) {
            var indexes=expected.Select(row=>_file.Characters.FindIndex(current=>current.Id==row.Id&&current.AccountId==row.AccountId&&current==row)).ToArray();
            if(indexes.Any(index=>index<0))return null;
            var rows=(CharRow[])expected.Clone();
            var transfers=new List<(TradeItem Item,TransferDetails? Details)>[]{[],[]};
            for(int side=0;side<2;side++) {
                if(GetGold(rows[side])<gold[side]||GetGold(rows[side])-gold[side]+gold[1-side]>int.MaxValue)return null;
                foreach(var item in offers[side]) {
                    if(item.TradeSlot is <3 or >11||PlanAuctionSource(rows[side],item.Source,item.Item,item.Count,0,out _,out var details) is not {} removed)return null;
                    rows[side]=removed.After;transfers[side].Add((item,details));
                }
            }
            var received=new List<(int TradeSlot,int Destination)>[]{[],[]};
            for(int side=0;side<2;side++) {
                foreach(var (item,details) in transfers[1-side]) {
                    var bag=GetInventory(rows[side]);bool gear=CategoryRange(item.Item).Start==9;
                    if(!PlaceInBag(rows[side],bag,item.Item,item.Count,out var gain,gear:gear)||WriteReceivedItems(rows[side],rows[side].StateJson,bag) is not {} state)return null;
                    if(details!=null&&(state=ApplyTransferDetails(state,gain.Slot,item.Item,details))==null)return null;
                    rows[side]=rows[side] with {StateJson=state};received[side].Add((item.TradeSlot,gain.Slot));
                }
                long balance=GetGold(expected[side])-gold[side]+gold[1-side];
                var root=JsonNode.Parse(WithGold(rows[side].StateJson,(int)balance))!.AsObject();
                root["last_player_trade"]=operation.ToString("N");
                rows[side]=WithGmSnapshot(expected[side],rows[side] with {StateJson=root.ToJsonString()});
                if(GetGold(rows[side])!=balance)return null;
            }
            var next=_file.StageRoster();for(int side=0;side<2;side++)next.Characters[indexes[side]]=rows[side];
            try{SaveFile(next);return new(rows,received.Select(side=>side.ToArray()).ToArray());}
            catch(Exception error)when(error is MySqlConnector.MySqlException or IOException or InvalidOperationException) {
                _log.Write("native-player-trade-rejected type="+error.GetType().Name);return null;
            }
        }
    }
}
