using System;
using System.Collections.Generic;

namespace FreshRoot;

public static partial class DungeonRewards
{
    // CN100 *_challenge.dgn -> room MAP -> [is named monster] MOB.
    // The hidden temple layout only has a boss. The guards prevent
    // a reused monster id from awarding materials outside its room.
    private static bool ChallengeNamed(uint dungeon, uint map, uint code) =>
        (dungeon, map, code) switch
        {
            (100000199, 100000542, 109010885) or (100000199, 100000545, 109010886) => true,
            (100000209, 100000520, 109011076) or (100000209, 100000522, 109011075) => true,
            (100000210, 100000527, 109011078) or (100000210, 100000529, 109011075) => true,
            (100000212, 100000553, 107002234) or (100000212, 100000557, 107002230)
                or (100000212, 100000559, 107002232) => true,
            (100000214, 100000568 or 100000593 or 100000618, 109010888)
                or (100000214, 100000566 or 100000603, 109010889)
                or (100000214, 100000591 or 100000601 or 100000620, 109011079) => true,
            (100000215, 100000625 or 100000632 or 100000639 or 100000646, 109011086)
                or (100000215, 100000628 or 100000635 or 100000642 or 100000649, 109011087) => true,
            _ => false
        };

    // Regular dungeons have different C16 difficulties and don't preview
    // the challenge crystal. Their special card cap is handled separately.
    private static bool RegularMineEnemy(uint dungeon, uint map, uint code, int difficulty, bool boss)
    {
        if (dungeon == 100000002)
            return difficulty is 0 or 1 && boss && code == 109009964 &&
                map is 100000042 or 100000045 or 100000069 or 100000074;
        if (dungeon is 100000176 or 100000177)
        {
            if (difficulty is not (1 or 2)) return false;
            if (boss) return (dungeon, map, code) is
                (100000176, 100000364, 109010704) or (100000177, 100000383, 107002219 or 107002221 or 107002223);
            return (dungeon, map, code) is
                (100000176, 100000359 or 100000461 or 100000468 or 100000475, 109010714) or
                (100000176, 100000362 or 100000464 or 100000471 or 100000478, 109010715) or
                (100000177, 100000387, 107002222) or (100000177, 100000391, 107002218) or
                (100000177, 100000393, 107002220);
        }
        if (difficulty is not (2 or 3)) return false;
        if (boss) return MineBossLists(dungeon, map, code) == 1;
        return (dungeon, map, code) is
            (100000178, 100000012, 109010642) or (100000178, 100000015, 109010643) or
            (100000179, 100000367, 109010753) or (100000179, 100000369, 109010730) or
            (100000180, 100000374, 109010779) or (100000180, 100000376, 109010730);
    }

    internal static void AppendMineFieldItems(List<(long Item, long Count)> loot,
        uint dungeon, uint map, uint code, int difficulty, bool boss, Random random)
    {
        if (dungeon <= 100000181)
        {
            if (!RegularMineEnemy(dungeon, map, code, difficulty, boss)) return;
            // Estimated field rates. Normal Ghent only lists guide stones.
            if (random.Next(5) == 0) loot.Add((10312874, 1));
            if (dungeon != 100000002 && random.Next(10) == 0) loot.Add((10312876, 1));
            return;
        }
        if (difficulty is not (0 or 1)) return;
        if (boss ? MineBossLists(dungeon, map, code) != 2 : !ChallengeNamed(dungeon, map, code)) return;

        // The preview lists the items, not server rates. Single-player
        // estimates, independent of paid cards and daily bonus counts.
        if (random.Next(4) == 0) loot.Add((10312876, 1));
        if (random.Next(4) != 0) loot.Add((random.Next(10) < 7 ? 10312874 : 10312873, 1));

        // 80/1 and 78/2 contain the same 198 normal epics, each weight
        // 12500. Split the expected epic yield across the 3 Memory bosses.
        // Designs, tradable products and legendaries stay in their own rows.
        if (boss && random.Next(dungeon == 100000212 ? 300 : 100) == 0)
            loot.Add((RollWisdomEquipment(mythic: false), 1));
    }
}
