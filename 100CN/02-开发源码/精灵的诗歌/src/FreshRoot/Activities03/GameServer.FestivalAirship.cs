#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;

namespace FreshRoot;

public sealed partial class GameServer
{
    private sealed partial record Festival
    {
        public Fleet Air2557 { get; init; } = new();
    }
    private sealed record Ship(int Number,int Model,int Level)
    {
        internal FestivalRules.Airship Info => FestivalRules.Boats.Single(b=>b.Id==Model);
    }

    private sealed record Fleet
    {
        public long Version { get; init; }
        public int Day { get; init; } = -1;
        public int Port { get; init; } = FestivalRules.InitialPort;
        public int Silver { get; init; } = FestivalRules.InitialSilver;
        public int Endurance { get; init; }
        public int Home { get; init; } = FestivalRules.InitialPort;
        public int Destination { get; init; }
        public long ArriveAt { get; init; }
        public int[] DailyBoxes { get; init; } = [];
        public int[] BoxSites { get; init; } = [];
        public int[] TreasureSites { get; init; } = [];
        public int LastRumor { get; init; }
        public Ship[] Ships { get; init; } = [new(1,FestivalRules.InitialShip,1)];
        public int NextNumber { get; init; } = 2;
        public int[] Using { get; init; } = [];
        public int Formations { get; init; } = FestivalRules.InitialBuild;
        public Dictionary<int,int> Cargo { get; init; } = new();
        public Dictionary<int,int> Purchases { get; init; } = new();
        public int[] Treasures { get; init; } = [];
        public int Map { get; init; } = 19;
        public int Cell { get; init; } = FestivalRules.AirRegions[18].Spawn;
        public int[] Collected { get; init; } = [];
        public int[] Visited { get; init; } = [FestivalRules.InitialPort];
        internal IEnumerable<Ship> Active => Ships.Where(x=>Using.Contains(x.Number));
        internal int Hold => Active.Sum(x=>x.Info.Hold[x.Level-1]);
        internal int Capacity => Active.Sum(x=>x.Info.Endurance[x.Level-1])+(Treasures.Contains(701)?5:0);
        internal int Power => Active.Sum(x=>x.Info.Power[x.Level-1]);
        internal int[] HoldItems => Cargo.OrderBy(x=>x.Key).SelectMany(x=>Enumerable.Repeat(x.Key,x.Value)).ToArray();
        internal Fleet At(int day)
        {
            var current=this;
            if (Destination>0 && ArriveAt>0 && ArriveAt<=DateTimeOffset.UtcNow.ToUnixTimeSeconds())
                current=DockFleet03(current,Destination);
            if (day<=current.Day) return current;
            // 85 个候选点中每天选 10 个互不重复的礼袋，三件宝物各从本版三个候选位置选一个。
            // 位置与领取记录一并保存，读状态、重进或换角色均不重抽。
            int[] sites=FestivalRules.AirSites03(601);
            Random.Shared.Shuffle(sites.AsSpan());
            var treasures=current.TreasureSites;
            if (treasures.Length==0)
                treasures=Enumerable.Range(701,3).Select(id=>
                {
                    int[] choices=FestivalRules.AirSites03(id);
                    return choices[Random.Shared.Next(choices.Length)];
                }).ToArray();
            return current with {Day=day,DailyBoxes=[],BoxSites=sites.Take(10).ToArray(),TreasureSites=treasures,
                LastRumor=0,Purchases=new(),
                Endurance=current.Capacity,
                Formations=Day<0 ? FestivalRules.InitialBuild : FestivalRules.DailyBuild};
        }
    }

    private sealed record FlightChange(Fleet Next,SideLog Progress);
    private Task<bool> SailAsync(Stream stream,GameSession s,long revision,int shownDay,
        Func<Fleet,SideLog,FlightChange?> operation) =>
        FestivalOperationAsync(stream,s,2557,(row,old,day)=>
        {
            if(!AirDate03(day,out _) || day!=shownDay || old.Air2557.Version!=revision || old.Ship.Day>day ||
                old.Air2557.Day>day) return null;
            var fleet=old.Air2557.At(day);
            if (fleet.Destination!=0) return null;
            var edit=operation(fleet,old.Ship.At(day));
            if(edit==null || edit.Next.Ships.Length>10 || edit.Next.Endurance<0 || edit.Next.Silver<0 ||
                edit.Next.Cargo.Values.Sum()>edit.Next.Hold || edit.Next.Cargo.Any(e=>e.Value<=0)) return null;
            return new(old with {Air2557=edit.Next with {Version=checked(revision+1)},
                Ship=edit.Progress},null,[]);
        });

    private Task<bool> ChangeFleetAsync(Stream stream,GameSession s,long rev,int day,int[] selection) =>
        SailAsync(stream,s,rev,day,(fleet,goals)=>
        {
            if(fleet.Port==0 || fleet.Formations<=0 || selection.Length is <1 or >5 ||
                selection.Distinct().Count()!=selection.Length ||
                selection.Any(i=>!fleet.Ships.Any(x=>x.Number==i))) return null;
            var arranged=fleet with {Using=[..selection],Formations=fleet.Formations-1};
            return new(arranged with {Endurance=arranged.Capacity},goals);
        });

