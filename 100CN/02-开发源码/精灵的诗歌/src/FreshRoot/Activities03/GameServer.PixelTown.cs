#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;

namespace FreshRoot;

public sealed partial class GameServer
{
    // 和 #601 的 SideLog 同时提交。金币只有 PixelCoins 一份，未领取的成就不提前加金币。
    private sealed partial record Festival
    {
        public Village Town601 { get; init; } = new();
    }

    private sealed record House(int Id,int X,int Y,int Level);
    private sealed record Village
    {
        public long Version { get; init; }
        public House[] Homes { get; init; } = FestivalRules.PixelBuildings
            .Select(v=>new House(v[0],v[1],v[2],v[3])).ToArray();
        public Dictionary<int,int> Bag { get; init; } = new(){[10]=10};
        public int[] MailSent { get; init; } = [];
        public Dictionary<int,PixelHero03> Roster { get; init; } = new();
        public int[] BossWins { get; init; } = [];
        public long NextTrip { get; init; }
        // 只登记本次改动后确实完成且尚未按 C680 领取的场次，旧胜场不补登。
        public Dictionary<int,int> UnclaimedBossWins { get; init; }=new();
        public Dictionary<int,int> PendingFirstSouls { get; init; }=new();
        public PixelHero03 Hero(int id,long now) =>
            Roster.GetValueOrDefault(id,new PixelHero03()).Recover(now);
        internal int Level(int id) => Homes.FirstOrDefault(h=>h.Id==id)?.Level ?? 0;
        internal bool Unlocked(int actor)
        {
            var list=FestivalRules.PixelPeople;
            for(int i=0;i+2<list.Length;i+=3)
                if(list[i]==actor) return Level(list[i+1])>=list[i+2];
            return false;
        }
    }

    // BNF_CLOSE_CONFIRM_0/1: closing the window leaves a trip active. A
    // channel change or a new login ends it, even with the same character.
    private Village CurrentPixelTrips03(Village town,ActivityClock03 clock)
    {
        long closed=clock.PixelBeforeLogin ?? town.NextTrip;
        clock.PixelBeforeLogin=closed;
        Dictionary<int,PixelHero03>? current=null;
        foreach (var (id,hero) in town.Roster)
        {
            if (hero.Trip<=0 || hero.Trip>closed) continue;
            if (hero.Owner!=clock.Character && IsOnline(hero.Owner)) continue;
            current??=new(town.Roster);
            current[id]=hero.Return();
        }
        return current==null ? town : town with {Roster=current};
    }

    private sealed record TownChange(Village Town,SideLog Missions,Letter[] Mail,string? Notice=null);

    // Only real daily victories create a balance. Keep the original save key.
    // Ordinary kills and prior wins never generate souls on login.
    private static Village PlaceFirstSouls03(Village before,Village town,List<string> notices)
    {
        if (town.PendingFirstSouls.Count==0) return town;
        var owed=new Dictionary<int,int>(town.PendingFirstSouls);
        var bag=new Dictionary<int,int>(town.Bag);
        foreach (var boss in FestivalRules.PixelBosses)
        {
            if (!owed.TryGetValue(boss.Monster,out int amount) || amount<=0 ||
                !town.BossWins.Contains(boss.Monster) || boss.Material is <0 or >3) continue;
            bool earned=amount>before.PendingFirstSouls.GetValueOrDefault(boss.Monster);
            int held=bag.GetValueOrDefault(boss.Material);
            int space=held is >=0 and <9999 && (held>0 || bag.Count(x=>x.Value>0)<1000)
                ? 9999-held : 0;
            int moved=Math.Min(amount,space);
            if (moved>0)
            {
                bag[boss.Material]=held+moved;
                if (moved==amount) owed.Remove(boss.Monster);
                else owed[boss.Monster]=amount-moved;
            }
            if (!earned && moved==0) continue;
            string name=boss.Material switch {0=>"稀有灵魂",1=>"神器灵魂",2=>"传说灵魂",_=>"史诗灵魂"};
            string coins=earned ? $"已领取讨伐奖励，像素金币 +{boss.Gold}。" : "先前讨伐保留的奖励已入库。";
            string added=moved>0 ? $"{name} +{moved}。" : "";
            string waiting=amount>moved ? $"仓库已满，另有 {name} ×{amount-moved} 已保留，腾出空间后入库。" : "";
            notices.Add(coins+added+waiting);
        }
        return town with { Bag=bag,PendingFirstSouls=owed };
    }

    // 版本随城镇动作递增。领取成就改变金币，在锁内以最新账本重新判定余额。
    private async Task<bool> InPixelTownAsync(Stream stream,GameSession s,long version,
        Func<Village,SideLog,int,TownChange?> plan)
    {
        var owner=s.Selected;
        var notices=new List<string>();
        bool committed=await FestivalOperationAsync(stream,s,601,(row,old,day)=>
        {
            if(old.Town601.Version!=version || old.Pixel.Day>day) return null;
            var current=CurrentPixelTrips03(old.Town601,Clock03(s,row.Id));
            var edit=plan(current,old.Pixel.PixelAt(day,current),day);
            if(edit==null || edit.Missions.PixelCoins<0) return null;
            if (edit.Notice!=null) notices.Add(edit.Notice);
            var town=PlaceFirstSouls03(old.Town601,edit.Town,notices);
            return new(old with {Town601=town with {Version=checked(version+1)},
                Pixel=edit.Missions.Add(601,day,"game connect",-1,1)},null,edit.Mail);
        });
        if (committed && owner!=null && CurrentPlayer(s) && s.Selected?.Id==owner.Id && s.Account==owner.AccountId)
            foreach (var message in notices)
                await ActivityFeedbackAsync(stream,s,"像素勇士 · "+message);
        return committed;
    }

