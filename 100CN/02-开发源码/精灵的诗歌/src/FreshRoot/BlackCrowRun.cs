using System;
using System.Linq;
using System.Collections.Generic;

namespace FreshRoot;

// FIX-0012. blackpurgatory.etc 对应四种讨伐模式，另有四个每日地下城。
// 讨伐共享次数。主翻牌用各地图的原表，跟本次入场及领主击杀一起保存。
public sealed partial class BlackCrowRun
{
    public const uint Weekly = 100000521u;
    public const uint DailyRuined = 100000522u;
    public const uint DailyLosChest = 100000523u;
    public const uint DailyFear = 100000524u;
    public const uint DailyDespair = 100000525u;
    public const uint Guide = 100000526u;
    public const uint Squad = 100000527u;
    public const uint Solo = 100002663u;

    // Aligned with Script.pvf etc/dungeonetc/dungeonincountinfo.etc (daily 1 / weekly 2)
    // and etc/dungeonspecialreward.etc (weekly reward 1).
    public const int DailyEntryCap = 1;
    public const int WeeklyEntryCap = 2;
    public const int WeeklyRewardCap = 1;
    public const int FinalRewardDailyCap = 1;
    public const int FatigueCost = 30;

    public static bool IsBlackCrowDungeon(uint id) => id is Weekly or DailyRuined or DailyLosChest or DailyFear or DailyDespair or Guide or Squad or Solo;
    public static bool IsWeeklyDungeon(uint id) => id == Weekly;
    public static bool IsSoloDungeon(uint id) => id is Guide or Squad or Solo;
    public static bool IsDailyDungeon(uint id) => id is DailyRuined or DailyLosChest or DailyFear or DailyDespair;
    // 讨伐扣30点。每日首房的1点也在同一笔入场写入，不能重复扣。
    public static bool IsChargedDungeon(uint id) => id is Weekly or Guide or Squad or Solo;
    // RescueApcTrigger leaves the scene itself. The client may never report a death for it.
    internal bool IsRescueTrigger(uint code) => code==109012126 && IsChargedDungeon(EntryDungeon);

    // N537 DUNGEON_ENTER_COUNT_INFO (6B): U32 dungeonId + U8 dailyRemaining + U8 weeklyRemaining.
    // Client 0x03059760 recognizes 100000521 and broadcasts remaining counts to all 4 shared IDs
    // (100000521/100000526/100000527/100002663) from DungeonIncountInfo.etc.
    public static byte[] EntryCounts537(CharStore.DungeonCounts c)
    {
        var body = new byte[6];
        BitConverter.GetBytes(Weekly).CopyTo(body, 0);
        body[4] = (byte)Math.Clamp(DailyEntryCap - (GmPanelRates.UnlimitedEntries ? 0 : c.BlackCrowDaily), 0, DailyEntryCap);
        body[5] = (byte)Math.Clamp(WeeklyEntryCap - (GmPanelRates.UnlimitedEntries ? 0 : c.BlackCrowWeekly), 0, WeeklyEntryCap);
        return body;
    }

    public static bool ValidDifficulty(uint id,byte difficulty) =>
        IsDailyDungeon(id) ? difficulty is 0 or 2 : IsChargedDungeon(id) && difficulty<=4;

    internal static bool BossDefeated(GameSession s)
    {
        if(s.SpecialRunKind!=11 || s.BlackCrow is not { } run ||
           !run.CanEnter(s.DungeonId) || s.DungeonEnteredAt<run.StartedAt ||
           s.DungeonDifficulty!=run.Difficulty || run.BossMap!=s.MapId || !run.PathCleared(s) ||
           !s.KilledByMap.TryGetValue(s.MapId,out var kills))return false;
        // Los Chest has three different native bosses. Read this maze's actual actor.
        var foes=Packets.BaseRoomMonsters(s.MapId);
        return foes.Any(m=>m.Item4==3 && !run.IsRescueTrigger(m.Item2)) &&
            foes.All(m=>run.IsRescueTrigger(m.Item2) || kills.Contains(m.Item1));
    }

