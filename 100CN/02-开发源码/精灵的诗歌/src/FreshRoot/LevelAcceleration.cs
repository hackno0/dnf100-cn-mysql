using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;

namespace FreshRoot;

// FIX-0009：etc/levelacceleration/levelacceleration.etc 的 [dungeon list by level]、
// [dungeon clear exp]。房间、门、难度、疲劳取 Dungeon/Levelacc/*.dgn，地图编号
// 经本版 list/map.lst 映射后按 .map 原顺序读取。与 Blade_Scenario、满级资源图独立。
internal static class LevelAcceleration
{
    internal sealed record Room(uint Map, byte X, byte Y, byte Exits, uint[] Monsters,
        int[] BossSlots, int[] Teams);
    internal sealed record Route(uint Dungeon, int[] Levels, uint ClearExp, byte Basis, byte Difficulty,
        int Fatigue, uint Start, uint Boss, Room[] Rooms)
    {
        internal void ApplyInfo(byte[] info)
        {
            var boss = Rooms.Single(r => r.Map == Boss);
            info[7] = 0;
            info[8] = boss.X;
            info[9] = boss.Y;
        }
    }

    internal sealed record Run(int Character, Route Route);
    private static readonly Lazy<Dictionary<uint, Route>> Table = new(() =>
    {
        using var data = typeof(LevelAcceleration).Assembly
            .GetManifestResourceStream("FreshRoot.level-acceleration.json")
            ?? throw new InvalidOperationException("缺少本版成长加速地下城配置");
        return JsonSerializer.Deserialize<Route[]>(data)!.ToDictionary(x => x.Dungeon);
    });

    internal static IEnumerable<Route> Routes => Table.Value.Values;
    internal static Route? Find(uint dungeon) => Table.Value.GetValueOrDefault(dungeon);

    // [greed] 的 A..P 对应四向门位，按左右上下双向核对。原文地图顺序不一定是行进顺序。
    internal static bool Connected(Room from, Room to) => (to.X - from.X, to.Y - from.Y) switch
    {
        (1, 0) => (from.Exits & 1) != 0 && (to.Exits & 4) != 0,
        (-1, 0) => (from.Exits & 4) != 0 && (to.Exits & 1) != 0,
        (0, -1) => (from.Exits & 2) != 0 && (to.Exits & 8) != 0,
        (0, 1) => (from.Exits & 8) != 0 && (to.Exits & 2) != 0,
        _ => false
    };
}

public static partial class Packets
{
    private static void LoadAccelerationRooms()
    {
        foreach (var path in LevelAcceleration.Routes)
        {
            ushort nextActor = 402;
            foreach (var room in path.Rooms)
            {
                var actors = new long[room.Monsters.Length][];
                var enemies = new List<int>();
                var teams = new Dictionary<int, uint>();
                var positions = new Dictionary<int, uint>();
                for (int i = 0; i < room.Monsters.Length; i++)
                {
                    ushort actor = nextActor++;
                    actors[i] = [actor, room.Monsters[i], path.Basis, room.BossSlots.Contains(i) ? 3 : 0, 0, 255];
                    positions[actor] = (uint)i;
                    if (room.Teams.Length > i) teams[actor] = (uint)room.Teams[i];
                    // 显式分队时 0 队为同行者。无 [monster team] 的普通摆怪均按敌人处理。
                    if (room.Teams.Length <= i || room.Teams[i] != 0) enemies.Add(actor);
                }
                ExtendedQuestRooms.Value[room.Map] = new ExtendedRoom(room.Map, room.X, room.Y,
                    actors, enemies.ToArray(), Teams: teams, Indexes: positions);
                StartMapRooms[room.Map] = (room.X, room.Y, actors.Select(m =>
                    ((ushort)m[0], (uint)m[1], (byte)m[2], (byte)m[3], (byte)m[4], (byte)m[5])).ToArray());
            }
        }
    }
}
