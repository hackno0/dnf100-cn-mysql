#nullable enable
using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;

namespace FreshRoot;

public sealed partial class GameServer
{
    private async Task PublishSky03Async(Stream stream,GameSession s,bool full=false)
    {
        if (!CurrentPlayer(s) || s.Selected is not {} row || row.AccountId!=s.Account ||
            _store.PostgresUp || !VisibleTogether(2557)) return;
        var state=await EnsureAuctionStateAsync();
        byte[] data;
        await _auctionLock.WaitAsync();
        try
        {
            int day=FestivalDay(DateTimeOffset.UtcNow);
            if (!CurrentPlayer(s) || s.Selected!=row || !AirDate03(day,out int market)) return;
            var old=ReadFestival(state,row.AccountId);
            if (old.Air2557.Day>day || old.Ship.Day>day) return;
            var log=old.Ship.Add(2557,day,"login",0,1);
            var f=old.Air2557.At(day);
            if (f!=old.Air2557 || log!=old.Ship)
            {
                var change=BeginAuctionChange(state);
                if (f!=old.Air2557) f=f with {Version=checked(old.Air2557.Version+1)};
                change.Added.Festivals[row.AccountId]=old with {Air2557=f,Ship=log};
                if (!CommitAuctionChange(state,change)) return;
            }
            var clock=Clock03(s,row.Id);
            clock.FlightDay=day;
            clock.Dock=f.Destination>0 ? f.ArriveAt : 0;
            data=SkyPacket03(f,log,market);
        }
        finally { _auctionLock.Release(); }
        if (CurrentPlayer(s) && s.Selected==row && VisibleTogether(2557))
            await SendSkyChanges03Async(stream,s,Clock03(s,row.Id),data,full);
    }

    // N2072 对应原生 68 字节航行数据、140 字节船坞、1024 字节货舱、
    // 64 条 15 字节任务和地图记录。船的长期编号不直接用作船坞数组下标。
    private static byte[] SkyPacket03(Fleet f,SideLog log,int market)
    {
        byte[] data=new byte[0x2139];
        void Put(int p,int n)=> BitConverter.GetBytes(n).CopyTo(data,p);
        void Point(int p,int map,int cell)
        {
            var m=FestivalRules.AirRegions[map-1];
            // 和原窗过图动作一样，海域及图内单元均先横后纵。只在收发时转换，存档继续用原海图号。
            Put(p,m.Column); Put(p+4,m.Row);
            Put(p+8,cell%35); Put(p+12,cell/35);
        }
        Put(0,market);
        Put(4,f.Destination>0?2:f.Port>0?1:0);
        Put(8,f.Home);
        Put(12,f.Destination>0?f.Destination:f.Home);
        Point(0x10,f.Map,f.Cell);
        BitConverter.GetBytes(f.ArriveAt).CopyTo(data,0x20);
        Put(0x28,f.Formations);
        Put(0x2c,f.Silver);
        Put(0x30,f.Capacity);
        Put(0x38,f.Endurance);
        Put(0x3c,f.Power);
        Put(0x40,f.Hold);
        for (int n=0;n<5;n++)
            Put(0x44+4*n,n<f.Using.Length?Array.FindIndex(f.Ships,ship=>ship.Number==f.Using[n]):-1);
        for (int n=0;n<10;n++)
        {
            int off=0x58+12*n;
            if (n>=f.Ships.Length) {Put(off,-1);continue;}
            var ship=f.Ships[n];
            Put(off,ship.Model);
            Put(off+4,ship.Level-1);
            data[off+8]=(byte)(f.Using.Contains(ship.Number)?1:0);
        }
        int index=0;
        foreach (int item in f.HoldItems) Put(0xd0+4*index++,item);
        index=0;
        foreach (var rule in FestivalRules.SideQuests.Where(r=>r.Event==2557))
        {
            int off=0x4d0+15*index++,count=log.Value(rule);
            Put(off,rule.Id);
            Put(off+4,count);
            data[off+13]=(byte)(count>=rule.Goal?1:0);
            if (rule.City>0 ? log.Cities.Contains(rule.City) :
                ((rule.Daily?log.DailyClaims:log.OnceClaims)&(1UL<<rule.Id))!=0) data[off+14]=1;
        }
        index=0;
        foreach (var port in FestivalRules.Ports)
        {
            int off=0x890+index++*6;
            Put(off,port.Id);
            if (f.Visited.Contains(port.Id)) data[off+4]=1;
            if (log.Cities.Contains(port.Id)) data[off+5]=1;
        }
        index=0;
        foreach (int key in f.Collected.Take(300))
        {
            int map=key/1000,cell=key%1000,off=0x8c0+20*index++;
            Point(off,map,cell);
            Put(off+16,FestivalRules.AirObject(map,cell));
        }
        index=0;
        foreach (int sight in log.FoundSights.Take(8)) Put(0x2030+4*index++,sight);
        index=0;
        foreach (int key in f.BoxSites.Take(10))
        {
            int off=0x2050+17*index++;
            Point(off,key/1000,key%1000);
            if (f.DailyBoxes.Contains(key)) data[off+16]=1;
        }
        index=0;
        foreach (int key in f.TreasureSites.Take(3))
        {
            int off=0x20fa+21*index++;
            int item=FestivalRules.AirObject(key/1000,key%1000);
            Point(off,key/1000,key%1000);
            if (f.Treasures.Contains(item)) data[off+16]=1;
            Put(off+17,item);
        }
        return data;
    }

