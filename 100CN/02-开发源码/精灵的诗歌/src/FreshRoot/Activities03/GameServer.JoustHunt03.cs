#nullable enable
using System;
using System.Linq;
using System.Security.Cryptography;
using System.Threading.Tasks;

namespace FreshRoot;

public sealed partial class GameServer
{
    // 110410 是 20171005_masang/danjin 的土罐骑士。490009183 的原说明为
    // 推荐地下城每日最多击败 30 次。击败数量与竞猜的每角色晶体额度分别保存。
    private const uint KnightMonster03=110410;
    private const long KnightFragment03=490009183;
    private const int KnightBundle03=10;
    private sealed partial record Festival
    {
        public KnightHunt03 KnightHunt { get; init; }=new();
    }

    private sealed record KnightHunt03(int Day=-1,int Kills=0,int Character=0,long LastRun=0)
    {
        public bool Allows(int day,int character,long run) =>
            day>=Day && (day>Day || Kills<30) && (character!=Character || run>LastRun);
        public KnightHunt03 Kill(int day,int character,long run) =>
            new(day,day==Day?Kills+1:1,character,run);
    }

    // 保留服务器本次放入房间的实际角色号。换图再回原房间，只能复用未击败的同一只。
    private sealed record KnightVisit03(long Period,int Character,long Run,uint Dungeon,uint Map,
        ushort Actor,uint GroundKey=0)
    {
        public bool Here(GameSession s,int id) =>
            id==Character && s.DungeonId==Dungeon && s.DungeonEnteredAt.UtcTicks==Run && s.MapId==Map;
    }

    // 由选定原版遇怪点的公共逻辑调用。出现不消耗每日次数。
    private async Task<bool> RegisterKnight03Async(GameSession s,uint map,ushort actor)
    {
        if (_store.PostgresUp || map==0 || actor==0 || !CurrentPlayer(s) || s.Selected is not {} row ||
            s.Account!=row.AccountId || row.Level<50 || s.DungeonEnteredAt==default ||
            s.SettlementPublished || !KnightActivityMap(s,row) ||
            !VisibleTogether(2365)) return false;
        var clock=Clock03(s,row.Id);
        long run=s.DungeonEnteredAt.UtcTicks;
        uint dungeon=s.DungeonId;
        var state=await EnsureAuctionStateAsync();
        await _auctionLock.WaitAsync();
        try
        {
            var now=DateTimeOffset.UtcNow;
            if (!CurrentPlayer(s) || s.Selected?.Id!=row.Id || s.DungeonId!=dungeon ||
                s.DungeonEnteredAt.UtcTicks!=run || s.SettlementPublished ||
                KnightPeriod03(now) is not {} period ||
                !ReadFestival(state,row.AccountId).KnightHunt.Allows(FestivalDay(now),row.Id,run))
                return false;
            if (clock.KnightVisit is {} prior && prior.Run==run)
                return prior.GroundKey==0 && prior.Period==period.Season && prior.Dungeon==dungeon &&
                    prior.Map==map && prior.Actor==actor;
            clock.KnightVisit=new(period.Season,row.Id,run,dungeon,map,actor);
            return true;
        }
        finally { _auctionLock.Release(); }
    }

    // 只在公共战斗逻辑确认击败已登记的 110410 后调用。不会把普通怪或过图当成击败。
    private async Task<DungeonGroundDrop[]> DefeatKnight03Async(GameSession s,ushort actor)
    {
        if (_store.PostgresUp || s.Phase!="Dungeon" || !CurrentPlayer(s) || s.Selected is not {} row ||
            s.Account!=row.AccountId || !_clocks03.TryGetValue(s,out var clock) ||
            clock.KnightVisit is not {GroundKey:0} visit || !visit.Here(s,row.Id) ||
            actor!=visit.Actor || s.SettlementPublished || !VisibleTogether(2365)) return [];
        var state=await EnsureAuctionStateAsync();
        await _auctionLock.WaitAsync();
        try
        {
            var now=DateTimeOffset.UtcNow;
            if (!CurrentPlayer(s) || s.Selected?.Id!=row.Id || s.Phase!="Dungeon" ||
                clock.KnightVisit!=visit || !visit.Here(s,row.Id) || s.SettlementPublished ||
                KnightPeriod03(now)?.Season!=visit.Period) return [];
            int day=FestivalDay(now);
            var progress=ReadFestival(state,row.AccountId);
            if (!progress.KnightHunt.Allows(day,row.Id,visit.Run)) return [];

            int scene=1500;
            while (scene<ushort.MaxValue && s.GroundDrops.Values.Any(d=>d.Scene==scene)) scene++;
            if (scene>=ushort.MaxValue) return [];
            uint key;
            do { key=(uint)RandomNumberGenerator.GetInt32(10000,int.MaxValue); }
            while (s.GroundDrops.ContainsKey(key));
            var drop=new DungeonGroundDrop(key,(ushort)scene,KnightFragment03,KnightBundle03,visit.Map);
            var change=BeginAuctionChange(state);
            change.Added.Festivals[row.AccountId]=progress with
            {
                KnightHunt=progress.KnightHunt.Kill(day,row.Id,visit.Run)
            };
            if (!CommitAuctionChange(state,change)) return [];
            clock.KnightVisit=visit with {GroundKey=key};
            s.GroundDrops.Add(key,drop);
            return [drop];
        }
        finally { _auctionLock.Release(); }
    }

    // 拾取复用普通背包的原子写入和已捡回执，已捡记录只能重发消失通知。
    private bool ValidKnightDrop03(GameSession s,DungeonGroundDrop drop) =>
        !_store.PostgresUp && s.Phase=="Dungeon" && CurrentPlayer(s) && s.Selected is {} row &&
        row.AccountId==s.Account && _clocks03.TryGetValue(s,out var clock) &&
        clock.KnightVisit is {} visit && visit.Here(s,row.Id) && visit.GroundKey!=0 &&
        drop.Key==visit.GroundKey && drop.Map==visit.Map && drop.Item==KnightFragment03 &&
        drop.Count==KnightBundle03 && drop.Raw==null && s.GroundDrops.TryGetValue(drop.Key,out var actual) &&
        actual==drop && (drop.Picked || KnightPeriod03(DateTimeOffset.UtcNow)?.Season==visit.Period);
}
