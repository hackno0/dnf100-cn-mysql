#nullable enable
using System;
using System.IO;
using System.Collections.Generic;
using System.Text;
using System.Linq;
using System.Threading.Tasks;

namespace FreshRoot;

public sealed partial class GameServer
{
    private static string TowerItem(int item) => item switch
    {
        10307460 => "平凡的卡片册",
        10307439 => "卡片合成器 [高级]",
        10307440 => "卡片合成器 [普通]",
        10307441 => "卡片合成器 [稀有]",
        10307465 => "眩惑邪念体",
        _ => FestivalName(item)
    };

    private Task RefreshTowerTasksAsync(Stream stream,GameSession s) =>
        SendAsync(stream,s,0,561,Packets.ActiveQuestList(
            QuestCatalog.EffectiveAccepted(s.Selected,s.AcceptedQuests),s.Selected),"dazzlement-tasks561");

    private static byte DazzleFlag(bool v) => v ? (byte)1 : (byte)0;

    // Mode 3 carries the current week's entry state, four claim slots, then
    // the separate, zero-based inventory. Keep holes so old indices never shift.
    private static byte[] DazzlementWindow(DazzlementCN.Record log,int day,int week,DazzlementCN.Box box)
    {
        var packet=new List<byte>{3};
        int current=log.Current(day)?.Depth??0;
        bool previous=week<DazzlementCN.Week(day);
        Wire.PutU32(packet,(uint)current);
        packet.Add(DazzleFlag(box.Pending && box.Collectible(week,day)));
        Wire.PutU32(packet,(uint)(log.Last>=day ? 1 : 0));
        packet.Add(DazzleFlag(previous));
        packet.Add(4);
        void Slot(bool taken,bool open,int item,int count)
        {
            packet.Add(DazzleFlag(taken));
            packet.Add(DazzleFlag(open));
            Wire.PutU32(packet,unchecked((uint)item));
            Wire.PutU32(packet,(uint)count);
        }
        Slot(box.Depth>0 && box.Fixed==0,true,DazzlementCN.FixedItem,box.Fixed);
        for(int i=1;i<=3;++i)
        {
            var chosen=box.Items.FirstOrDefault(x=>x.ClaimedSlot==i);
            Slot(chosen!=null,i<=DazzlementCN.Keys(box.Depth),chosen?.Item??0,chosen?.Count??0);
        }
        Wire.PutU16(packet,checked((ushort)box.Items.Count));
        foreach(var item in box.Items)
        {
            Wire.PutU32(packet,item.Taken ? uint.MaxValue : (uint)item.Item);
            Wire.PutU32(packet,item.Taken ? 0u : (uint)item.Count);
        }
        return packet.ToArray();
    }

    private async Task PublishDazzlementAsync(Stream stream,GameSession s,bool closedOld=false)
    {
        s.DazzlePage=null;
        if(_store.PostgresUp || !CurrentPlayer(s) || s.Selected is not {Level:>=95} row) return;
        int day=FestivalDay(DateTimeOffset.UtcNow),now=DazzlementCN.Week(day);
        var state=await EnsureAuctionStateAsync();
        var names=new List<(string Name,bool Used)>();
        await _auctionLock.WaitAsync();
        try
        {
            var account=ReadFestival(state,row.AccountId);
            if(account.DazzleWeek==now)
                foreach(var pair in account.DazzleSeats.Take(5))
                {
                    var seat=pair.Value;
                    string name=pair.Key==row.Id ? row.Name :
                        s.Roster.FirstOrDefault(c=>c.Id==pair.Key)?.Name??seat.Name;
                    names.Add((name,seat.Day==day));
                }
        }
        finally { _auctionLock.Release(); }
        if(!CurrentPlayer(s) || s.Selected!=row) return;
        var roster=new List<byte>{(byte)names.Count};
        foreach(var member in names)
        {
            byte[] text=Encoding.UTF8.GetBytes(member.Name);
            Wire.PutU32(roster,(uint)text.Length);
            roster.AddRange(text);
            roster.Add(DazzleFlag(member.Used));
        }
        await SendAsync(stream,s,0,1596,roster.ToArray(),"dazzlement-roster1596");
        if(!CurrentPlayer(s) || s.Selected!=row) return;
        var log=DazzlementCN.Read(row);
        int week=log.DisplayWeek(day);
        var box=log.Boxes.GetValueOrDefault(week)??new DazzlementCN.Box();
        // C1584 does not identify the week. Do not bind a different payable
        // page while a double click for the previous page may still arrive.
        bool hold=closedOld && box.Pending && box.Collectible(week,day);
        var shown=hold ? new DazzlementCN.Box() : box;
        await SendAsync(stream,s,0,1593,DazzlementWindow(log,day,hold?now:week,shown),"dazzlement-box1593");
        if(!CurrentPlayer(s) || s.Selected!=row) return;
        if(hold)
        {
            await ActivityFeedbackAsync(stream,s,"上周奖励已收齐。再次进入亡者峡谷即可查看下一箱奖励。");
            return;
        }
        s.DazzlePage=new(row.AccountId,row.Id,day,week,box.Depth,box.Fixed,box.Available);
    }