    private Task<bool> EnterPixelTownAsync(Stream stream,GameSession s,long version) =>
        InPixelTownAsync(stream,s,version,(town,log,day)=>new(town,log,[]));

    // 建造价、占地及主厅要求均取本版脚本，摆件按实例号还原菜单定义。
    private Task<bool> BuildPixelHouseAsync(Stream stream,GameSession s,long version,int id,int x,int y,
        int shownLevel,Func<House[],int,int,int,int,bool> landFree) =>
        InPixelTownAsync(stream,s,version,(town,log,day)=>
        {
            var spec=PixelStructure03(id);
            var existing=town.Homes.SingleOrDefault(h=>h.Id==id);
            int current=existing?.Level ?? 0;
            if(spec==null || shownLevel!=current || current>=spec.Max || current<0) return null;
            if(existing==null)
            {
                if(id>=29000 || town.Homes.Length>=300 || !landFree(town.Homes,x,y,spec.W,spec.H)) return null;
            }
            else if(existing.X!=x || existing.Y!=y) return null;
            // 原图 cost 0 是建造价，已有 1 级的建筑升级到 2 级取 cost 2。
            int level=current+1;
            var decoration=PixelDecoration03(id);
            var price=decoration==null ? FestivalRules.BuildingCost.SingleOrDefault(p=>p.House==spec.Id &&
                p.Level==(existing==null ? 0 : level)) :
                new FestivalRules.HouseCost(id,0,decoration.Gold,decoration.Material,decoration.Count,decoration.Hall);
            if(price==null || price.Price<0 || log.PixelCoins<price.Price ||
                town.Level(29000)<price.Base || price.Count<0 ||
                town.Bag.GetValueOrDefault(price.Material)<price.Count) return null;
            var bag=new Dictionary<int,int>(town.Bag);
            if(price.Count>0) bag[price.Material]-=price.Count;
            var house=new House(id,x,y,level);
            var homes=existing==null ? town.Homes.Append(house).ToArray() :
                town.Homes.Select(h=>h.Id==id ? house : h).ToArray();
            var next=town with {Homes=homes,Bag=bag};
            var tasks=decoration==null ? log.Add(601,day,"upgrade building",id,level) : log;
            var progress=tasks with {PixelCoins=log.PixelCoins-price.Price};
            // 主厅达到 5 / 10 级分别移除地图中的第二、第三片区域挡板。
            if (id==29000 && (level is 5 or 10))
                next=next with {Homes=homes.Where(h=>h.Id!=(level==5 ? 29005:29006)).ToArray()};
            // [level up reward] 随本次实际升级提交。MailSent 保留服务端
            // 原来使用的奖励定义编号，已寄过的那种物品不可再寄。
            if (existing!=null && level==spec.RewardLevel && spec.Item>0 && spec.Count>0 &&
                !next.MailSent.Contains(spec.Id))
                return new(next with {MailSent=[..next.MailSent,spec.Id]},progress,
                    [new("像素勇士大创造","像素勇士大创造","像素勇士大创造Lv15特殊建筑达成奖励已送达。",spec.Item,spec.Count)]);
            return new(next,progress,[]);
        });

    // C680 第 1 页按讨伐列表的零起序号领奖，和第 3 页的一次性成就分开。
    private Task<bool> ClaimPixelBoss03Async(Stream stream,GameSession s,long version,int slot) =>
        InPixelTownAsync(stream,s,version,(town,log,day)=>
        {
            var boss=FestivalRules.PixelBosses.SingleOrDefault(q=>q.Mission==slot);
            if (boss==null || !town.BossWins.Contains(boss.Monster) ||
                !town.UnclaimedBossWins.TryGetValue(boss.Monster,out int wins) || wins<=0 ||
                boss.Gold<=0 || boss.Gold>int.MaxValue-log.PixelCoins ||
                boss.Count<=0 || boss.Material is <0 or >3) return null;
            var owed=new Dictionary<int,int>(town.PendingFirstSouls);
            int remaining=owed.GetValueOrDefault(boss.Monster);
            if (remaining<0 || remaining>int.MaxValue-boss.Count) return null;
            owed[boss.Monster]=remaining+boss.Count;
            var unclaimed=new Dictionary<int,int>(town.UnclaimedBossWins);
            if (wins==1) unclaimed.Remove(boss.Monster);
            else unclaimed[boss.Monster]=wins-1;
            return new(town with {UnclaimedBossWins=unclaimed,PendingFirstSouls=owed},
                log with {PixelCoins=log.PixelCoins+boss.Gold},[],
                wins>1 ? $"该领主另有 {wins-1} 份已完成的讨伐奖励待领取。" : null);
        });

    private Task<bool> MakePixelProductsAsync(Stream stream,GameSession s,long version,
        int product,int quantity) =>
        InPixelTownAsync(stream,s,version,(town,log,day)=>
        {
            var rule=PixelRecipe03(product);
            if(rule==null || quantity<=0 ||
                !town.Homes.Any(h=>h.Level>=rule.Level && PixelBuildingScript03(h.Id)==rule.House) ||
                quantity>rule.Limit-town.Bag.GetValueOrDefault(product) ||
                rule.Costs.Length==0 || (rule.Costs.Length&1)!=0) return null;
            var bag=new Dictionary<int,int>(town.Bag);
            for(int i=0;i<rule.Costs.Length;i+=2)
            {
                int material=rule.Costs[i];
                long need=(long)rule.Costs[i+1]*quantity;
                if(need<=0 || bag.GetValueOrDefault(material)<need) return null;
                bag[material]-=(int)need;
            }
            bag[product]=bag.GetValueOrDefault(product)+quantity;
            return new(town with {Bag=bag},log.Add(601,day,"make item",-1,quantity),[]);
        });

}
