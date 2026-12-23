// CN100 independent_drop.etc, source type 0. Called once per confirmed
// enemy death in RollStoryDrops' ordinary non-APC branch.
using System;
using System.Collections.Generic;

namespace FreshRoot;

public static partial class DungeonRewards
{
    internal static void AppendStoryStones(List<(long Item, long Count)> loot, uint dungeon,
        uint quest, uint map, ushort actor, uint monster, int difficulty, Random random)
    {
        if (difficulty is < 0 or > 4 || actor == 0 || loot.Count >= byte.MaxValue) return;

        bool stars = dungeon == 291100321;
        if (stars)
        {
            if ((quest, map, monster) is not (
                (6040, 292104952, 66482) or  // #1689–1690
                (6041, 292104956, 66483) or  // #1691–1692
                (6042, 292104960, 66481)))   // #1693–1694
                return;
        }
        else if (!StoryInvitationSource(dungeon, quest, map, monster)) return;

        // Read the active server placement. Quest rooms can replace an older
        // default room with the same map ID and a different actor number.
        if (NonCombatSlot(map, monster) || Packets.IsExtendedFriend(map, actor) ||
            !Packets.IsRoomBossActor(map, actor) ||
            !Packets.TryGetRoomMonster(map, actor, out uint code, out _, out byte passive) ||
            code != monster || passive != 0) return;

        // Same adaptation as batch 57: probability and amount share a column.
        if (stars)
        {
            ReadOnlySpan<int> stones = [1, 2, 3, 4, 1];
            Roll(10305821, 176500, stones[difficulty]);
            Roll(10305820, 73500, stones[difficulty]);
            return;
        }

        // The two 3330 rows have disjoint difficulties. Roll exactly one
        // of them. 3331 has its own five probabilities and amounts.
        ReadOnlySpan<int> invitations = [1, 2, 3, 4, 4];
        ReadOnlySpan<int> challenges = [1, 2, 3, 4, 2];
        ReadOnlySpan<int> challengeRates = [50000, 150000, 200000, 250000, 250000];
        Roll(3330, difficulty < 3 ? 300000 : 600000, invitations[difficulty]);
        Roll(3331, challengeRates[difficulty], challenges[difficulty]);

        void Roll(long item, int rate, int amount)
        {
            if (loot.Count >= byte.MaxValue) return;
            foreach (var prior in loot)
                if (prior.Item == item) return;
            if (random.Next(1_000_000) < rate)
                loot.Add((item, amount));
        }
    }

    private static bool StoryInvitationSource(uint dungeon, uint quest, uint map, uint monster) =>
        (dungeon, map, monster) switch
        {
            (93, 95177, 61267) => true,                                      // #35–37
            (70, 95191, 63024) or (7152, 311217, 63024) => true,            // #39–41
            (71, 95206, 63031) or (7152, 311224, 63031) => true,            // #42–44
            (72, 95220, 61277) or (7152, 311231, 61277) => true,            // #45–47
            (73, 95234, 61615) => true,                                      // #48–50
            (74, 91937, 61742) => quest == 3649,                             // #54–56
            (74, 95248, 61742) or (7152, 311238, 61742) => true,
            (75, 23391, 61614) or (7152, 311252, 61614) => true,            // #57–59
            (76, 95260, 62112) or (7152, 311259, 62112) => true,            // #60–62
            (77, 15269 or 15313, 62105) => true,                             // #63–65
            (101, 42111, 63045) or (7153, 311268, 63045) => true,           // #269–271
            (102, 42165, 61632) => true,                                     // #272–274
            (103, 42060, 64020) or (7153, 311282, 64020) => true,           // #275–277
            (104, 42009 or 400302, 61295) => true,                           // #278–280
            (190, 38136, 69711) or (7154, 311298, 69711) => true,           // #281–283
            (191, 38154, 69709) or (7154, 311305, 69709) => true,           // #284–286
            (192, 38167, 70034) or (7154, 311312, 70034) => true,           // #287–289
            (194, 38200, 70307) => true,                                     // #290–292
            (193, 38183, 70300) or (7154, 311326, 70300) => true,           // #296–298
            (195, 38214, 69717) => true,                                     // #299–301
            _ => false
        };
}
