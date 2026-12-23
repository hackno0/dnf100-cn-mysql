using System;
using System.Collections.Generic;
using System.Linq;

namespace FreshRoot;

// CN100 live/event/chn/2022/0421_growth_booster/{dungeon,map}.
// 房间按行进顺序列出。怪物顺序即 .map 的固定摆放顺序，坐标由客户端按序号取。
internal static class GrowthDungeons
{
    internal sealed record Room(uint Map, byte X, byte Y, params uint[] Monsters);
    internal sealed record Route(uint Dungeon, byte Maze, Room Start, Room Middle, Room Boss)
    {
        internal Room[] Rooms { get; } = [Start, Middle, Boss];
        internal void ApplyInfo(byte[] info)
        {
            info[7] = Maze;
            info[8] = Boss.X;
            info[9] = Boss.Y;
        }
    }
    internal sealed record Run(int Character, Route Path);
    internal sealed record Rule(int Fame, int DailyLimit, params Route[] Routes);

    // 名望和账号每日入场上限见 FIX-0009/成长支援司令部-百鬼与四图依据.md。
    internal static readonly Dictionary<uint, Rule> Rules = new()
    {
        [400002101] = new(5000, 10, new Route(400002101, 0,
            new(400006463, 0, 0),
            new(400006462, 1, 0, 109012179, 109012179, 109012179, 109012171, 109012171, 109012171),
            new(400006461, 2, 0, 407004380))),
        [400002102] = new(5000, 10,
            new Route(400002102, 0,
                new(400006460, 0, 0),
                new(400006459, 1, 0, 109012700, 109012700, 109012700, 109012700, 109012700,
                    109012700, 109012700, 109012700, 109012700),
                new(400006458, 2, 0, 407004381)),
            new Route(400002102, 1,
                new(400006457, 0, 0),
                new(400006456, 1, 0, 109012700, 109012700, 109012700, 109012700, 109012700,
                    109012700, 109012700, 109012700),
                new(400006455, 2, 0, 407004382))),
        [400002103] = new(9300, 5, new Route(400002103, 0,
            new(400006454, 0, 0),
            new(400006453, 0, 1, 109012017, 109012018, 109012019, 109012017, 109012017, 109012018),
            new(400006452, 0, 2, 407004383))),
        [400002104] = new(10000, 5, new Route(400002104, 0,
            new(400006451, 2, 0),
            new(400006450, 1, 0, 109013005, 109013005, 109013005, 109013005, 109013005),
            new(400006449, 0, 0, 407004384)))
    };
}

public static partial class Packets
{
    private static void LoadGrowthDungeonRooms()
    {
        foreach (var path in GrowthDungeons.Rules.Values.SelectMany(r => r.Routes))
        {
            // 每条路线独立分配战斗对象，避免上一房间延迟上报的击杀命中领主。
            ushort actor = 402;
            foreach (var room in path.Rooms)
            {
                byte type = room.Map == path.Boss.Map ? (byte)3 : (byte)0;
                StartMapRooms[room.Map] = (room.X, room.Y, room.Monsters.Select(code =>
                    (actor++, code, (byte)135, type, (byte)0, byte.MaxValue)).ToArray());
            }
        }
    }
}
