#nullable enable
using System;
using System.Linq;
using System.Security.Cryptography;

namespace FreshRoot;

// CN 490023508 and 490025670 have identical transformation tables.
// Six [transformation input] groups share the same 16
// wrist / earring choices. All [transformation output] weights are 100.
// The wrist / earring input group has its own mixed-texture coat table in this PVF.
internal static class MythConversion
{
    internal const uint Box=490023507, Ticket=490023508, TreeTicket=490025670;
    internal static bool Supports(long item) => item is Ticket or TreeTicket;
    private static readonly uint[] Cloth =
    [
        100050897,100050898,100050899,100050912,100050900,100050901,
        100050902,100050913,100050903,100050904,100050905,100050914,
        100050906,100050907,100050908,100050915,100050909,100050910,
        100050911
    ];
    private static readonly uint[] Leather =
    [
        100060770,100060771,100060772,100060785,100060773,100060774,
        100060775,100060786,100060776,100060777,100060778,100060787,
        100060779,100060780,100060781,100060788,100060782,100060783,
        100060784
    ];
    private static readonly uint[] Light =
    [
        100070711,100070712,100070713,100070726,100070714,100070715,
        100070716,100070727,100070717,100070718,100070719,100070728,
        100070720,100070721,100070722,100070729,100070723,100070724,
        100070725
    ];
    private static readonly uint[] Heavy =
    [
        100080734,100080735,100080736,100080749,100080737,100080738,
        100080739,100080750,100080740,100080741,100080742,100080751,
        100080743,100080744,100080745,100080752,100080746,100080747,
        100080748
    ];
    private static readonly uint[] Plate =
    [
        100090536,100090537,100090538,100090551,100090539,100090540,
        100090541,100090552,100090542,100090543,100090544,100090553,
        100090545,100090546,100090547,100090554,100090548,100090549,
        100090550
    ];
    private static readonly uint[] Accessories =
    [
        100312842,100312843,100312844,100312845,100312846,100312847,
        100312848,100312849,100390336,100390337,100390338,100390339,
        100390340,100390341,100390342,100390343
    ];
    private static readonly uint[] MixedCoats =
    [
        100050897,100050898,100050899,100050912,100060773,100060774,
        100060775,100060786,100070717,100070718,100070719,100070728,
        100080743,100080744,100080745,100080752,100090548,100090549,
        100090550
    ];

    private static readonly uint[][] Coats = [Cloth,Leather,Light,Heavy,Plate];

    internal static uint Draw(uint source)
    {
        var coats=Accessories.Contains(source) ? MixedCoats : Coats.FirstOrDefault(pool=>pool.Contains(source));
        if (coats==null) return 0;
        // [except input item] applies before the roll. No Blade Song set
        // or other same-name substitute can enter through a level check.
        var choices=coats.Concat(Accessories).Where(id=>id!=source).ToArray();
        return choices.Length==34 ? choices[RandomNumberGenerator.GetInt32(choices.Length)] : 0;
    }

    internal static string? Options(uint item)
    {
        if (!EquipmentAdjustments.Data.Value.Myth.TryGetValue(item,out var pool) ||
            pool.Length is <1 or >5 || pool.Any(o=>o.Length==0)) return null;
        Span<byte> values=stackalloc byte[5];
        values.Clear();
        for (int i=0;i<pool.Length;i++)
            values[i]=pool[i][RandomNumberGenerator.GetInt32(pool[i].Length)];
        return Convert.ToHexString(values);
    }
}
