#nullable enable
using System;
using System.Collections.Generic;
using System.Linq;
using Spawn = (ushort Actor,uint Code,byte Level,byte Type,byte Special,byte Ai);
using Room = FreshRoot.SpecialDungeons.Room;

namespace FreshRoot;

// 同版四套 Siroco_raid* 的 [random boss map] 优先于 [boss map] 占位坐标。
// 24 个地下城共用三套 [greed] 与 [coordinates]。每行四个值是出生 X/Y 和领主 X/Y。
internal sealed class SiroccoRandom
{
    private sealed record Plan(string[] Doors,(byte Sx,byte Sy,byte Bx,byte By)[] Pairs);
    private static readonly Plan Night=new(["BNNNE","BHHHE"],[
        (0,0,3,0),(0,0,3,1),(0,0,1,1),(0,0,2,1),
        (4,0,1,0),(4,0,1,1),(4,0,2,1),(4,0,3,1),
        (0,1,1,0),(0,1,2,0),(0,1,3,0),(0,1,3,1),
        (4,1,1,0),(4,1,2,0),(4,1,3,0),(4,1,1,1)]);
    private static readonly Plan Unconscious=new(["JNNM","DHHG"],[
        (0,0,3,0),(0,0,3,1),(0,0,2,1),(0,1,3,0),(0,1,3,1),(0,1,2,0)]);
    private static readonly Plan Conscious=new(["JNNM","LPPO","LPPO","DHHG"],[
        (0,0,3,0),(0,0,3,1),(0,0,3,2),(0,0,3,3),(0,0,0,3),(0,0,1,3),(0,0,2,3)]);

    private static (Plan? Plan,uint Boss) Rule(uint dungeon) => dungeon switch
    {
        100000236 => (Night,109011199),
        100000348 => (Night,109011825),
        100000392 or 100000452 => (Night,109012004),
        >=100000261 and <=100000264 => (Unconscious,109011164),
        >=100000359 and <=100000362 => (Unconscious,109011801),
        >=100000403 and <=100000406 or >=100000463 and <=100000466 => (Unconscious,109011980),
        100000272 => (Conscious,109011155),
        100000370 => (Conscious,109011797),
        100000414 or 100000474 => (Conscious,109011976),
        _ => (null,0)
    };
    internal static bool Applies(uint id) => Rule(id).Plan!=null;
    internal static SiroccoRandom? Current(GameSession s) =>
        s.SpecialRunKind==10 ? s.Sirocco?.RandomFloors.GetValueOrDefault(s.DungeonId) : null;

    private readonly Plan _plan;
    internal Room Start {get;}
    internal Room Boss {get;}
    private readonly Spawn[] _guards;
    internal uint Anchor {get;}

    internal SiroccoRandom(uint id)
    {
        var (plan,code)=Rule(id);
        _plan=plan ?? throw new ArgumentOutOfRangeException(nameof(id));
        var (sx,sy,bx,by)=_plan.Pairs[Random.Shared.Next(_plan.Pairs.Length)];
        var rooms=SpecialDungeons.Find(id).Rooms;
        Start=rooms.Single(r=>r.X==sx && r.Y==sy);
        Boss=rooms.Single(r=>r.X==bx && r.Y==by);
        Spawn[] native=Packets.BaseRoomMonsters(Boss.Id);
        // 这些 MAP 只有 [normal] 站位，按同版红玉随机领主的做法复用中间一处。
        // 保留所有小怪，补独立角色号。二次进房仍按原序过滤已击杀者。
        Anchor=(uint)(native.Length/2);
        Spawn leader=(checked((ushort)(native.Max(m=>m.Actor)+1)),code,135,3,0,255);
        _guards=[..native,leader];
    }

    internal Spawn[]? Guards(uint map) => map==Boss.Id ? _guards : null;

    internal bool CanMove(GameSession s,byte x,byte y)
    {
        if (s.Phase!="Dungeon" || s.SettlementStarted || s.Sirocco?.Failed!=false ||
            s.Sirocco.Cleared.Contains(s.DungeonId) || DateTimeOffset.UtcNow>=s.Sirocco.ExpiresAt ||
            y>=_plan.Doors.Length || x>=_plan.Doors[y].Length) return false;
        var here=SpecialDungeons.Find(s.DungeonId).Rooms.FirstOrDefault(r=>r.Id==s.MapId);
        if (here==null) return false;
        int a=_plan.Doors[here.Y][here.X]-'A', b=_plan.Doors[y][x]-'A';
        return (x-here.X,y-here.Y) switch {
            (1,0) => (a&1)!=0 && (b&4)!=0,
            (-1,0) => (a&4)!=0 && (b&1)!=0,
            (0,-1) => (a&2)!=0 && (b&8)!=0,
            (0,1) => (a&8)!=0 && (b&2)!=0,
            _ => false
        };
    }
}

public sealed partial class SiroccoRun
{
    // 在 C16 通过以后才生成。同一攻坚队各成员、回访和撤退重进共用同一对坐标。
    internal readonly Dictionary<uint,SiroccoRandom> RandomFloors=new();
    internal SiroccoRandom? PrepareRandom(uint id)
    {
        if (!SiroccoRandom.Applies(id)) return null;
        if (!RandomFloors.TryGetValue(id,out var floor)) RandomFloors.Add(id,floor=new SiroccoRandom(id));
        return floor;
    }
}
