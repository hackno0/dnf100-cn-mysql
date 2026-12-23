#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;

namespace FreshRoot;

public sealed partial class GameServer
{
    private bool AirDate03(int day,out int market)
    {
        var start=Activities.Read().Events.FirstOrDefault(x=>x.Id==2557)?.StartUtc;
        // 只轮换原表行情。停开和重启不重置船队、货物或领取记录。
        int offset=day-FestivalDay(start ?? DateTimeOffset.UnixEpoch);
        market=(offset%49+49)%49;
        return VisibleTogether(2557);
    }

    private static Fleet DockFleet03(Fleet fleet,int city)
    {
        int index=Array.FindIndex(FestivalRules.AirRegions,r=>r.Port==city);
        if (index<0 || city==0) return fleet;
        return fleet with {Map=index+1,Cell=FestivalRules.AirRegions[index].Spawn,
            Home=city,Port=city,Destination=0,ArriveAt=0,
            Visited=fleet.Visited.Contains(city)?fleet.Visited:[..fleet.Visited,city]};
    }

    private static bool AirPoint03(int x,int y) => x is >=0 and <35 && y is >=0 and <25;

    // 只在 objectmaps.lst 已登记的相邻海域和原图两侧的出入口间转换。
    // objectmaps.lst 先行后列。原窗 14 号动作先发海域的横向列、纵向行，再发 35×25 图内的 x、y。
    private static FlightChange? CrossAir03(Fleet f,SideLog log,int day,int col,int row,int x,int y)
    {
        if (!AirPoint03(x,y) || f.Port!=0 || f.Endurance<FestivalRules.MoveCost ||
            f.Using.Length==0 || f.Map<1 || f.Map>FestivalRules.AirRegions.Length) return null;
        int idx=Array.FindIndex(FestivalRules.AirRegions,r=>r.Row==row && r.Column==col);
        if (idx<0) return null;
        var src=FestivalRules.AirRegions[f.Map-1];
        var dst=FestivalRules.AirRegions[idx];
        var (from,to)=(row-src.Row,col-src.Column) switch
        {
            (1,0) when y==1 => (840+x,x),
            (-1,0) when y==23 => (x,840+x),
            (0,1) when x==1 => (35*y+34,35*y),
            (0,-1) when x==33 => (35*y,35*y+34),
            _ => (-1,-1)
        };
        if (!src.Gates.Contains(from) || !dst.Gates.Contains(to)) return null;
        return new(f with {Map=idx+1,Cell=x+35*y,Endurance=f.Endurance-FestivalRules.MoveCost},
            log.Add(2557,day,"use endurance",0,FestivalRules.MoveCost));
    }

    private static FlightChange? AutoSail03(Fleet f,SideLog log,int day,int city)
    {
        if (city==f.Port || f.Port==0 || f.Using.Length==0 || !f.Visited.Contains(city)) return null;
        var info=FestivalRules.Ports.SingleOrDefault(q=>q.Id==f.Port);
        if (info==null) return null;
        int[] costs=info.AutoMove;
        for (int i=0;i+2<costs.Length;i+=3)
        {
            if (costs[i]!=city) continue;
            int spent=costs[i+1],seconds=costs[i+2];
            if (spent<=0 || f.Endurance<spent || seconds<=0) return null;
            return new(f with {Destination=city,ArriveAt=DateTimeOffset.UtcNow.ToUnixTimeSeconds()+seconds,
                Endurance=f.Endurance-spent},log.Add(2557,day,"use endurance",0,spent));
        }
        return null;
    }

    private static FlightChange? AirEncounter03(Fleet f,SideLog log,int day,int kind,int code,int x,int y)
    {
        if (f.Port!=0 || f.Using.Length==0 || !AirPoint03(x,y)) return null;
        int cell=x+35*y;
        if (code!=FestivalRules.AirObject(f.Map,cell)) return null;
        int key=1000*f.Map+cell;
        switch (kind)
        {
            case 16 when code is >=301 and <=308 && code==FestivalRules.AirRegions[f.Map-1].Port:
                if (!f.Visited.Contains(code)) log=log.Add(2557,day,"find specific city",code,1);
                return new(DockFleet03(f,code),log);
            case 17 when code is >=701 and <=703 && f.TreasureSites.Contains(key) && !f.Treasures.Contains(code):
                return new(f with {Treasures=[..f.Treasures,code],Cell=cell,
                    Endurance=f.Endurance+(code==701?5:0)},log.Add(2557,day,"find specific treasure",code,1));
            case 18 when code==601 && f.BoxSites.Contains(key) && !f.DailyBoxes.Contains(key):
                int pick=Random.Shared.Next(10000);
                int[] weights=FestivalRules.SilverBoxes;
                for (int j=0;j+1<weights.Length;j+=2)
                {
                    if ((pick-=weights[j])>=0) continue;
                    if (weights[j+1]>int.MaxValue-f.Silver) return null;
                    return new(f with {Silver=f.Silver+weights[j+1],Cell=cell,
                        DailyBoxes=[..f.DailyBoxes,key]},log);
                }
                return null;
            case 19 when code is >=801 and <=806 && !log.FoundSights.Contains(code):
                return new(f with {Cell=cell},log.Add(2557,day,"find specific sight",code,1));
        }
        return null;
    }

