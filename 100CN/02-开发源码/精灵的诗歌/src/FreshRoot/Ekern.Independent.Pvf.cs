#nullable enable
using System;
using System.Collections.Generic;
using System.Linq;

namespace FreshRoot;

internal static partial class Ekern
{
    // independent_drop.etc 1511..1606. All five chance columns agree.
    // Quantity columns are 1,2,3,4,1 throughout. MOD-0004: one unit
    // per successful roll for the solo route; do not multiply by difficulty.
    internal readonly record struct Roll(int SourceRow, uint Item, int Chance);
    private static readonly uint[] Gear =
    [
        100050809, 100100710, 100150679, 100200654, 100250673, 100060667, 100110653,
        100160594, 100210618, 100260634, 100070620, 100120612, 100170587, 100220587,
        100270584, 100080643, 100130624, 100180592, 100230592, 100280587, 100090447,
        100140442, 100190413, 100240420, 100290433, 100300958, 100312652, 100322545,
        100344909, 100353092, 100390032, 100050808, 100100709, 100150678, 100200653,
        100250672, 100060666, 100110652, 100160593, 100210617, 100260633, 100070619,
        100120611, 100170586, 100220586, 100270583, 100080642, 100130623, 100180591,
        100230591, 100280586, 100090446, 100140441, 100190412, 100240419, 100290432,
        100300957, 100312651, 100322544, 100344908, 100353091, 100390031, 100050810,
        100100711, 100150680, 100200655, 100250674, 100060668, 100110654, 100160595,
        100210619, 100260635, 100070621, 100120613, 100170588, 100220588, 100270585,
        100080644, 100130625, 100180593, 100230593, 100280588, 100090448, 100140443,
        100190414, 100240421, 100290434, 100300959, 100312653, 100322546, 100344910,
        100353093, 100390033
    ];

