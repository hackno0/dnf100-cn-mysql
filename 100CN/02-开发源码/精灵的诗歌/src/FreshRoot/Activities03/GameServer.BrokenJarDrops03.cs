#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Threading.Tasks;

namespace FreshRoot;

public static partial class DungeonRewards
{
    // 本版 worlddrop、独立掉落、限额表未附 490026290 的服务器专属比例。
    // 兼容处理只借同版本 StoryLoot 的可堆叠物概率计算，不写新的百分数，
    // 不抽取或替换普通装备、金币和材料。找到活动专表后仅替换本方法。
    internal static bool RollBrokenJar03(int level,int kind,int difficulty,int members)
    {
        const int stackable=1;
        var rules=Story.Value;
        level=Math.Clamp(level,1,rules.Gold.Length);
        var rates=rules.Rates.FirstOrDefault(r=>level>=r[0] && level<=r[1]);
        if (rates==null) return false;
        double p=rates[stackable+2]*rules.Type[stackable*4+Math.Clamp(kind,0,3)]
            *rules.Difficulty[stackable*5+Math.Clamp(difficulty,0,4)]
            *rules.Party[stackable*4+Math.Clamp(members,1,4)-1];
        return Random.Shared.Next(StoryRollScale)<Math.Floor(p);
    }
}

public sealed partial class GameServer
{
    private sealed partial record Festival
    {
        public JarPickups03 JarPickups { get; init; }=new();
    }

    // 只有真正收进账号材料栏的碎片占每日额度。任务邮件和兑换不会改动这里。
    private sealed record JarReceipt03(int Character,long Run,uint Map,ushort Actor);
    private sealed record JarPickups03
    {
        public int Day { get; init; }=-1;
        public JarReceipt03[] Received { get; init; }=[];
        public JarPickups03 At(int day) => day>Day ? new JarPickups03 {Day=day} : this;
    }

    private sealed class JarRoom03(long run)
    {
        internal readonly long Run=run;
        internal int Credited;
        internal readonly HashSet<(uint Map,ushort Actor)> Checked=new();
        internal readonly Dictionary<uint,JarReceipt03> Pending=new();
    }

    // 与普通掉落并列追加给本次死亡通知。地面记录不进入账号余额，离开副本即作废。
    private async Task<DungeonGroundDrop[]> BrokenJarDrop03Async(GameSession s,ushort actor)
    {
        var now=DateTimeOffset.UtcNow;
        if (_store.PostgresUp || s.Phase!="Dungeon" || !CurrentPlayer(s) || s.Selected is not {} row ||
            row.AccountId!=s.Account || s.DungeonEnteredAt==default || s.ForestRun!=null ||
            s.SettlementPublished || !ActivityRecommended(s,row,clear:false) ||
            !TryMayPeriod(JarEvent03,now,out _,out _) || Packets.IsExtendedFriend(s.MapId,actor))
            return [];
        var mob=RoomMonstersFor(s).FirstOrDefault(m=>m.Item1==actor);
        if (mob.Item2 is 0 or KnightMonster03 or 109011603 or 56718 || mob.Item5==1 ||
            s.DungeonId is 9609 or 9610 or SirocoQuestChain.SecondAwakening or
                (>=100000157 and <=100000161) or 291100371 or 291100373 or 291100374 or 291100420 or 291100430)
            return [];

        int day=FestivalDay(now);
        long run=s.DungeonEnteredAt.UtcTicks;
        uint map=s.MapId;
        var clock=Clock03(s,row.Id);
        // 全天常驻后没有独立的活动期号。地面归本次入场，每日额度只看领取时的北京时间 6 点。
        if (clock.JarRoom is not {} room || room.Run!=run)
            clock.JarRoom=room=new(run);
        if (!room.Checked.Add((map,actor)) ||
            !DungeonRewards.RollBrokenJar03(mob.Item3,StoryDropGrade(map,actor,mob.Item2,mob.Item4),
                s.DungeonDifficulty,s.PartyId==0 ? 1 : _parties.Members(s.PartyId).Count)) return [];

        var state=await EnsureAuctionStateAsync();
        await _auctionLock.WaitAsync();
        try
        {
            var instant=DateTimeOffset.UtcNow;
            if (!CurrentPlayer(s) || s.Selected?.Id!=row.Id || run!=s.DungeonEnteredAt.UtcTicks ||
                clock.JarRoom!=room || map!=s.MapId || s.Phase!="Dungeon" ||
                !TryMayPeriod(JarEvent03,instant,out _,out _)) return [];
            day=FestivalDay(instant);
            var book=ReadFestival(state,row.AccountId).JarPickups.At(day);
            var receipt=new JarReceipt03(row.Id,run,map,actor);
            int pending=room.Pending.Count(p=>p.Value.Map==map &&
                s.GroundDrops.TryGetValue(p.Key,out var found) && !found.Picked);
            if (book.Day!=day || book.Received.Length+pending>=40 || book.Received.Contains(receipt)) return [];

            int scene=3000+s.GroundDrops.Count;
            while (scene<ushort.MaxValue && s.GroundDrops.Values.Any(d=>d.Scene==scene)) scene++;
            if (scene>=ushort.MaxValue) return [];
            uint key;
            do { key=(uint)RandomNumberGenerator.GetInt32(1000000,int.MaxValue); }
            while (s.GroundDrops.ContainsKey(key) || room.Pending.ContainsKey(key));
            var drop=new DungeonGroundDrop(key,(ushort)scene,JarPiece03,1,map);
            room.Pending.Add(key,receipt);
            s.GroundDrops.Add(key,drop);
            return [drop];
        }
        finally { _auctionLock.Release(); }
    }