    private RouteTable Table => Routes[EntryDungeon];
    private uint[] Maps => Table.Maps[Maze];
    public byte Maze { get; }
    public uint FirstMap => Maps[0];
    public uint BossMap => Maps[Table.BossIndex];
    public (uint MapId,int Index) RoomAt(byte x,byte y)
    {
        int index=Array.IndexOf(Table.Cells,(x,y));
        return index<0 ? (0u,-1) : (Maps[index],index);
    }
    public void ApplyInfo(byte[] data)
    {
        data[7]=Maze;
        (data[8],data[9])=Table.Cells[Table.BossIndex];
    }

    // Regular rooms use their original door masks. Weekly forks use the
    // one-way [warp map condition] list, including non-adjacent destinations.
    public bool CanMove(uint from,byte x,byte y)
    {
        int index=Array.IndexOf(Maps,from);
        return index>=0 && index!=Table.BossIndex &&
            Table.Exits[index].Any(n=>Table.Cells[n]==(x,y));
    }

    // Each participant must have a connected clear from the entrance.
    // Empty daily starting rooms need no artificial kill.
    internal bool PathCleared(GameSession s)
    {
        var seen=new HashSet<byte>();
        var queue=new Queue<byte>();
        queue.Enqueue(0);
        while(queue.TryDequeue(out byte index))
        {
            if(!seen.Add(index))continue;
            if(index==Table.BossIndex)return true;
            uint map=Maps[index];
            s.KilledByMap.TryGetValue(map,out var dead);
            if(Encounter(map) is {} guest && dead?.Contains(guest.Actor)!=true)continue;
            if(Packets.BaseRoomMonsters(map).Any(m=>!IsRescueTrigger(m.Item2) && dead?.Contains(m.Item1)!=true))continue;
            foreach(var next in Table.Exits[index])queue.Enqueue(next);
        }
        return false;
    }

    public byte Difficulty { get; }
    public uint EntryDungeon { get; }
    public ushort Mode { get; }
    public DateTimeOffset StartedAt { get; }
    public uint CoinLimit { get; }
    public uint CoinsUsed { get; set; }
    public uint RewardStage { get; set; }
    public bool InvasionTriggered { get; set; }
    public uint LastMapId { get; set; }
    public System.Collections.Generic.HashSet<uint> EmpoweredMaps { get; } = new();
    public System.Collections.Generic.Dictionary<uint, System.Collections.Generic.HashSet<uint>> SavedKills { get; } = new();

    public bool TryRecordEmpowerment(uint mapId,uint monster)
    {
        if(!Maps.Contains(mapId) || monster==109012126 || IsApcRescueMap(mapId))return false;
        if (IsEmpowermentMap(mapId))
        {
            if (monster is not (109012100 or 109012108 or 109012104 or 109012766 or 109012770 or 109012769) ||
                !Packets.BaseRoomMonsters(mapId).Any(m=>m.Item2==monster)) return false;
            if (!EmpoweredMaps.Add(mapId)) return false;
            if (RewardStage < 3u) RewardStage++;
            return true;
        }
        // A resident is never an extra dark knight. Only RecordVisitKill
        // can credit the additional actor sent for this encounter.
        return false;
    }

    public BlackCrowRun(uint entryDungeon, ushort mode, DateTimeOffset now,byte difficulty=0,Random random=null)
    {
        EntryDungeon = entryDungeon;
        int roll=(random??Random.Shared).Next(Table.Weights.Sum());
        byte slot=0;
        while(roll>=Table.Weights[slot])roll-=Table.Weights[slot++];
        Maze=slot;
        Mode = mode;
        StartedAt = now;
        Difficulty=IsChargedDungeon(entryDungeon)?(byte)2:difficulty;
        CoinLimit=IsChargedDungeon(entryDungeon)?5u:12u;
    }

    public const int LimitSeconds=1500;
    internal bool InTime(DateTimeOffset now) => !IsChargedDungeon(EntryDungeon) ||
        now < StartedAt.AddSeconds(LimitSeconds);
    public uint RemainingSeconds(DateTimeOffset now) =>
        (uint)Math.Clamp(Math.Ceiling(LimitSeconds - (now - StartedAt).TotalSeconds),0,LimitSeconds);
    public bool CanEnter(uint dungeonId) => dungeonId == EntryDungeon;
}