    // 原生回调先读活动号、动作号和结果码。成功码为零，不得把商品号或坐标原样当成结果码。
    // 只在同一笔船队变更提交成功后发出它算出的回执。失败不显示尚未入账的数值。
    private sealed class AirReply03(int action)
    {
        public int Action=action;
        public int[] Values=[];
        public string? Trade;
        public string Unavailable="交易未完成。请核对货舱和当前港口后重试。";
        public byte[] Payload(bool committed)
        {
            int[] fields=committed ? [2557,Action,0,..Values] : [2557,Action,0];
            var data=new byte[fields.Length*4];
            Buffer.BlockCopy(fields,0,data,0,data.Length);
            return data;
        }
    }

    private async Task<bool> HandleSky03Async(Stream stream,GameSession s,ushort op,byte[] body)
    {
        bool ok=false;
        var receipt=new AirReply03(body.Length>=8 ? BitConverter.ToInt32(body,4) : 0);
        int day=FestivalDay(DateTimeOffset.UtcNow);
        if (s.Phase=="Town" && AirDate03(day,out int market) && body.Length is >=8 and <=44 &&
            body.Length%4==0 && await ReadSide03Async(s,2557) is {} old)
        {
            int[] args=new int[body.Length/4-1];
            Buffer.BlockCopy(body,4,args,0,body.Length-4);
            if (op==680 && args is [int id])
            {
                var rule=FestivalRules.SideQuests.SingleOrDefault(q=>q.Event==2557 && q.Id==id);
                if (rule!=null && rule.City==0)
                    ok=await ClaimSideMissionAsync(stream,s,2557,day,rule.Daily,id);
            }
            else if (op==681)
            {
                var before=old.Air2557.At(day);
                ok=await AirAction03Async(stream,s,before,day,market,args,receipt);
                if (ok && receipt.Action is 5 or 6 or 7)
                    RememberQueuedCargo03(stream,s,before);
            }
        }
        await PublishSky03Async(stream,s,full:!ok);
        if (op==681)
        {
            await ReplyActivity03Async(stream,s,2557,receipt.Payload(ok),ok,"airship");
            if (CurrentPlayer(s) && receipt.Action is 5 or 6 or 7)
            {
                if (ok && receipt.Trade!=null)
                    await ActivityFeedbackAsync(stream,s,"飞空艇 · "+receipt.Trade);
                else if (!ok)
                    await ActivityFeedbackAsync(stream,s,Activities.Enabled(2557)
                        ? $"飞空艇 · {receipt.Unavailable}本次未扣货物或银币。"
                        : "飞空艇传说当前未开启，本次未扣货物或银币。");
            }
            return true;
        }
        if (!ok)
        {
            await SendBladeSongReplyAsync(stream,s,680,false,eventId:2557);
            if (CurrentPlayer(s)) await ActivityFeedbackAsync(stream,s,!VisibleTogether(2557)
                ? "飞空艇传说 · 活动未开启。" : "飞空艇传说 · 请核对任务进度与已领标记，港口隐藏任务解锁特产，无需再领邮件。");
        }
        else
        {
            var ack=new byte[45];
            ack[0]=1;
            Buffer.BlockCopy(body,0,ack,1,body.Length);
            await SendAsync(stream,s,1,680,ack,"airship-prize680");
        }
        return true;
    }

