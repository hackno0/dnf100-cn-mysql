using System;
using System.Collections.Generic;
using System.Linq;

namespace FreshRoot;

// CN100 etc/raid/fiendwar_kr/fiendwar.etc. 5346 and 400000016 are separate legacy maps.
public sealed partial class CosmoFiendWarRun
{
    public const byte Kind = 12;
    public const long EntryCostItem = 10306760L; // 微型粒子加速器
    public const long EntryCostItemGuide = 10309054L;
    public const int EntryCostCount = 1;
    public const int DailyEntryCap = 1;
    public const int WeeklyClearCap = 2;
    public const int MinLevel = 95;
    public const int MemberMax = 8;
    public const int TotalSeconds = 3600;
    public const int CoinLimit = 4;
    public const int GuideSeconds = 1800;
    public static int CoinCap(uint dungeon) => dungeon is 291100339 or 291100364 ? 8 : CoinLimit;
    public static bool IsClassicRaid(uint id) => IsRaidMap(id) || IsGuideMap(id);

    public static bool IsRaidMap(uint id) => id is >= 291100339u and <= 291100364u;
    public static bool IsGuideMap(uint id) => id is >= 5350u and <= 5358u;
    public static bool IsSoloMap(uint id) => id == 5346u;
    public static bool IsNormalSpaceMap(uint id) => id == 400000016u;
    public static bool IsCosmoFiendDungeon(uint id) => IsRaidMap(id) || IsGuideMap(id) || IsSoloMap(id) || IsNormalSpaceMap(id);
    public static bool IsBossDungeon(uint id) => id is 291100339u or 291100364u or 5356u or 5346u or 400000016u;

    public uint Id;
    internal RaidAdmission Admission;
    public bool Finished;
    public bool Failed;
    public DateTimeOffset StartedAt;
    public DateTimeOffset ExpiresAt;
    public readonly HashSet<uint> Cleared = new();
    public readonly Dictionary<uint, byte> Symbols = new();
    public int CoinsUsed;

    public int GuideType { get; }
    public uint FinalDungeon { get; private set; }
    private uint firstDungeon;
    private readonly Dictionary<uint, (uint Id, DateTimeOffset Until)> entered = new();
    private readonly HashSet<(uint Character,uint Dungeon)> credit = new();
    private readonly byte[] outposts=[0,1,2];
    private readonly byte[] barracks=[0,1,2];

    public CosmoFiendWarRun(uint leaderCharId, DateTimeOffset now, int guideType=0)
    {
        GuideType=guideType&1;
        // Assign the three PVF outpost and command centre variants once per run.
        Random.Shared.Shuffle(outposts);
        Random.Shared.Shuffle(barracks);
        Id = 0xCA0000u | (leaderCharId & 0xFFFFu);
        StartedAt = now;
        ExpiresAt = now.AddSeconds(TotalSeconds);
    }

    public void Tick(DateTimeOffset now)
    {
        if (Finished || Failed) return;
        if (now >= ExpiresAt) Failed = true;
    }

    public uint Remaining(DateTimeOffset now)
    {
        if (Finished || Failed) return 0;
        return (uint)Math.Clamp(Math.Ceiling((ExpiresAt - now).TotalSeconds), 0, TotalSeconds);
    }

    // Empty battlefields can be crossed. A live outpost or command centre cannot.
    // Both boss areas become available only after all three command centres fall.
    internal static bool StartReachable(uint id) => Reachable(id,null);
    private static bool Reachable(uint id,HashSet<uint> cleared)
    {
        if (id is 291100339 or 291100364)
            return cleared!=null && cleared.Contains(291100361) && cleared.Contains(291100362) && cleared.Contains(291100363);
        var reached=new HashSet<int> { 3,4,5 };
        bool more;
        do
        {
            more=false;
            foreach (var (d,a) in Areas)
            {
                if (!IsRaidMap(d) || a.Index>=30 || reached.Contains(a.Index) ||
                    !a.Neighbours.Any(reached.Contains)) continue;
                if (id==d) return true;
                if (a.Index is 19 or 21 or 23 or 27 or 28 or 29 && cleared?.Contains(d)!=true) continue;
                more|=reached.Add(a.Index);
            }
        } while (more);
        return false;
    }
    private bool GuideNext(uint id)
    {
        // Radar (type 0) and battery (type 1) are alternative paths. Only type 1
        // creates a fight in area 41. Both pass through 42 before the final room.
        ReadOnlySpan<uint> path=GuideType==0
            ? [5350,5351,5352,5353,5354,5358,5356]
            : [5350,5351,5352,5357,5354,5355,5358,5356];
        foreach (uint d in path) if (!Cleared.Contains(d)) return d==id;
        return false;
    }
    public bool CanEnter(uint id, DateTimeOffset now)
    {
        Tick(now);
        if (Finished || Failed || Cleared.Contains(id)) return false;
        if (IsGuideMap(id)) return (firstDungeon==0 || IsGuideMap(firstDungeon)) &&
            now<StartedAt.AddSeconds(GuideSeconds) && GuideNext(id);
        if (IsRaidMap(id)) return (firstDungeon==0 || IsRaidMap(firstDungeon)) && Reachable(id,Cleared);
        return IsSoloMap(id) && (firstDungeon==0 || firstDungeon==id);
    }
    public byte Maze(uint id)
    {
        if (IsGuideMap(id)) return (byte)GuideType;
        return id switch
        {
            291100353 => outposts[0], 291100355 => outposts[1], 291100357 => outposts[2],
            >=291100361 and <=291100363 => barracks[id-291100361],
            // No movement symbol identifying a different roaming enemy has arrived.
            _ => 0
        };
    }
    public SpecialDungeons.Layout Layout(uint id)
    {
        if (!Areas.TryGetValue(id,out var a)) return SpecialDungeons.Find(id);
        var cells=a.Mazes[Maze(id)];
        return new(id,cells[0],cells[^1],cells.Select((m,x)=>new SpecialDungeons.Room(m,(byte)x,0)).ToArray());
    }
    public (uint MapId,int Index) RoomAt(uint id,byte x,byte y)
    {
        if (!Areas.TryGetValue(id,out var area)) return Packets.RoomAt(id,x,y);
        var cells=area.Mazes[Maze(id)];
        return y==0 && x<cells.Length ? (cells[x],(int)x) : (0u,-1);
    }
    public bool Enter(uint id,uint character,DateTimeOffset now)
    {
        if (character==0 || !CanEnter(id,now)) return false;
        if (firstDungeon==0)
        {
            firstDungeon=id;
            if (IsGuideMap(id)) ExpiresAt=StartedAt.AddSeconds(GuideSeconds);
        }
        if (!entered.TryGetValue(character,out var old) || old.Id!=id)
            entered[character]=(id,Areas.TryGetValue(id,out var area) ? now.AddSeconds(area.Seconds) : ExpiresAt);
        return Inside(id,character,now);
    }
    // FIX-0011 7004. fiendwar_kr/fiendwar.etc: the attack starts at
    // 14/16/18. The three routes warn the base 5s before the last move.
    // Use real clear times, not the speed of a client or the number of map loads.
    private readonly Dictionary<int,double> clearedAt=new();
    internal bool BaseAlert { get; private set; }
    internal bool BaseDefended => !BaseAlert && Finished && !Failed &&
        Admission is {Paid:EntryCostItem,Paths:RaidPath.FiendWarRaid} &&
        clearedAt.ContainsKey(30) && clearedAt.ContainsKey(31);

