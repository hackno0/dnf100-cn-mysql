#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;

namespace FreshRoot;

public sealed partial class GameServer
{
    private sealed record PixelHero03
    {
        public int Level { get; init; }=1;
        public int Xp { get; init; }
        public int Energy { get; init; }=FestivalRules.PixelMaxFatigue;
        public int Life { get; init; }=1000;
        public int Route { get; init; }
        public int Owner { get; init; }
        public long Trip { get; init; }
        public int SurvivorsAfterLoss { get; init; }
        public long RestUntil { get; init; }
        public int[] Points { get; init; }=new int[4];
        public int[] Gear { get; init; }=new int[4];
        public int MaxLife => 1000+10*(Level-1)+30*Points[2]+
            Gear.Sum(id=>FestivalRules.PixelGear03.TryGetValue(id,out var gear) ? gear.ExtraLife:0);
        public bool Ready => Life>0 && Energy>0 && RestUntil==0;
        public int RestRoom => RestUntil<=0 ? 0 : Life<=0 ? 29001 : 29000;
        public PixelHero03 Recover(long now) => RestUntil>0 && RestUntil<=now
            ? this with {Energy=Energy==0 ? FestivalRules.PixelMaxFatigue:Energy,
                         Life=Life==0 ? MaxLife:Life,RestUntil=0} : this;
        public PixelHero03 Return() => this with {Route=0,Owner=0,Trip=0,SurvivorsAfterLoss=0};
        public PixelHero03 Gain(int xp)
        {
            int n=Level,total=Xp+xp;
            var table=FestivalRules.PixelLevelXp;
            while (n<=table.Length && total>=table[n-1])
            {
                total-=table[n-1];
                n++;
            }
            return this with {Level=n,Xp=n>table.Length ? 0:total,Life=Life+10*(n-Level)};
        }
    }

    // 原窗按队员逐个提交派遣。共同出发的领主队在人数达到原表门槛时才计一次。
    private async Task<bool> AssignPixel03Async(Stream stream,GameSession s,long rev,int who,int area)
    {
        string? reason=null;
        var owner=s.Selected;
        bool ok=await InPixelTownAsync(stream,s,rev,(town,log,day)=>
        {
            if (!town.Unlocked(who) || s.Selected is not {} row) return null;
            long now=DateTimeOffset.UtcNow.ToUnixTimeSeconds();
            var hero=town.Hero(who,now);
            if (hero.Owner!=0 && hero.Owner!=row.Id) return null;
            var heroes=new Dictionary<int,PixelHero03>(town.Roster);
            // 主动收回、调队或替补都要重新成队。相同派遣的重复通知不影响原队。
            if (hero.Route!=area)
                foreach (var (id,member) in town.Roster)
                    if (member.Owner==row.Id && member.SurvivorsAfterLoss>0 &&
                        (member.Route==hero.Route || member.Route==area))
                        heroes[id]=member with {SurvivorsAfterLoss=0};
            if (area<=0)
            {
                if (hero.Route==0) return null;
                heroes[who]=hero.Return();
                return new(town with {Roster=heroes},log,[]);
            }
            var rule=FestivalRules.Expeditions.SingleOrDefault(q=>q.Id==area);
            var open=FestivalRules.VillageAccess.FirstOrDefault(q=>q.Level==town.Level(29000));
            if (rule==null || open==null || !open.Routes.Contains(area) || !hero.Ready ||
                (rule.Target==0 && hero.Level<rule.Level)) return null;
            if (hero.Route==area && hero.Owner==row.Id) return new(town,log,[]);
            var team=heroes.Where(p=>p.Key!=who && p.Value.Route==area &&
                p.Value.Owner==row.Id && p.Value.Ready).Select(p=>p.Value).ToArray();
            if (rule.Members>0 && team.Length>=rule.Members) return null;
            // C681 按队员逐条送出。推荐等级的队员可能在最后一条。
            if (rule.Target>0 && hero.Level<rule.Level && !team.Any(m=>m.Level>=rule.Level) &&
                (team.Length+1==rule.Members ||
                 !heroes.Any(p=>town.Unlocked(p.Key) && p.Value.Level>=rule.Level)))
            {
                reason=$"讨伐需要自己的 {rule.Members} 名像素勇士，其中至少一名达到 Lv.{rule.Level}。";
                return null;
            }
            long seq=checked(town.NextTrip+1);
            heroes[who]=hero with {Owner=row.Id,Route=area,SurvivorsAfterLoss=0,
                Trip=rule.Members>0 && team.Length!=0 ? team[0].Trip:seq};
            if (rule.Members<=1 || team.Length+1==rule.Members)
                log=log.Add(601,day,"go expedition",-1,1);
            return new(town with {Roster=heroes,NextTrip=seq},log,[]);
        });
        if (!ok && reason!=null && owner!=null && CurrentPlayer(s) && s.Selected?.Id==owner.Id &&
            s.Account==owner.AccountId && s.Phase=="Town" && VisibleTogether(601))
            await ActivityFeedbackAsync(stream,s,"像素勇士 · "+reason);
        return ok;
    }

    private static int PixelLoot03(int[] list)
    {
        // 同一怪物列内按权重抽一条，普通怪的权重和并不总是100。
        int weight=0;
        for (int i=2;i<list.Length;i+=3) weight+=Math.Max(0,list[i]);
        if (weight==0) return -1;
        int roll=Random.Shared.Next(weight);
        for (int i=0;i+2<list.Length;i+=3)
            if ((roll-=Math.Max(0,list[i+2]))<0) return i;
        return -1;
    }