    partial void UseAirSupply03(Stream stream,GameSession s,byte[] body,ref Task<bool> result)
    {
        if (body.Length!=19 || s.Selected is not {} row) return;
        ushort slot=BitConverter.ToUInt16(body,0);
        long id=CharStore.GetInventory(row).FirstOrDefault(q=>q.Slot==slot).ItemId;
        if (FestivalSupplies.AirshipSupply(id))
            result=SpendSkyItem03Async(stream,s,body,slot,id);
    }

    private async Task<bool> SpendSkyItem03Async(Stream stream,GameSession s,byte[] body,ushort slot,long id)
    {
        uint action=BitConverter.ToUInt32(body,7);
        bool valid=body[2]==0 && BitConverter.ToUInt32(body,3)==0 &&
            BitConverter.ToUInt32(body,11)==0 && BitConverter.ToUInt32(body,15)==0;
        string receipt="",reason="请在普通城镇核对补给所在位置和道具锁。";
        // 只读取所选格的实际物品，作用和数额来自六份原版 event action，扣格与船队变更同存。
        bool ok=valid && await FestivalOperationAsync(stream,s,2557,(row,old,day)=>
        {
            if (!SupplyAvailable(s,id) || !AirDate03(day,out _) || old.Air2557.Day>day ||
                !CharStore.GetInventory(row).Any(q=>q.Slot==slot && q.ItemId==id && q.Count>0)) return null;
            var fleet=old.Air2557.At(day);
            if (fleet.Destination!=0) { reason="正在自动航行，请等到港后再用。"; return null; }
            int energy=id switch {490022039=>5,490022556=>10,_=>0};
            int silver=id switch {490022061 or 490022553=>100,490022554=>200,490022555=>300,_=>0};
            // 701 号宝物会额外提供容量，即使空编组也不能用它消耗耐久补给。
            if (energy>0 && fleet.Using.Length==0) { reason="请先编组舰队。"; return null; }
            if (energy>0 && fleet.Endurance>=fleet.Capacity) { reason="耐久度已满。"; return null; }
            if (fleet.Version==long.MaxValue) { reason="舰队进度未能保存。"; return null; }
            if ((energy==0 && silver==0) || silver>int.MaxValue-fleet.Silver) return null;
            var cost=_store.FestivalExchange(row,[(id,1,(int?)slot)]);
            if (cost==null) return null;
            var next=fleet with {Version=checked(fleet.Version+1),Silver=fleet.Silver+silver,
                Endurance=energy==0?fleet.Endurance:Math.Min(fleet.Capacity,fleet.Endurance+energy)};
            receipt=energy>0 ? $"耐久度 +{next.Endurance-fleet.Endurance}，当前 {next.Endurance}/{next.Capacity}。"
                : $"银币 +{silver}，当前 {next.Silver}。";
            reason="补给未能保存，请刷新后再用。";
            return new(old with {Air2557=next},cost,[]);
        });
        if (ok)
        {
            byte[] ack=new byte[8];
            ack[0]=1;
            BitConverter.GetBytes(slot).CopyTo(ack,1);
            BitConverter.GetBytes(action).CopyTo(ack,4);
            await SendAsync(stream,s,1,507,ack,"airship-item507");
            await PublishSky03Async(stream,s);
            if (CurrentPlayer(s)) await ActivityFeedbackAsync(stream,s,"飞空艇 · "+receipt);
        }
        else
        {
            await SendTicket507FailAsync(stream,s,slot,action);
            if (CurrentPlayer(s)) await ActivityFeedbackAsync(stream,s,"飞空艇 · 补给未消耗。"+
                (VisibleTogether(2557) ? reason : "活动未开启。"));
        }
        return true;
    }
}
