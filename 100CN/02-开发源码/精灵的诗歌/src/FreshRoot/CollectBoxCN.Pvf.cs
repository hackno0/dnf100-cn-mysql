#nullable enable
using System;
using System.Collections.Generic;
using System.Linq;
namespace FreshRoot;

// CN100 localization/collectbox/collectboxinfo.etc, collectboxbuffinfo.etc.
// The client draws the original grid. Empty cells stay in place here but
// never become candidates, inventory objects or occupied slots in N1018.
internal static class CollectBoxCN
{
    internal const byte Last=12;
    internal const byte Default=Last;
    internal static bool Valid(int group) => group is >=1 and <=Last;
    internal static bool Shared(int group) => group is >=10 and <=Last;
    internal readonly record struct Slot(int Item,byte Effect);
    private static readonly Slot[][] Layout =
    [
        [],
        // 1 SAO收集箱 · 5 × 3
        [new(10007322,1), new(10007327,2), new(10007332,2), new(10007323,1), new(10007328,2), new(10007333,2), new(10007324,1), new(10007329,2), new(10007334,2), new(10007325,1), new(10007330,2), new(10007335,2), new(10007326,1), new(10007331,2), new(10007336,2)],
        // 2 生肖之灵收集箱 · 4 × 3
        [new(10007548,3), new(10007549,3), new(10007550,3), new(10007551,3), new(10007552,3), new(10007553,3), new(10007554,3), new(10007555,3), new(10007556,3), new(10007557,3), new(10007558,3), new(10007559,3)],
        // 3 三国志收集箱 · 4 × 3
        [new(490000282,3), new(490000289,3), new(490000288,3), new(490000281,3), new(490000287,3), new(490000286,3), new(490000283,3), new(490000285,3), new(490000284,3), new(490000290,3), new(490000280,3), new(-1,3)],
        // 4 猎龙者收集箱 · 3 × 3
        [new(490003861,3), new(490003862,3), new(490003863,3), new(490003864,3), new(490003865,3), new(490003866,3), new(490003867,3), new(490003868,3), new(490003869,3)],
        // 5 兽人守护神 · 3 × 3
        [new(490007148,3), new(490007147,3), new(490007146,3), new(490007150,3), new(490007149,3), new(490007151,3), new(490007144,3), new(490007145,3), new(490007143,3)],
        // 6 天命英雄 · 3 × 3
        [new(490703256,3), new(490703264,3), new(490703257,3), new(490703261,3), new(490703258,3), new(490703263,3), new(490703260,3), new(490703262,3), new(490703259,3)],
        // 7 Re：从零开始的异世界生活 · 5 × 2
        [new(490703779,4), new(490703784,5), new(490703780,4), new(490703785,5), new(490703781,4), new(490703786,5), new(490703782,4), new(490703787,5), new(490703783,4), new(490703788,5)],
        // 8 使徒降临 · 3 × 3
        [new(490705309,6), new(490705314,6), new(490705310,6), new(490705307,6), new(490705306,6), new(490705308,6), new(490705312,6), new(490705313,6), new(490705311,6)],
        // 9 瓦尔哈拉 · 4 × 3
        [new(490705984,4), new(490705985,4), new(490705986,4), new(490705987,4), new(490705988,4), new(0,0), new(490705989,7), new(490705990,7), new(0,0), new(490705991,7), new(490705992,7), new(490705993,7)],
        // 10 永恒大陆 · 4 × 3
        [new(490708048,8), new(490708049,8), new(490708050,8), new(490708047,8), new(490708046,8), new(0,0), new(490708053,9), new(490708054,9), new(0,0), new(490708055,9), new(490708057,9), new(490708056,9)],
        // 11 仲夏晴天派对 · 4 × 3
        [new(490709189,10), new(490709193,10), new(490709190,10), new(490709191,10), new(490709192,10), new(0,0), new(490709194,11), new(490709195,11), new(0,0), new(490709196,11), new(490709198,11), new(490709197,11)],
        // 12 时空超越者 · 4 × 3
        [new(490710450,8), new(490710448,8), new(490710449,8), new(490710451,8), new(490710452,8), new(0,0), new(490710456,9), new(490710457,9), new(0,0), new(490710455,9), new(490710453,9), new(490710454,9)],
    ];

    private static readonly Dictionary<int,byte> Owners=Enumerable.Range(1,Last)
        .SelectMany(g=>Layout[g].Where(slot=>slot.Item>0).Select(slot=>(slot.Item,Group:(byte)g)))
        .ToDictionary(p=>p.Item,p=>p.Group);
    internal static byte Group(long item) =>
        item is >0 and <=int.MaxValue ? Owners.GetValueOrDefault((int)item) : (byte)0;
    internal static bool IsCard(int group) => group is 3 or 7;
    internal static bool StackOfThousand(long item) => Group(item) is 1 or 2 or 4 or 5 or 6 or 8 or 9 or 10 or 12;
    internal static int[] Ordered(byte group,IReadOnlySet<int> items) =>
        Layout[group].Where(p=>p.Item>0 && items.Contains(p.Item)).Select(p=>p.Item).ToArray();

    // The native window derives all panel values from the selected group and
    // item IDs. Never add them a second time to the character base-stat packet.
    internal readonly record struct Bonus(int Stats=0,int Attack=0,int Independent=0,
        int Element=0,int Resist=0,int Fame=0);
    private static readonly Bonus[] Effects =
    [
        default, new(6), new(12), new(Attack:8,Independent:12), new(10),
        new(Element:2), new(Attack:12,Independent:12), new(Element:2,Resist:2),
        new(Attack:10,Independent:10,Fame:15), new(10,Element:2,Fame:20),
        new(Attack:5,Independent:5,Fame:8), new(5,Element:1,Fame:10)
    ];

    internal static Bonus Benefits(byte selected,IReadOnlySet<int> items)
    {
        if (!Valid(selected)) return default;
        int stats=0,attack=0,independent=0,element=0,resist=0,fame=0;
        foreach (var slot in Layout[selected])
        {
            if (slot.Item<=0 || !items.Contains(slot.Item)) continue;
            var add=Effects[slot.Effect];
            stats+=add.Stats;
            attack+=add.Attack;
            independent+=add.Independent;
            element+=add.Element;
            resist+=add.Resist;
            fame+=add.Fame;
        }
        return new(stats,attack,independent,element,resist,fame);
    }
}
