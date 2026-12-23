// CN100 etc/disjoint.etc and character/expertjob/disjointer.exj.
// Generated from the original rows by FIX-0005/26-整理分解材料.py.
using System;
using System.Collections.Generic;

namespace FreshRoot;

internal static class DisassemblyMaterials
{
    private static readonly uint[][] Regular = [
        [],
        [3033, 3034, 3035, 3036],
        [3166],
        [3167],
        [],
        [3229],
        [3332],
        [],
    ];
    private static readonly uint[] Soul = [10100115, 10100116, 10099773, 10099774, 10158124, 0, 10099775, 490023249];
    private static readonly HashSet<uint> ExcludedSouls = [
        100300734, 100312426, 100322295, 101000718, 101000726, 101010854, 101010862, 101020664,
        101020672, 101030731, 101030739, 101040483, 101040491, 102000503, 102000511, 102010567,
        102010575, 102020473, 102020481, 102030475, 102030483, 102040538, 102040546, 104000539,
        104000547, 104010525, 104010533, 104020523, 104020531, 104030527, 104030535, 104040543,
        104040551, 106000488, 106000496, 106010516, 106010524, 106020561, 106020569, 106030593,
        106030601, 106040460, 106040468, 108000456, 108000464, 108010426, 108010434, 108020410,
        108020418, 108030460, 108030468, 108040414, 108040422, 109000469, 109000477, 109010430,
        109010438, 109030322, 109030330, 109040305, 109040313, 114000219, 114000227, 114010198,
        114010206, 114020096, 114020114, 114030096, 114030106, 116000113, 116000125, 116010104,
        116010115, 116020096, 116020114, 116030125, 116030144,
    ];

    // All eleven machine ranks use these groups for normal equipment.
    private static readonly int[] OwnerGroup = [0, 1, 2, 3, 0, 5, 7, 0];
    private static readonly (int Group,int Min,int Max,uint Item,int Weight)[] OwnerRewards = [
        (1, 0, 200, 3033, 2500),
        (1, 0, 200, 3034, 2500),
        (1, 0, 200, 3035, 2500),
        (1, 0, 200, 3036, 2500),
        (2, 0, 200, 3166, 10000),
        (3, 0, 200, 3167, 5000),
        (3, 0, 200, 3262, 5000),
        (5, 0, 66, 3228, 10000),
        (5, 67, 200, 3300, 10000),
        (7, 0, 200, 3332, 5000),
        (7, 0, 200, 3262, 5000),
    ];

    internal static uint SoulOf(uint item, int rarity) =>
        rarity >= 0 && rarity < Soul.Length && !ExcludedSouls.Contains(item) ? Soul[rarity] : 0;

    internal static uint Extra(int rarity, int level, bool ownMachine, Random random)
    {
        if (rarity < 0 || rarity >= Regular.Length) return 0;
        if (!ownMachine)
        {
            var items = Regular[rarity];
            return items.Length switch { 0 => 0, 1 => items[0], _ => items[random.Next(items.Length)] };
        }
        int group = OwnerGroup[rarity];
        if (group == 0) return 0;
        int roll = random.Next(10000);
        foreach (var r in OwnerRewards)
            if (r.Group == group && level >= r.Min && level <= r.Max && (roll -= r.Weight) < 0)
                return r.Item;
        return 0;
    }
}
