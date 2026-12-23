#nullable enable
using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;

namespace FreshRoot;

public sealed partial class GameServer
{
    // 同一次读里取每天的任务和总进度。发包前释放账号写锁。
    private async Task<Festival?> ReadSide03Async(GameSession s,ushort activity)
    {
        if (activity is not (601 or 2557) || !CurrentPlayer(s) || s.Selected is not {} row ||
            row.AccountId!=s.Account || _store.PostgresUp || !VisibleTogether(activity)) return null;
        var state=await EnsureAuctionStateAsync();
        await _auctionLock.WaitAsync();
        try
        {
            if (!CurrentPlayer(s) || s.Selected!=row || !VisibleTogether(activity)) return null;
            return ReadFestival(state,row.AccountId);
        }
        finally { _auctionLock.Release(); }
    }

    private async Task PublishPixel03Async(Stream stream,GameSession s)
    {
        if (s.Selected is not {} row || await ReadSide03Async(s,601) is not {} state ||
            !CurrentPlayer(s) || s.Selected!=row || row.AccountId!=s.Account || !VisibleTogether(601)) return;
        var now=DateTimeOffset.UtcNow;
        var clock=Clock03(s,row.Id);
        long wake=0;
        var town=CurrentPixelTrips03(state.Town601,clock);
        var log=state.Pixel.PixelAt(FestivalDay(now),town);
        var data=new byte[0x34ec];
        void Put(int at,int value) => BitConverter.GetBytes(value).CopyTo(data,at);
        void Coord(int at,int value) => BitConverter.GetBytes((short)value).CopyTo(data,at);
        data[0]=1;
        Put(8,log.PixelCoins);
        int count=0;
        foreach (var h in town.Homes.Take(300))
        {
            int p=0x10+12*count++;
            Put(p,h.Id);
            Coord(p+4,h.X);
            Coord(p+6,h.Y);
            data[p+8]=(byte)h.Level;
        }
        Put(0xc,count);
        count=0;
        // 每个职业一个独立的 80 字节记录。解锁条件取 character appearance info。
        foreach (int id in Enumerable.Range(10000,16).Where(town.Unlocked))
        {
            int p=0xe24+80*count++;
            var hero=town.Hero(id,now.ToUnixTimeSeconds());
            Put(p,id);
            Put(p+4,hero.Level);
            Put(p+8,hero.Xp);
            Put(p+12,hero.Energy);
            Put(p+28,hero.Route);
            Put(p+32,hero.Life);
            if (hero.RestUntil>0)
            {
                Put(p+44,hero.RestRoom);
                if (wake==0 || hero.RestUntil<wake) wake=hero.RestUntil;
            }
            for (int i=0;i<4;i++)
            {
                Put(p+48+i*4,hero.Gear[i]);
                Put(p+64+i*4,hero.Points[i]);
            }
        }
        Put(0xe20,count);
        count=0;
        var displayed=town.Bag.Where(x=>x.Value>0).OrderBy(x=>x.Key).Take(1000).ToArray();
        foreach (var pair in displayed)
        {
            int p=0x1328+8*count++;
            Put(p,pair.Key);
            Put(p+4,pair.Value);
        }
        Put(0x1324,count);
        WritePixelGuests03(clock.Market,data,town,now.ToUnixTimeSeconds());
        foreach (var q in FestivalRules.PixelBosses)
        {
            bool waiting=town.UnclaimedBossWins.TryGetValue(q.Monster,out int countDue) && countDue>0;
            bool today=(log.PixelBossMask.GetValueOrDefault()&(1<<q.Mission))!=0;
            if (!waiting && !today) continue;
            Put(0x33fc+8*q.Mission,1);
            Put(0x3400+8*q.Mission,waiting ? 0 : 1);
        }
        foreach (var q in FestivalRules.SideQuests.Where(q=>q.Event==601))
        {
            int p=(q.Daily?0x343c:0x345c)+8*q.Id;
            Put(p,log.Value(q));
            Put(p+4,((q.Daily?log.DailyClaims:log.OnceClaims)&(1UL<<q.Id))==0?0:1);
        }
        await SendAsync(stream,s,0,1940,data,"pixel-town1940");
        clock.PixelDisplayedGear=displayed.Where(i=>FestivalRules.PixelGear03.ContainsKey(i.Key))
            .Select(i=>(i.Key,i.Value)).ToArray();
        // 以已保存的休息截止时间为准。重新进城只恢复计时，不重新发起休息或计入每日登录。
        clock.PixelWake=wake;
        clock.PixelDay=log.Day;
    }