    // 原窗遇到要扣耐久的事件而耐久为零时发送单独的 11 号动作。
    // 只能回到已经抵达的港口，保留货物。返港不算发现、击杀或额外消耗。
    private static FlightChange? ReturnAir03(Fleet f,SideLog log) =>
        f.Port==0 && f.Destination==0 && f.Endurance==0 && f.Using.Length!=0 &&
        f.Visited.Contains(f.Home) && FestivalRules.Ports.Any(p=>p.Id==f.Home)
            ? new(DockFleet03(f,f.Home),log) : null;

    private static int AirEscape03(int code) => code switch
    {
        108 or 109 or 114=>1, >=110 and <=118=>2,_=>0
    };

    private static AirBattle? AirFight03(Fleet fleet,FestivalRules.SkyMonster enemy,bool run)
    {
        if (run && AirEscape03(enemy.Id)==0) return null;
        if (!run)
        {
            int gap=enemy.Power-fleet.Power;
            int[] odds=FestivalRules.BattleOdds;
            int rate=-1;
            for (int i=0;i+2<odds.Length;i+=3)
                if (gap>=odds[i] && gap<=odds[i+1]) {rate=odds[i+2];break;}
            if (rate<0) return null;
            if (fleet.Treasures.Contains(703)) rate=Math.Min(1000,rate+50);
            if (Random.Shared.Next(1000)<rate) return new(true,[]);
        }
        var goods=fleet.HoldItems;
        Random.Shared.Shuffle(goods.AsSpan());
        return new(false,goods.Take(run?AirEscape03(enemy.Id):enemy.LostCount).ToArray(),run);
    }