    private async Task<bool> ReceiveBrokenJar03Async(GameSession s,CharRow row,DungeonGroundDrop drop)
    {
        if (_store.PostgresUp || !CurrentPlayer(s) || s.Account!=row.AccountId ||
            drop.Item!=JarPiece03 || drop.Count!=1 || drop.Raw!=null ||
            !_clocks03.TryGetValue(s,out var clock) || clock.Character!=row.Id ||
            clock.JarRoom is not {} room || !room.Pending.TryGetValue(drop.Key,out var receipt) ||
            receipt.Character!=row.Id || receipt.Map!=drop.Map) return false;
        var state=await EnsureAuctionStateAsync();
        await _auctionLock.WaitAsync();
        try
        {
            if (!CurrentPlayer(s) || s.Selected!=row || s.Phase!="Dungeon" ||
                s.MapId!=drop.Map || s.DungeonEnteredAt.UtcTicks!=receipt.Run || clock.JarRoom!=room ||
                !s.GroundDrops.TryGetValue(drop.Key,out var actual) || actual!=drop) return false;
            if (actual.Picked) return true;
            var now=DateTimeOffset.UtcNow;
            int day=FestivalDay(now);
            if (!TryMayPeriod(JarEvent03,now,out _,out _))
                return false;
            var old=ReadFestival(state,row.AccountId);
            var book=old.JarPickups.At(day);
            if (book.Day!=day) return false;
            if (!book.Received.Contains(receipt))
            {
                if (book.Received.Length>=40 || _store.FestivalCredit(row,JarPiece03,1) is not {} credit)
                    return false;
                var change=BeginAuctionChange(state);
                change.Added.Festivals[row.AccountId]=old with
                {
                    JarPickups=book with {Received=[..book.Received,receipt]}
                };
                if (!CommitAuctionChange(state,change,credit)) return false;
                ApplyTicketRow(s,credit.After);
                room.Credited=book.Received.Length+1;
            }
            s.GroundDrops[drop.Key]=drop with {Picked=true,Slot=0};
            return true;
        }
        finally { _auctionLock.Release(); }
    }

    private async Task PickBrokenJar03Async(Stream stream,GameSession s,DungeonGroundDrop drop)
    {
        if (s.Selected is not {} row || !await ReceiveBrokenJar03Async(s,row,drop))
        {
            await SendAsync(stream,s,1,43,Packets.Fail(22),"broken-jar-pending43");
            return;
        }
        if (!CurrentPlayer(s) || s.Selected?.Id!=row.Id) return;
        if (!drop.Picked) await UpdateAdventureProgressAsync(stream,s);
        await SendAsync(stream,s,1,43,new byte[]{1},"broken-jar-pick43");
        await SendAsync(stream,s,0,39,Packets.GroundPicked(drop,(ushort)row.Id,0),"broken-jar-remove39");
        if (!drop.Picked && _clocks03.TryGetValue(s,out var clock) && clock.JarRoom is {} room &&
            room.Credited is 1 or 10 or 20 or 30 or 40)
            await ActivityTextAsync(stream,s,$"袖珍罐碎片 · 已放入账号材料栏，今日拾取 {room.Credited}/40");
    }
}