    // map_main.evt 一行 52 格，40 行。主厅、教堂、告示和两个未开放区各有占地。
    private static bool PixelLand03(House[] homes,int x,int y,int w,int h)
    {
        if (!PixelGround03(x,y,w,h)) return false;
        foreach (var item in homes)
        {
            var spec=PixelStructure03(item.Id);
            var (width,height)=item.Id switch
            {
                29005=>(5,15),29006=>(12,15),_=>(spec?.W??1,spec?.H??1)
            };
            if (x<item.X+width && item.X<x+w && y<item.Y+height && item.Y<y+h) return false;
        }
        return true;
    }

    private Task<bool> MovePixel03Async(Stream stream,GameSession s,long rev,int id,int x,int y) =>
        InPixelTownAsync(stream,s,rev,(town,log,day)=>
        {
            var spec=PixelStructure03(id);
            if (id>=29000 || spec==null || town.Level(id)==0 ||
                !PixelLand03(town.Homes.Where(h=>h.Id!=id).ToArray(),x,y,spec.W,spec.H)) return null;
            var homes=town.Homes.Select(h=>h.Id==id ? h with {X=x,Y=y}:h).ToArray();
            return new(town with {Homes=homes},log,[]);
        });

    private async Task<bool> HandlePixel03Async(Stream stream,GameSession s,ushort op,byte[] body)
    {
        bool ok=false,roomNotice=false;
        int? sale=null;
        int day=FestivalDay(DateTimeOffset.UtcNow);
        if (body.Length is >=8 and <=44 && body.Length%4==0 && s.Phase=="Town" &&
            await ReadSide03Async(s,601) is {} old)
        {
            if (s.Selected is not {} player) return true;
            var clock=Clock03(s,player.Id);
            var market=clock.Market;
            var town=CurrentPixelTrips03(old.Town601,clock);
            long rev=town.Version;
            int[] fields=new int[body.Length/4-1];
            Buffer.BlockCopy(body,4,fields,0,body.Length-4);
            if (op==680 && fields is [int tab,int slot])
            {
                if (tab==1) ok=await ClaimPixelBoss03Async(stream,s,rev,slot);
                else if (tab is 2 or 3)
                    ok=await ClaimSideMissionAsync(stream,s,601,day,tab==2,slot);
            }
            else if (op==681)
            {
                switch (fields)
                {
                    case [14,1]:
                        ok=await EnterPixelTownAsync(stream,s,rev);
                        break;
                    case [1,int build,int bx,int by]:
                        ok=await BuildPixelHouseAsync(stream,s,rev,build,bx,by,0,PixelLand03);
                        break;
                    case [2,int move,int mx,int my]:
                        ok=await MovePixel03Async(stream,s,rev,move,mx,my);
                        break;
                    case [3,int placed,int tool,int rx,int ry]:
                        ok=await RemoveDecoration03Async(stream,s,rev,placed,tool,rx,ry);
                        break;
                    case [4,int id,int level] when level>0:
                        var existing=town.Homes.FirstOrDefault(h=>h.Id==id);
                        if (existing!=null)
                            ok=await BuildPixelHouseAsync(stream,s,rev,id,existing.X,existing.Y,level,PixelLand03);
                        break;
                    case [11,int product,int quantity]:
                        ok=await MakePixelProductsAsync(stream,s,rev,product,quantity);
                        break;
                    case [8,int visitor,int store]:
                        sale=await SellPixelProduct03Async(stream,s,rev,market,visitor,store);
                        ok=sale.HasValue;
                        break;
                    case [5,int equipActor,int part,int equip]:
                        ok=await ChangePixelHero03Async(stream,s,rev,5,equipActor,part,equip);
                        break;
                    case [9,int pointActor,int stat,int increase]:
                        ok=await ChangePixelHero03Async(stream,s,rev,9,pointActor,stat,increase);
                        break;
                    case [10,int resting,int room] when room is 29000 or 29001:
                        // 客户端角色走进基地或教堂后的通知。它不决定回满时间，也不能直接要求复活。
                        if (town.Unlocked(resting) && town.Roster.TryGetValue(resting,out var patientState) &&
                            patientState.RestRoom==room && patientState.Route==0 && town.Level(room)>0)
                        {
                            ok=true;
                            roomNotice=true;
                        }
                        break;
                    case [12,int hurtActor,int life,_,_,_]:
                        ok=await ChangePixelHero03Async(stream,s,rev,12,hurtActor,life);
                        break;
                    case [15,int house,int kind,int times]:
                        ok=await DrawPixelJar03Async(stream,s,rev,house,kind,times);
                        break;
                    case [16,int patient,int medicine,int amount]:
                        ok=await ChangePixelHero03Async(stream,s,rev,16,patient,medicine,amount);
                        break;
                    case [17,int resetting]:
                        ok=await ChangePixelHero03Async(stream,s,rev,17,resetting);
                        break;
                    case [18,int grade]:
                        return await DeletePixelGear03Async(stream,s,rev,body,grade,Clock03(s,player.Id));
                    case [13,int actor,int zone]:
                        ok=await AssignPixel03Async(stream,s,rev,actor,zone);
                        break;
                    case [7,int monster,int fighter]:
                        ok=await FinishPixelFight03Async(stream,s,rev,monster,fighter);
                        break;
                    case [6,int down]:
                        ok=await DownPixel03Async(stream,s,rev,down);
                        break;
                }
            }
            if (ok && !roomNotice && op==681 && market.NextVisitor==0)
                market.NextVisitor=DateTimeOffset.UtcNow.ToUnixTimeSeconds()+10;
        }
        // 重连时原窗会自动通知角色回城，不对未处理的自动通知反复发整张地图。
        if (ok && sale!=0 && !roomNotice && !(op==681 && body.Length>=8 && BitConverter.ToInt32(body,4)==12))
            await PublishPixel03Async(stream,s);
        if (op==681)
        {
            if (sale is {} price)
            {
                // C681 的来访只报来客号与店铺号。成交结果由已提交的金币变动决定。
                var visit=new byte[20];
                Buffer.BlockCopy(body,0,visit,0,16);
                BitConverter.GetBytes(price).CopyTo(visit,16);
                return await ReplyActivity03Async(stream,s,601,visit,true,"pixel-visit");
            }
            return await ReplyActivity03Async(stream,s,601,body,ok,"pixel");
        }
        if (!ok)
        {
            await SendBladeSongReplyAsync(stream,s,680,false,eventId:601);
            if (CurrentPlayer(s) && s.Phase=="Town")
            {
                await PublishPixel03Async(stream,s);
                await ActivityFeedbackAsync(stream,s,!VisibleTogether(601) ? "像素勇士大创造 · 活动未开启。"
                    : body.Length==12 && BitConverter.ToInt32(body,4)==1
                        ? "像素勇士大创造 · 请先完成对应讨伐，每份已领取的奖励不能重复领取。"
                        : "像素勇士大创造 · 请核对进度与已领标记，达标未领时可重试。");
            }
        }
        else
        {
            var ack=new byte[45];
            ack[0]=1;
            Buffer.BlockCopy(body,0,ack,1,body.Length);
            await SendAsync(stream,s,1,680,ack,"pixel-prize680");
            if (CurrentPlayer(s) && body.Length==12 && BitConverter.ToInt32(body,4) is 2 or 3)
            {
                bool daily=BitConverter.ToInt32(body,4)==2;
                int slotId=BitConverter.ToInt32(body,8);
                var paid=FestivalRules.SideQuests.SingleOrDefault(q=>q.Event==601 && q.Daily==daily && q.Id==slotId);
                if (paid is {Gold:>0})
                    await ActivityTextAsync(stream,s,$"像素勇士大创造 · 像素城镇金币 +{paid.Gold}，已存入城镇。");
            }
        }
        return true;
    }
}