    private async Task<bool> AirAction03Async(Stream stream,GameSession s,Fleet f,int day,int market,
        int[] args,AirReply03 receipt)
    {
        long version=f.Version;
        if (receipt.Action is 5 or 6 or 7 && !AirTradeShown03(s,f,day,market))
        {
            receipt.Unavailable="港口、行情或货舱已变化，请查看刷新后的交易所。";
            return false;
        }
        if (receipt.Action is 5 or 6 && s.Selected is {} trader &&
            Clock03(s,trader.Id).QueuedCargo?.SameGoods(args,f.HoldItems)==false)
        {
            receipt.Unavailable=args[0]==6
                ? "上一笔交易已改变货舱，请核对后再点全部出售。"
                : "上一笔交易后该格的货物有变化，请看刷新后的货舱再选。";
            return false;
        }
        switch (args)
        {
            case [1,int index] when (uint)index<(uint)f.Ships.Length:
            case [3,int upgrade] when (uint)upgrade<(uint)f.Ships.Length:
            {
                var ship=f.Ships[args[1]];
                if (args[0]==3 && ship.Level>=ship.Info.Upgrade.Length) return false;
                int quote=args[0]==1 ? ship.Info.Sell[ship.Level-1] : ship.Info.Upgrade[ship.Level];
                return await ShipyardAsync(stream,s,version,day,args[0]==1?"sell":"upgrade",ship.Number,quote);
            }
            case [2,int model]:
            {
                var info=FestivalRules.Boats.SingleOrDefault(b=>b.Id==model);
                return info!=null && await ShipyardAsync(stream,s,version,day,"buy",model,info.Price);
            }
            case [4,_,_,_,_,_]:
            {
                int[] slots=args.Skip(1).Where(n=>n!=-1).ToArray();
                if (slots.Any(n=>(uint)n>=(uint)f.Ships.Length)) return false;
                return await ChangeFleetAsync(stream,s,version,day,slots.Select(n=>f.Ships[n].Number).ToArray());
            }
            case [5,int slot] when (uint)slot<(uint)f.HoldItems.Length:
            case [6]:
            {
                bool all=args[0]==6;
                int item=all?0:f.HoldItems[args[1]];
                var sale=all?f.HoldItems:new[]{item};
                long total=0;
                foreach (int id in sale)
                {
                    var rule=FestivalRules.GoodsByPort.SingleOrDefault(g=>g.Id==id);
                    if (rule==null || AirQuote(rule,f.Port,market) is not int amount) return false;
                    total+=amount;
                }
                if (total<=0 || total>int.MaxValue) return false;
                if (!await SellAirGoodsAsync(stream,s,version,day,item,1,all,(int)total,market)) return false;
                // Keep the existing native argument order. The localized labels
                // below explicitly separate cargo count, proceeds and balance.
                if (all) receipt.Values=[sale.Length,(int)total];
                string cargo=all ? $"全部特产 {sale.Length} 件" : $"{AirGoodsName03(item)} ×1";
                receipt.Trade=$"售出{cargo}，获得 {total} 银币，余额 {f.Silver+total}。";
                return true;
            }
            case [7,int id]:
            {
                var item=FestivalRules.GoodsByPort.SingleOrDefault(x=>x.Id==id);
                if (item==null) return false;
                int price=f.Treasures.Contains(702)?item.Price*95/100:item.Price;
                if(!await BuyAirGoodsAsync(stream,s,version,day,id,1,price,receipt)) return false;
                receipt.Trade=$"购入{AirGoodsName03(id)} ×1，已装入货舱。花费 {price} 银币，余额 {f.Silver-price}。";
                return true;
            }
            case [8]:
                return await HearAirRumorAsync(stream,s,version,day,choices=>choices[Random.Shared.Next(choices.Length)]);
            case [9 or 10,int monster,int mx,int my] when AirPoint03(mx,my):
                // 耐久不足时走 11 号返航，不能在原窗多播一场失败战斗。
                if (f.Endurance==0) receipt.Action=11;
                return await ResolveSkyBattleAsync(stream,s,version,day,mx+35*my,monster,(fleet,enemy)=>
                {
                    var outcome=AirFight03(fleet,enemy,args[0]==10);
                    if (outcome==null) return null;
                    int first=outcome.Lost.ElementAtOrDefault(0),second=outcome.Lost.ElementAtOrDefault(1);
                    if (outcome.Escaped) receipt.Values=[first,second];
                    else
                    {
                        int silver=outcome.Won ? enemy.WinSilver : Math.Min(enemy.LostSilver,fleet.Silver);
                        receipt.Values=[outcome.Won ? 1:0,silver,first,second];
                    }
                    return outcome;
                });
            case [11]:
                return await SailAsync(stream,s,version,day,ReturnAir03);
            case [12,int city]:
                return await SailAsync(stream,s,version,day,(fleet,log)=>AutoSail03(fleet,log,day,city));
            case [13]:
                receipt.Values=[0]; // 出航后切换到海图。
                return await SailAsync(stream,s,version,day,(fleet,log)=>
                    fleet.Port!=0 && fleet.Endurance>0 && fleet.Using.Length!=0 ?
                    new(fleet with {Port=0,Cell=FestivalRules.AirRegions[fleet.Map-1].Spawn},log):null);
            case [14,int col,int row,int x,int y]:
                return await SailAsync(stream,s,version,day,(fleet,log)=>CrossAir03(fleet,log,day,col,row,x,y));
            case [>=16 and <=19,int code,int px,int py]:
                return await SailAsync(stream,s,version,day,(fleet,log)=>
                {
                    var change=AirEncounter03(fleet,log,day,args[0],code,px,py);
                    if (change==null) return null;
                    if (args[0]==16) receipt.Values=[change.Next.Home,1];
                    if (args[0]==18) receipt.Values=[change.Next.Silver-fleet.Silver];
                    return change;
                });
            case [20,401 or 402]:
                return await SailAsync(stream,s,version,day,(fleet,log)=>
                {
                    if (fleet.Port!=0 || !Enumerable.Range(0,875).Any(cell=>FestivalRules.AirObject(fleet.Map,cell)==args[1]))
                        return null;
                    int cost=Math.Min(5,fleet.Endurance);
                    int dest=args[1]==401?fleet.Home:fleet.Visited[Random.Shared.Next(fleet.Visited.Length)];
                    return new(DockFleet03(fleet with {Endurance=fleet.Endurance-cost},dest),
                        log.Add(2557,day,"use endurance",0,cost));
                });
            case [21,int sx,int sy] when AirPoint03(sx,sy):
                return await SailAsync(stream,s,version,day,(fleet,log)=>
                    fleet.Port==0 ? new(fleet with {Cell=sx+35*sy},log):null);
            default: return false;
        }
    }
}