    private void CheckBase(uint dungeon,DateTimeOffset now)
    {
        if (BaseAlert || Admission is not {Paid:EntryCostItem,Paths:RaidPath.FiendWarRaid} ||
            !Areas.TryGetValue(dungeon,out var area) || !IsRaidMap(dungeon)) return;
        double elapsed=(now-StartedAt).TotalSeconds;
        if (elapsed<0) { BaseAlert=true; return; }
        clearedAt.TryAdd(area.Index,elapsed);

        bool Reached(int[] route,int start,double at)
        {
            for (int i=start;i<route.Length;i++) {
                int cell=route[i];
                double end=at+(cell is 16 or 11 or 7 ? 130 : 100);
                if (i==route.Length-1) end-=5;
                if (clearedAt.TryGetValue(cell,out double won) && won>=at && won<end) return false;
                at=end;
            }
            return elapsed>=at;
        }
        bool Warned(int post,int centre,int[] route,int initial)
        {
            double stopped=clearedAt.GetValueOrDefault(post,double.PositiveInfinity);
            double fell=clearedAt.GetValueOrDefault(centre,double.PositiveInfinity);
            // The outpost sends the initial wave and then one per 300 s.
            for(double t=0;t<=elapsed && (t==0 || t<stopped);t+=300)
                if (Reached(route,initial,t)) return true;
            // When that outpost falls, its command centre sends replacements.
            for(double t=stopped+300;t<=elapsed && t<fell;t+=300)
                if (Reached(route,0,t)) return true;
            // A destroyed command centre restores and sends a wave at 720 s.
            for(double t=fell+720;t<=elapsed;t+=300)
                if (Reached(route,0,t)) return true;
            return false;
        }
        BaseAlert=Warned(19,27,[24,20,14,9,10,6],2) ||
            Warned(21,28,[25,16,11,7],1) || Warned(23,29,[26,22,18,13,12,8],2);
    }

    public void Leave(uint character) => entered.Remove(character);
    public bool Inside(uint id,uint character,DateTimeOffset now) =>
        entered.TryGetValue(character,out var entry) && entry.Id==id &&
        (Cleared.Contains(id) || now<entry.Until && CanEnter(id,now));
    public bool Credited(uint id,uint character) => credit.Contains((character,id));
    public bool MarkCleared(uint id,uint character,DateTimeOffset now)
    {
        if (!Inside(id,character,now) || !credit.Add((character,id))) return false;
        entered.Remove(character);
        if (!Cleared.Add(id)) return false;
        CheckBase(id,now);
        CoinsUsed=0;
        if (id is 5356 or 5346 || Cleared.Contains(291100339) && Cleared.Contains(291100364))
        {
            Finished=true;
            FinalDungeon=id;
        }
        return true;
    }
    public bool CompletedAt(uint dungeon) => Finished && !Failed && FinalDungeon==dungeon;

    public byte[] TimerPacket(DateTimeOffset now)
    {
        Tick(now);
        var p = new List<byte> { 0 };
        Wire.PutU32(p, 0);
        Wire.PutU32(p, (uint)Math.Max(0, ExpiresAt.ToUnixTimeSeconds()));
        Wire.PutU32(p, Remaining(now));
        return p.ToArray();
    }

    public static byte[] CostPacket(ushort charId, bool ready, long itemCount)
    {
        var p = new List<byte>();
        Wire.PutU32(p, 1);
        Wire.PutU16(p, charId);
        p.Add(ready ? (byte)1 : (byte)0);
        Wire.PutU16(p, (ushort)Math.Clamp(itemCount, 0, 65535));
        return p.ToArray();
    }

}