    private Task<bool> ShipyardAsync(Stream stream,GameSession s,long rev,int day,
        string action,int number,int quoted) =>
        SailAsync(stream,s,rev,day,(fleet,goals)=>
        {
            var port=FestivalRules.Ports.SingleOrDefault(x=>x.Id==fleet.Port);
            if(port==null) return null;
            if(action=="buy")
            {
                var entry=FestivalRules.Boats.SingleOrDefault(x=>x.Id==number);
                if(entry==null || fleet.Ships.Length>=10 || !port.Ships.Contains(number) || quoted!=entry.Price ||
                    fleet.Silver<quoted || fleet.NextNumber==int.MaxValue) return null;
                return new(fleet with {Silver=fleet.Silver-quoted,
                    Ships=[..fleet.Ships,new(fleet.NextNumber,entry.Id,1)],NextNumber=fleet.NextNumber+1},goals);
            }
            var ship=fleet.Ships.SingleOrDefault(x=>x.Number==number);
            if(ship==null) return null;
            if(action=="sell" && fleet.Ships.Length>1 && !fleet.Using.Contains(number) && quoted==ship.Info.Sell[ship.Level-1] &&
                quoted<=int.MaxValue-fleet.Silver)
                return new(fleet with {Silver=fleet.Silver+quoted,
                    Ships=fleet.Ships.Where(x=>x.Number!=number).ToArray()},goals);
            if(action!="upgrade" || ship.Level>=ship.Info.Upgrade.Length ||
                quoted!=ship.Info.Upgrade[ship.Level] || quoted>fleet.Silver) return null;
            return new(fleet with {Silver=fleet.Silver-quoted,Ships=fleet.Ships.Select(x=>
                x.Number==number ? x with {Level=x.Level+1} : x).ToArray()},goals);
        });

    private Task<bool> BuyAirGoodsAsync(Stream stream,GameSession s,long rev,int day,
        int item,int amount,int shownPrice,AirReply03 receipt) =>
        SailAsync(stream,s,rev,day,(fleet,goals)=>
        {
            var port=FestivalRules.Ports.SingleOrDefault(x=>x.Id==fleet.Port);
            var goods=FestivalRules.GoodsByPort.SingleOrDefault(x=>x.Id==item);
            // 本版 item.evt 的 type 2 是每个城市的第三种特产。须完成该城隐藏任务，
            // 即使已到港也不能跳过交易所的解锁条件。
            if(port==null || goods==null || !port.Goods.Contains(item) || amount<1) return null;
            if(item is >=17 and <=24 && !goals.Cities.Contains(port.Id))
            { receipt.Unavailable="请先完成该港口的隐藏任务，解锁这件特产。";return null; }
            if(amount>fleet.Hold-fleet.Cargo.Values.Sum())
            { receipt.Unavailable="货舱空间不足。";return null; }
            if(amount>FestivalRules.BuyLimit-fleet.Purchases.GetValueOrDefault(item))
            { receipt.Unavailable=$"这种特产每天最多购买 {FestivalRules.BuyLimit} 件。";return null; }
            int price=fleet.Treasures.Contains(702) ? goods.Price*95/100 : goods.Price;
            if(shownPrice!=price) return null;
            if((long)price*amount>fleet.Silver)
            { receipt.Unavailable=$"需要 {(long)price*amount} 银币，当前有 {fleet.Silver}。";return null; }
            return new(fleet with {Silver=fleet.Silver-price*amount,
                Cargo=new(fleet.Cargo){[item]=fleet.Cargo.GetValueOrDefault(item)+amount},
                Purchases=new(fleet.Purchases){[item]=fleet.Purchases.GetValueOrDefault(item)+amount}},goals);
        });

    // 行情取服务端确认的本期日序。无合法行情时不扣货，不自行用本机星期或取模代替。
    private static int? AirQuote(FestivalRules.Cargo goods,int city,int index)
    {
        int column=-1;
        var key=FestivalRules.CityColumns;
        for(int i=0;i+1<key.Length;i+=2) if(key[i]==city) column=key[i+1];
        if(column is <0 or >=8 || index<0) return null;
        int[] prices=goods.DailyPrices;
        int unit=0;
        for(int i=0;i+8<prices.Length;i+=9)
            if(prices[i]==index){unit=prices[i+1+column];break;}
        if(unit<=0) return null;
        var trends=FestivalRules.Trending;
        for(int i=0;i+2<trends.Length;)
        {
            int count=trends[i+2];
            if(count<0 || count>trends.Length-i-3) return null;
            if(trends[i]==index && trends[i+1]==city &&
                Array.IndexOf(trends,goods.Id,i+3,count)>=0)
                return unit*FestivalRules.TrendRate/10000;
            i+=3+count;
        }
        return unit;
    }