    private static Roll[] Independent(uint dungeon,uint map,uint monster,byte type) =>
        (dungeon,map,monster,type) switch
        {
            (5097, 74213, 107001853, 0) => new[]
            {
                new Roll(1511, 10161538, 1000000),
                new Roll(1512, 10161538, 1000000),
                new Roll(1513, 10161538, 500000),
                new Roll(1514, 10161538, 500000),
                new Roll(1515, 10161612, 450000),
                new Roll(1516, 0, 50000),
            },
            (5097, 74198, 107001862, 0) => new[]
            {
                new Roll(1517, 10161538, 1000000),
                new Roll(1518, 10161538, 1000000),
                new Roll(1519, 10161538, 500000),
                new Roll(1520, 10161538, 500000),
                new Roll(1521, 10161612, 450000),
                new Roll(1522, 0, 50000),
            },
            (5097, 74196, 107001861, 0) => new[]
            {
                new Roll(1523, 10161538, 1000000),
                new Roll(1524, 10161538, 1000000),
                new Roll(1525, 10161538, 500000),
                new Roll(1526, 10161538, 500000),
                new Roll(1527, 10161612, 450000),
                new Roll(1528, 0, 50000),
            },
            (5097, 74195, 107001723, 3) => new[]
            {
                new Roll(1529, 10161538, 1000000),
                new Roll(1530, 10161538, 1000000),
                new Roll(1531, 10161538, 1000000),
                new Roll(1532, 10161538, 1000000),
                new Roll(1533, 10161538, 500000),
                new Roll(1534, 10161538, 500000),
                new Roll(1535, 10161612, 1000000),
                new Roll(1536, 10161612, 550000),
                new Roll(1537, 0, 50000),
                new Roll(1538, 0, 50000),
            },
            (5097, 74200, 107001722, 0) => new[]
            {
                new Roll(1539, 10161538, 1000000),
                new Roll(1540, 10161538, 1000000),
                new Roll(1541, 10161538, 500000),
                new Roll(1542, 10161538, 500000),
                new Roll(1543, 10161612, 450000),
                new Roll(1544, 0, 50000),
            },
            (5097, 74201, 107001831, 0) => new[]
            {
                new Roll(1545, 10161538, 1000000),
                new Roll(1546, 10161538, 1000000),
                new Roll(1547, 10161538, 500000),
                new Roll(1548, 10161538, 500000),
                new Roll(1549, 10161612, 450000),
                new Roll(1550, 0, 50000),
            },
            (5097, 74202, 107001851, 0) => new[]
            {
                new Roll(1551, 10161538, 1000000),
                new Roll(1552, 10161538, 1000000),
                new Roll(1553, 10161538, 500000),
                new Roll(1554, 10161538, 500000),
                new Roll(1555, 10161612, 450000),
                new Roll(1556, 0, 50000),
            },
            (5097, 74203, 107001724, 3) => new[]
            {
                new Roll(1557, 10161538, 1000000),
                new Roll(1558, 10161538, 1000000),
                new Roll(1559, 10161538, 1000000),
                new Roll(1560, 10161538, 1000000),
                new Roll(1561, 10161538, 500000),
                new Roll(1562, 10161538, 500000),
                new Roll(1563, 10161612, 1000000),
                new Roll(1564, 10161612, 550000),
                new Roll(1565, 0, 50000),
                new Roll(1566, 0, 50000),
            },
            (5098, 300006, 107002528, 0) => new[]
            {
                new Roll(1567, 10161538, 1000000),
                new Roll(1568, 10161538, 1000000),
                new Roll(1569, 10161538, 500000),
                new Roll(1570, 10161538, 500000),
                new Roll(1571, 10161612, 450000),
                new Roll(1572, 0, 50000),
            },
            (5098, 300003, 107001863, 0) => new[]
            {
                new Roll(1573, 10161538, 1000000),
                new Roll(1574, 10161538, 1000000),
                new Roll(1575, 10161538, 500000),
                new Roll(1576, 10161538, 500000),
                new Roll(1577, 10161612, 450000),
                new Roll(1578, 0, 50000),
            },
            (5098, 300004, 107001864, 0) => new[]
            {
                new Roll(1579, 10161538, 1000000),
                new Roll(1580, 10161538, 1000000),
                new Roll(1581, 10161538, 500000),
                new Roll(1582, 10161538, 500000),
                new Roll(1583, 10161612, 450000),
                new Roll(1584, 0, 50000),
            },
            (5098, 300005, 107002527, 0) => new[]
            {
                new Roll(1585, 10161538, 1000000),
                new Roll(1586, 10161538, 1000000),
                new Roll(1587, 10161538, 500000),
                new Roll(1588, 10161538, 500000),
                new Roll(1589, 10161612, 450000),
                new Roll(1590, 0, 50000),
            },
            (5098, 300002, 107001865, 3) => new[]
            {
                new Roll(1591, 10161538, 1000000),
                new Roll(1592, 10161538, 1000000),
                new Roll(1593, 10161538, 1000000),
                new Roll(1594, 10161538, 1000000),
                new Roll(1595, 10161538, 500000),
                new Roll(1596, 10161538, 500000),
                new Roll(1597, 10161612, 1000000),
                new Roll(1598, 10161612, 550000),
                new Roll(1599, 0, 50000),
                new Roll(1600, 0, 50000),
            },
            (5098, 300002, 70358, 0) => new[]
            {
                new Roll(1601, 10161538, 1000000),
                new Roll(1602, 10161538, 1000000),
                new Roll(1603, 10161612, 1000000),
                new Roll(1604, 10161612, 1000000),
                new Roll(1605, 10161612, 1000000),
                new Roll(1606, 10161612, 1000000),
            },
            _ => Array.Empty<Roll>()
        };

    // These are independent ground drops. PO 53764, mission rewards
    // and the result card never enter this function.
    internal static void AppendIndependentSingle(GameSession s,ushort actor,uint code,byte type,
        List<(long Item,long Count)> loot,Random random)
    {
        if (s.Phase!="Dungeon" || s.Selected==null || s.Selected.AccountId!=s.Account ||
            !OnRoute(s) || s.EkernEntry == Guid.Empty || s.SettlementStarted ||
            s.SettlementPublished || s.DungeonDifficulty != 2 ||
            !s.ActiveDungeonRoute!.Rooms.Any(room => room.Id == s.MapId) ||
            !Packets.BaseRoomMonsters(s.MapId).Any(a =>
                a.Item1 == actor && a.Item2 == code && a.Item4 == type) ||
            (s.KilledByMap.TryGetValue(s.MapId,out var dead) && dead.Contains(actor))) return;
        foreach (var row in Independent(s.DungeonId,s.MapId,code,type))
        {
            // Repeated rows are original independent pulls, never extra C39 calls.
            if (loot.Count>=byte.MaxValue)return;
            if (random.Next(1_000_000) >= row.Chance) continue;
            uint item = row.Item == 0 ? Gear[random.Next(Gear.Length)] : row.Item;
            loot.Add((item,1));
        }
    }
}