    private async Task DazzlementTaskAsync(Stream stream,GameSession s,ushort quest,byte[] body)
    {
        if(_store.PostgresUp || !CurrentPlayer(s) || s.Selected is not {Level:>=95} row ||
           !s.AcceptedQuests.Contains(quest))
        {
            await SendAsync(stream,s,1,33,Packets.Fail(7),"dazzlement-inactive33");
            return;
        }
        // Only the original window's view event advances 6401. The kill, key
        // and collection steps are marked by the respective state commits.
        if(quest==6401 && body.Length==7 && body[4]==0x10 && body[5]==0 && body[6]==0 &&
            s.Phase=="Town" && s.DazzlePage is {} page)
        {
            int day=FestivalDay(DateTimeOffset.UtcNow);
            var log=DazzlementCN.Read(row);
            var box=log.Boxes.GetValueOrDefault(page.Week)??new DazzlementCN.Box();
            if(log.DisplayWeek(day)==page.Week && page.Matches(row,day,box))
            {
                var opened=_store.ViewDazzlement(row);
                if(opened==null)
                {
                    await SendAsync(stream,s,1,33,Packets.Fail(20),"dazzlement-save33");
                    await ActivityFeedbackAsync(stream,s,"查看记录未保存，请重新打开眩惑之塔贮藏箱。");
                    return;
                }
                if(opened!=row) ApplyTicketRow(s,opened);
            }
        }
        var status=new List<byte>{1};
        Wire.PutU16(status,quest);
        Wire.PutU32(status,CharStore.QuestRemaining(s.Selected,quest));
        await SendAsync(stream,s,1,33,status.ToArray(),"dazzlement-progress33");
        await RefreshTowerTasksAsync(stream,s);
    }

    private async Task TakeDazzlementAsync(Stream stream,GameSession s,byte[] body)
    {
        var page=s.DazzlePage;
        if(_store.PostgresUp || !CurrentPlayer(s) || s.Selected is not {Level:>=95} row ||
           s.Phase!="Town" || s.Dazzle!=null || page==null)
        {
            await SendAsync(stream,s,1,1584,Packets.Fail(20),"dazzlement-inactive1584");
            if(CurrentPlayer(s))
                await ActivityFeedbackAsync(stream,s,"请在城镇中查看本角色的眩惑之塔贮藏箱，清单变更后请重新进入亡者峡谷。");
            return;
        }
        int day=FestivalDay(DateTimeOffset.UtcNow);
        var saved=_store.TakeDazzlement(row,day,page,body,out var why);
        if(saved==null)
        {
            await SendAsync(stream,s,1,1584,Packets.Fail(20),"dazzlement-refused1584");
            await ActivityFeedbackAsync(stream,s,why);
            if(day!=page.Day) await PublishDazzlementAsync(stream,s);
            return;
        }
        s.DazzlePage=null;
        ApplyTicketRow(s,saved);
        await SendAsync(stream,s,1,1584,new byte[]{1},"dazzlement-claim1584");
        await SendQuestInventoryChangesAsync(stream,s,row,saved);
        await RefreshTowerTasksAsync(stream,s);
        await PublishBagReceiptAsync(stream,s,"眩惑之塔",row,saved,TowerItem);
        bool closed=page.Week<DazzlementCN.Week(day) && !DazzlementCN.Read(saved).Boxes.ContainsKey(page.Week);
        await PublishDazzlementAsync(stream,s,closed);
    }
}
