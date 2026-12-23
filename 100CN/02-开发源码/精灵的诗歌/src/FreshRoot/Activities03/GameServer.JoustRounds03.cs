#nullable enable
using System;
using System.Collections.Generic;
using System.Linq;

namespace FreshRoot;

public sealed partial class GameServer
{
    private sealed partial record Festival
    {
        // 每个账号只列自己角色的支援。相同场次采用第一位进场玩家保存的赛程。
        public KnightBook03? Joust03 { get; init; }
        // 新赛季清空显示战绩时，仍保留最近一次本人实际支援的结算凭据。
        public KnightReceipt03? JoustSettled03 { get; init; }
        // 历史赛程按账号展示，收件与到账提示按实际角色。保留最后一场提示状态，
        // 避免同账号另一位角色跑下一场时覆盖离线角色的赛果。
        public Dictionary<int,KnightNotice03> JoustNotices03 { get; init; }=new();
    }

    private sealed record KnightNotice03(long Opens,ushort Number,long Crystals,bool Shown=false);
    private sealed record KnightReceipt03(long Season,long Opens,ushort Number,byte Winner,int Tenths,
        Dictionary<int,int[]> Support);
    private sealed record KnightHistory03(ushort Number,byte Winner,float Rate);
    private sealed record KnightRace03(long Opens,ushort Number,byte[] Roster,byte[] Condition,
        byte[] Results,byte Hidden)
    {
        public byte Champion => Results[24];
        // 首次有效支援才锁入比赛时间。重登和重新开窗不改时间、不重抽。
        public long FirstSupport {get; init;}
        public bool OnDemand {get; init;}
        internal long LockAt => FirstSupport>0 ? FirstSupport+45 : long.MaxValue;
        internal long StartAt => FirstSupport>0 ? FirstSupport+50 : long.MaxValue;
        internal long SettleAt => !OnDemand ? Opens+6600 : FirstSupport>0 ? FirstSupport+95 : long.MaxValue;
        internal long NextRace => SettleAt==long.MaxValue ? long.MaxValue : SettleAt+15;
        internal int Phase(long now) => now<LockAt ? 1 : now<StartAt ? 2 : now<SettleAt ? 3 : 4;
        internal long Next(long now) => Phase(now) switch
        {
            1=>FirstSupport==0 ? 0 : LockAt,
            2=>StartAt, 3=>SettleAt, _=>NextRace
        };
    }

    private sealed record KnightBook03(long Season,KnightRace03? Race=null)
    {
        public Dictionary<int,int[]> Support { get; init; }=new();
        public KnightHistory03[] History { get; init; }=[];
        public ushort[] Wins { get; init; }=new ushort[12];
        public ushort[] Losses { get; init; }=new ushort[12];
        public KnightRace03? LastRace { get; init; }
        public long[] LastTotals { get; init; }=[];
        public Dictionary<int,int[]> LastSupport { get; init; }=new();
        public int Last => History.Length>0 ? History[^1].Number:0;
    }

    private sealed record KnightWindow03(long Season);

    // 老档的起点只用作原账本编号，跨日、重启及切换开关都不清空旧记录。
    private KnightWindow03? KnightPeriod03(DateTimeOffset now)
    {
        var settings=Activities.Read();
        var row=settings.Events.FirstOrDefault(e=>e.Id==2365);
        return settings.MasterEnabled && row is {Enabled:true}
            ? new(row.StartUtc?.ToUnixTimeSeconds()??1L) : null;
    }

    private static KnightRace03 NewKnightRace03(long opens,ushort number)
    {
        // chn_joust.evt 有 12 人，每人各四条胜负动画。七场对局的记录按
        // 胜者编号、胜动画、败者编号、败动画写入。只创建一次，重登不再抽签。
        byte[] regular=[0,1,2,3,4,5,6,7];
        Random.Shared.Shuffle(regular.AsSpan());
        // 神秘位也能揭晓为普通骑士。前七人已排定，只从尚未上场的第八人和
        // 8~11 号四位特殊骑士中抽取，保证一场没有两名同号骑士。各候选权重待核。
        int reveal=Random.Shared.Next(5);
        byte hidden=reveal==0 ? regular[7] : (byte)(7+reveal);
        regular[7]=hidden;
        Random.Shared.Shuffle(regular.AsSpan());
        var conditions=new byte[8];
        for (int i=0;i<conditions.Length;i++) conditions[i]=(byte)Random.Shared.Next(5);
        byte[] result=new byte[28];
        byte[] wave=(byte[])regular.Clone();
        int at=0;
        // 本版只有动画路径，未附服务器胜率表。未核定之前，双方等概率且不受玩家投入影响。
        for (int n=8;n>=2;n/=2)
            for (int i=0;i<n;i+=2)
            {
                int win=Random.Shared.Next(2);
                byte winner=wave[i+win],loser=wave[i+1-win];
                result[at++]=winner;
                result[at++]=(byte)Random.Shared.Next(4);
                result[at++]=loser;
                result[at++]=(byte)Random.Shared.Next(4);
                wave[i/2]=winner;
            }
        return new(opens,number,regular,conditions,result,hidden){OnDemand=true};
    }

