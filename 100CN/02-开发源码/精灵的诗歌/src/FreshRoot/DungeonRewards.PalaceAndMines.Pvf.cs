// CN100 independent_drop.etc #1706..1726. Keep these two independent
// rolls separate from the result cards and the limited daily rewards.
using System;
using System.Collections.Generic;

namespace FreshRoot;

public static partial class DungeonRewards
{
    // The lists are equiprobable within a row: every weight is 100.
    private static readonly long[] MineLegendaries =
    [
        100140512, 100190483, 100240490, 100290503, 100090517, 100100791, 100050890,
        100150761, 100200735, 100250753, 100170659, 100220659, 100270656, 100070692,
        100120684, 100230667, 100130696, 100280659, 100080715, 100180664, 100110738,
        100160678, 100260718, 100060751, 100210702, 100140511, 100190482, 100240489,
        100290502, 100090516, 100100790, 100050889, 100150760, 100200734, 100250752,
        100170658, 100220658, 100270655, 100070691, 100120683, 100230666, 100130695,
        100280658, 100080714, 100180663, 100110737, 100160677, 100260717, 100060750,
        100210701, 100301123, 100312833, 100322712, 100345239, 100353400, 100390327,
        400310335, 400300336, 400320339
    ];

    // MAP and boss code must both match. The three Memory bosses
    // have different independent rows but share one boss room.
    private static int MineBossLists(uint dungeon, uint map, uint monster) =>
        (dungeon, map, monster) switch
        {
            (100000178, 100000016, 109010644) => 1,
            (100000179, 100000371, 109010778) => 1,
            (100000180, 100000372, 109010729) => 1,
            (100000181, 100000379, 109010778) => 1,
            (100000199, 100000546, 109010887) => 2,
            (100000209, 100000524, 109011077) => 2,
            (100000210, 100000525, 109011074) => 2,
            (100000211, 100000532, 109011077) => 2,
            (100000212, 100000549, 107002231) => 2,
            (100000212, 100000549, 107002233) => 2,
            (100000212, 100000549, 107002235) => 2,
            (100000214, 100000573, 109011084) => 2,
            (100000214, 100000586, 109011084) => 2,
            (100000214, 100000610, 109011084) => 2,
            (100000214, 100000611, 109011084) => 2,
            (100000214, 100000652, 109011080) => 2,
            (100000214, 100000653, 109011080) => 2,
            (100000214, 100000654, 109011080) => 2,
            (100000214, 100000655, 109011080) => 2,
            (100000215, 100000651, 109011085) => 2,
            _ => 0
        };

    // The STK outputs match the order of every [replace list].
    private static readonly (long Recipe, long Product)[] MineProducts =
    [
        (10313442, 100322784),
        (10313443, 100390407),
        (10313444, 100170687),
        (10313445, 100345311),
        (10313446, 100345345),
        (10313447, 100345346),
        (10313448, 100345347),
        (10313449, 100345348),
    ];

    internal static void AppendMineBossItems(List<(long Item, long Count)> loot,
        uint dungeon, uint map, uint code, int difficulty, Random random)
    {
        int lists = MineBossLists(dungeon, map, code);
        if (lists == 0 || (lists == 1 && difficulty is not (2 or 3)) ||
            (lists == 2 && difficulty is not (0 or 1))) return;
        if (random.Next(1_000_000) < 300)
            loot.Add((MineLegendaries[random.Next(MineLegendaries.Length)], 1));

        // Difficulty_Challenge_Custom_1 / _2. DGN preview 10314859
        // changes to 10317418 in stage 2. Replace, never roll both.
        if (lists != 2 || random.Next(1_000_000) >= 40) return;
        var pick = MineProducts[random.Next(MineProducts.Length)];
        loot.Add((difficulty == 1 ? pick.Product : pick.Recipe, 1));
    }
}