    // 只有倒下前确实满员且等级达标，才允许同次派遣的余下队员继续战斗。
    // 再次减员时，所有还在战斗的队员都必须带有上次倒下后的同一人数。
    private static int[] PixelBossTeam03(Village town,PixelHero03 hero,FestivalRules.Expedition route)
    {
        if (route.Target<=0 || hero.Trip<=0 || hero.Route!=route.Id || !hero.Ready) return [];
        var team=town.Roster.Where(p=>p.Value.Trip==hero.Trip && p.Value.Owner==hero.Owner &&
            p.Value.Route==route.Id && p.Value.Ready && town.Unlocked(p.Key)).ToArray();
        if (team.Length==0 || team.Length>route.Members) return [];
        if (team.Length==route.Members
            ? !team.Any(p=>p.Value.Level>=route.Level)
            : !team.All(p=>p.Value.SurvivorsAfterLoss==team.Length)) return [];
        return team.Select(p=>p.Key).ToArray();
    }

    private Task<bool> FinishPixelFight03Async(Stream stream,GameSession s,long rev,int monster,int who) =>
        InPixelTownAsync(stream,s,rev,(town,log,day)=>
        {
            if (!town.Unlocked(who) || s.Selected is not {} row) return null;
            long now=DateTimeOffset.UtcNow.ToUnixTimeSeconds();
            var hero=town.Hero(who,now);
            var enemy=FestivalRules.PixelMonsters.SingleOrDefault(m=>m.Id==monster);
            var route=FestivalRules.Expeditions.SingleOrDefault(q=>q.Id==hero.Route);
            if (hero.Owner!=row.Id || !hero.Ready || hero.Trip<=0 || enemy==null || route==null) return null;
            var roster=new Dictionary<int,PixelHero03>(town.Roster);
            var bag=new Dictionary<int,int>(town.Bag);
            bool Add(int item,int amount)
            {
                if (item<0 || amount<1 || (bag.Count>=1000 && !bag.ContainsKey(item))) return false;
                bag[item]=Math.Min(9999,bag.GetValueOrDefault(item)+amount);
                return true;
            }
            string? notice=null;
            if (route.Target==0)
            {
                if (enemy.Area!=route.Id || enemy.Energy<=0) return null;
                int energy=Math.Max(0,hero.Energy-enemy.Energy);
                var next=hero.Gain(enemy.Experience) with {Energy=energy};
                if (energy==0)
                    next=next.Return() with {RestUntil=now+FestivalRules.PixelRestTimes[town.Level(29000)-1]};
                roster[who]=next;
            }
            else
            {
                var boss=FestivalRules.PixelBosses.SingleOrDefault(q=>q.Route==route.Id && q.Monster==monster);
                if (boss==null || route.Target!=monster) return null;
                var team=PixelBossTeam03(town,hero,route);
                if (!team.Contains(who)) return null;
                foreach (int member in team) roster[member]=roster[member].Return();
                int done=log.PixelBossMask.GetValueOrDefault(), bit=1<<boss.Mission;
                if ((done&bit)==0)
                {
                    var unclaimed=new Dictionary<int,int>(town.UnclaimedBossWins);
                    int wins=unclaimed.GetValueOrDefault(monster);
                    if (wins<0 || wins==int.MaxValue) return null;
                    unclaimed[monster]=wins+1;
                    if (!town.BossWins.Contains(monster))
                    {
                        log=log.Add(601,day,"boss mission",boss.Mission,1);
                        town=town with {BossWins=[..town.BossWins,monster]};
                    }
                    log=log with {PixelBossMask=done|bit};
                    town=town with {UnclaimedBossWins=unclaimed};
                    notice="讨伐成功，请在公会事务所的讨伐任务中领取金币和灵魂。";
                }
            }
            int picked=PixelLoot03(enemy.Loot);
            if (picked>=0 && !Add(enemy.Loot[picked],enemy.Loot[picked+1])) return null;
            return new(town with {Roster=roster,Bag=bag},log,[],notice);
        });

    private Task<bool> DownPixel03Async(Stream stream,GameSession s,long rev,int who) =>
        InPixelTownAsync(stream,s,rev,(town,log,day)=>
        {
            if (!town.Unlocked(who)) return null;
            long now=DateTimeOffset.UtcNow.ToUnixTimeSeconds();
            var hero=town.Hero(who,now);
            if (hero.Owner!=s.Selected?.Id || !hero.Ready || hero.Route<=0) return null;
            var roster=new Dictionary<int,PixelHero03>(town.Roster);
            var route=FestivalRules.Expeditions.SingleOrDefault(r=>r.Id==hero.Route);
            if (route is {Target:>0})
            {
                var team=PixelBossTeam03(town,hero,route);
                if (team.Length>1 && team.Contains(who))
                    foreach (int member in team)
                        if (member!=who)
                            roster[member]=roster[member] with {SurvivorsAfterLoss=team.Length-1};
            }
            int energy=Math.Max(0,hero.Energy-10);
            int wait=FestivalRules.PixelReviveTimes[town.Level(29001)-1];
            if (energy==0) wait=Math.Max(wait,FestivalRules.PixelRestTimes[town.Level(29000)-1]);
            roster[who]=hero.Return() with {Life=0,Energy=energy,RestUntil=now+wait};
            return new(town with {Roster=roster},log,[]);
        });
}