    private static long[] KnightTotals03(AuctionState state,long season,KnightRace03 race)
    {
        var totals=new long[12];
        foreach (var log in state.Festivals.Values)
        {
            if (log.Joust03 is not {} book || book.Season!=season || book.Race?.Opens!=race.Opens) continue;
            foreach (var votes in book.Support.Values)
                for (int i=0;i<12;i++) totals[i]+=votes[i];
        }
        return totals;
    }

    // 以本场本区实际支援量分配，显示与发奖共用十分位。无人支持时用八人均分的显示值。
    // 单边无对手资金时避免将胜者显示为零倍。最低倍数与小数截断等待原服资料确认。
    private static int KnightTenths03(long[] totals,int id)
    {
        if (totals[id]==0) return 70;
        long rest=totals.Sum()-totals[id];
        return (int)Math.Clamp(10L*rest/totals[id],10L,int.MaxValue/100);
    }

    private static KnightBook03 FinishKnightBook03(KnightBook03 book,KnightRace03 race,
        long[] totals,int tenths)
    {
        var wins=(ushort[])book.Wins.Clone();
        var losses=(ushort[])book.Losses.Clone();
        for (int i=0;i<race.Results.Length;i+=4)
        {
            if(wins[race.Results[i]]<ushort.MaxValue)wins[race.Results[i]]++;
            if(losses[race.Results[i+2]]<ushort.MaxValue)losses[race.Results[i+2]]++;
        }
        return book with {Race=null,LastRace=race,LastTotals=totals,LastSupport=book.Support,
            Support=new(),Wins=wins,Losses=losses,
            History=[..book.History.TakeLast(499),new(race.Number,race.Champion,tenths/10f)]};
    }

    // 先结旧场，再读 GM 决定是否有新场。这里只处理持久化的比赛，不生成新赛果。
    // 赛季起点和场次一起标识一场比赛。即使新旧日历有重叠，也不混算两季的支援。
    private bool CloseKnightRaces03(AuctionState state,long now,HashSet<int> alert)
    {
        var due=state.Festivals.Values.Select(p=>p.Joust03).OfType<KnightBook03>()
            .Where(b=>b.Race is {} r && r.SettleAt<=now)
            .Select(b=>(b.Season,Race:b.Race!)).DistinctBy(p=>(p.Season,p.Race.Opens))
            .OrderBy(p=>p.Race.Opens).ToArray();
        foreach (var (season,race) in due)
        {
            var totals=KnightTotals03(state,season,race);
            int tenths=KnightTenths03(totals,race.Champion);
            var change=BeginAuctionChange(state);
            var participants=new HashSet<int>();
            foreach (var (account,progress) in state.Festivals)
            {
                var book=progress.Joust03;
                if (book?.Season!=season || book.Race?.Opens!=race.Opens) continue;
                if (book.LastRace?.Opens==race.Opens || book.Race.Number!=race.Number) return false;
                var notices=new Dictionary<int,KnightNotice03>(progress.JoustNotices03);
                foreach (var (character,votes) in book.Support)
                {
                    long count=(long)votes[race.Champion]*tenths/10;
                    notices[character]=new(race.Opens,race.Number,count);
                    // 只给实际获胜的支援者寄信。采用正常邮箱保存时长，过档不吞附件。
                    if (count<=0) continue;
                    QueueAuctionMail(change.Added,character,account,"艾莉亚","骑士马战大竞猜",
                        $"第 {race.Number} 场支援的骑士获胜，请收取骑士大晶体 ×{count}。",0,0,[(490009181L,count)]);
                    participants.Add(character);
                }
                change.Added.Festivals[account]=progress with
                {
                    Joust03=FinishKnightBook03(book,race,totals,tenths),
                    JoustNotices03=notices,
                    JoustSettled03=book.Support.Count==0 ? progress.JoustSettled03 :
                        new KnightReceipt03(season,race.Opens,race.Number,race.Champion,tenths,book.Support)
                };
            }
            if (!CommitAuctionChange(state,change)) return false;
            alert.UnionWith(participants);
        }
        return true;
    }
}