    private Task<bool> SellAirGoodsAsync(Stream stream,GameSession s,long rev,int day,
        int item,int count,bool all,int quote,int shownMarket) =>
        SailAsync(stream,s,rev,day,(fleet,goals)=>
        {
            if(fleet.Port==0 || fleet.Cargo.Count==0 || (!all &&
                (count<=0 || count>fleet.Cargo.GetValueOrDefault(item)))) return null;
            var sale=all ? fleet.Cargo : new Dictionary<int,int>{[item]=count};
            if(!AirDate03(day,out int period) || period!=shownMarket) return null;
            long due=0;
            var left=new Dictionary<int,int>(fleet.Cargo);
            foreach(var (key,n) in sale)
            {
                var goods=FestivalRules.GoodsByPort.SingleOrDefault(r=>r.Id==key);
                if(goods==null || AirQuote(goods,fleet.Port,period) is not int price) return null;
                due+=(long)n*price;
                if((left[key]-=n)==0) left.Remove(key);
                // 西海岸隐藏任务 39 要把当地越桔卖到别的城镇。
                if (key!=2 || fleet.Port!=302)
                    goals=goals.Add(2557,day,"sell specific item",key,n);
            }
            if(due<=0 || due>int.MaxValue-fleet.Silver || quote!=due) return null;
            goals=goals.Add(2557,day,"achieve sell price",0,(int)due);
            if(all) goals=goals.Add(2557,day,"achieve multi sell price",0,(int)due);
            return new(fleet with {Cargo=left,Silver=fleet.Silver+(int)due},goals);
        });

    private Task<bool> HearAirRumorAsync(Stream stream,GameSession s,long rev,int day,
        Func<int[],int> choose) =>
        SailAsync(stream,s,rev,day,(fleet,goals)=>
        {
            var port=FestivalRules.Ports.SingleOrDefault(x=>x.Id==fleet.Port);
            if(port==null || fleet.Silver<FestivalRules.RumorPrice || port.Rumors.Length==0) return null;
            int line=choose([..port.Rumors]);
            if (!port.Rumors.Contains(line)) return null;
            return new(fleet with {Silver=fleet.Silver-FestivalRules.RumorPrice,LastRumor=line},
                goals.Add(2557,day,"listen bar rumor",0,1));
        });

    // 不把战斗动画当结果。战斗器根据当前敌人、舰队和已确认的战果结算。失败只能扣船舱实际拥有的货物。
    private sealed record AirBattle(bool Won,int[] Lost,bool Escaped=false);
    private Task<bool> ResolveSkyBattleAsync(Stream stream,GameSession s,long rev,int day,
        int cell,int expected,Func<Fleet,FestivalRules.SkyMonster,AirBattle?> resolve) =>
        SailAsync(stream,s,rev,day,(fleet,goals)=>
        {
            int code=FestivalRules.AirObject(fleet.Map,cell);
            if (code!=expected || fleet.Using.Length==0 || fleet.Cell<0) return null;
            var enemy=FestivalRules.AirEnemies.SingleOrDefault(e=>e.Id==code);
            int key=fleet.Map*1000+cell;
            if(enemy==null || fleet.Port!=0 || fleet.Collected.Contains(key) ||
                fleet.Destination!=0) return null;
            if(fleet.Endurance==0) return ReturnAir03(fleet,goals);
            if(resolve(fleet,enemy) is not {} outcome) return null;
            int spent=outcome.Escaped?0:Math.Min(fleet.Endurance,enemy.Endurance);
            var next=fleet with {Endurance=fleet.Endurance-spent};
            goals=goals.Add(2557,day,"use endurance",0,spent);
            if(!outcome.Won)
            {
                var hold=new Dictionary<int,int>(fleet.Cargo);
                if(outcome.Lost.Length!=Math.Min(outcome.Escaped ? AirEscape03(enemy.Id):enemy.LostCount,hold.Values.Sum())) return null;
                foreach(int item in outcome.Lost)
                {
                    if(hold.GetValueOrDefault(item)<1) return null;
                    if(--hold[item]==0) hold.Remove(item);
                }
                return new(next with {Cargo=hold,Silver=outcome.Escaped?next.Silver:Math.Max(0,next.Silver-enemy.LostSilver)},goals);
            }
            if(outcome.Lost.Length!=0 || enemy.WinSilver>int.MaxValue-next.Silver) return null;
            goals=goals.Add(2557,day,"kill monster",0,1).Add(2557,day,"kill specific monster",code,1);
            if(enemy.Kind==1) goals=goals.Add(2557,day,"kill named monster",0,1);
            if(enemy.Kind==2) goals=goals.Add(2557,day,"kill boss monster",0,1);
            return new(next with {Silver=next.Silver+enemy.WinSilver,Collected=[..fleet.Collected,key]},goals);
        });
}
