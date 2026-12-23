#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;

namespace FreshRoot;

public sealed partial class GameServer
{
    // 601 的登录是进入像素城镇。2557 的登录是账号当天登录。两份历史分别保存。
    private sealed partial record Festival
    {
        public SideLog Pixel { get; init; } = new();
        public SideLog Ship { get; init; } = new();
    }

    private sealed record SideLog
    {
        public int Day { get; init; } = -1;
        public long Revision { get; init; }
        public int LastConnect { get; init; } = -1;
        public long LastClearAt { get; init; }
        public int EnduranceDay { get; init; } = -1;
        public Dictionary<int,int> Today { get; init; } = new();
        public Dictionary<int,int> Total { get; init; } = new();
        public ulong DailyClaims { get; init; }
        public ulong OnceClaims { get; init; }
        public int[] Cities { get; init; } = [];
        public int[] FoundCities { get; init; } = [];
        public int[] FoundSights { get; init; } = [];
        public int? PixelBossMask { get; init; }
        public int PixelCoins { get; init; } = FestivalRules.PixelGold;
        public int Value(FestivalRules.Objective rule) =>
            (rule.Daily ? Today : Total).GetValueOrDefault(rule.Id);
        internal SideLog At(int day) => Day < day ?
            this with {Day=day,Today=new(),DailyClaims=0} : this;

        // 只在 601 使用。旧记录没有逐关日期，当天有操作时先按旧胜场防重。
        internal SideLog PixelAt(int day,Village town)
        {
            var current=At(day);
            if (Day<day) return current with {PixelBossMask=0};
            if (PixelBossMask.HasValue) return current;
            int mask=0;
            foreach (var boss in FestivalRules.PixelBosses)
                if (town.BossWins.Contains(boss.Monster)) mask|=1<<boss.Mission;
            return current with {PixelBossMask=mask};
        }

        // 只接收服务端已保存的建造、派遣、生产、航行和战斗事实。
        public SideLog Add(int activity,int day,string kind,int param,int amount)
        {
            if (day<Day || amount<=0 || kind is "clear all daily" or "clear all mission") return this;
            var old=At(day);
            bool login=kind is "login" or "game connect";
            if (login && old.LastConnect>=day) return old;
            if (kind=="find specific city" && old.FoundCities.Contains(param) ||
                kind=="find specific sight" && old.FoundSights.Contains(param)) return old;
            var today=new Dictionary<int,int>(old.Today);
            var total=new Dictionary<int,int>(old.Total);
            var cities=kind=="find specific city" ? old.FoundCities.Append(param).ToArray() : old.FoundCities;
            var sights=kind=="find specific sight" ? old.FoundSights.Append(param).ToArray() : old.FoundSights;
            var unlocked=old.Cities.ToHashSet();
            var rules=FestivalRules.SideQuests.Where(q=>q.Event==activity).ToArray();
            foreach (var q in rules)
            {
                int prior=old.Value(q);
                if (prior>=q.Goal) continue;
                int delta=q.Kind switch
                {
                    "daily use endurance" => kind=="use endurance" && amount>=q.Param &&
                        old.EnduranceDay<day ? 1 : 0,
                    "find city" => kind=="find specific city" ? 1 : 0,
                    "find sight" => kind=="find specific sight" ? 1 : 0,
                    "achieve multi sell price" => kind==q.Kind && amount>=q.Param ? 1 : 0,
                    "upgrade building" => kind==q.Kind && q.Param==param ? Math.Max(0,amount-prior) : 0,
                    "game connect" or "login" => q.Kind==kind ? 1 : 0,
                    _ => q.Kind==kind && (q.Param==param || q.Param==-1) ? amount : 0
                };
                if (delta==0) continue;
                int value=(int)Math.Min(q.Goal,(long)prior+delta);
                (q.Daily ? today : total)[q.Id]=value;
                if (q.City>0 && value>=q.Goal) unlocked.Add(q.City);
            }
            foreach (var q in rules.Where(q=>q.Kind is "clear all daily" or "clear all mission"))
            {
                var values=q.Daily ? today : total;
                int complete=rules.Count(r=>r.Daily==q.Daily && r.Id!=q.Id &&
                    values.GetValueOrDefault(r.Id)>=r.Goal);
                values[q.Id]=q.Kind=="clear all daily" ? Math.Min(q.Goal,complete) :
                    (complete==rules.Count(r=>r.Daily==q.Daily)-1 ? 1 : 0);
            }
            return old with {Today=today,Total=total,LastConnect=login ? day : old.LastConnect,
                EnduranceDay=kind=="use endurance" ? day : old.EnduranceDay,
                Cities=unlocked.Order().ToArray(),FoundCities=cities,FoundSights=sights,
                Revision=checked(old.Revision+1)};
        }
    }

    private Task<bool> ClaimSideMissionAsync(Stream stream,GameSession s,ushort activity,int shownDay,
        bool daily,int id) =>
        FestivalOperationAsync(stream,s,activity,(_,old,day)=>
        {
            if (activity is not (601 or 2557) || day!=shownDay || id is <0 or >=64) return null;
            var rule=FestivalRules.SideQuests.SingleOrDefault(q=>q.Event==activity && q.Daily==daily && q.Id==id);
            if (rule==null || rule.Item==0 || rule.Count<=0 || rule.City>0) return null;
            var state=activity==601 ? old.Pixel.PixelAt(day,old.Town601) : old.Ship.At(day);
            ulong bit=1UL<<id;
            if (state.Day!=day || state.Value(rule)<rule.Goal ||
                ((daily ? state.DailyClaims : state.OnceClaims)&bit)!=0) return null;
            var next=state with { DailyClaims=daily ? state.DailyClaims|bit : state.DailyClaims,
                OnceClaims=daily ? state.OnceClaims : state.OnceClaims|bit,
                PixelCoins=checked(state.PixelCoins+rule.Gold),Revision=checked(state.Revision+1) };
            var title=activity==601 ? "像素勇士大创造" : "飞空艇传说";
            return new(activity==601 ? old with {Pixel=next} : old with {Ship=next},null,
                [new(title,title,title+"任务奖励已送达。",rule.Item,rule.Count)]);
        });
}
