// CN100 independent_drop.etc, type 0. Only real monster placements from
// FIX-0001 / 独立掉落变数量106行.tsv. The comments identify original rule numbers.
using System;
using System.Collections.Generic;

namespace FreshRoot;

public static partial class DungeonRewards
{
    internal static bool IsStoryFragment(long item) => item is 3229 or 3300;

    // Call once from RollStoryDrops, inside the ordinary story/circulation
    // branch after the C39 death, scene removal, item and non-APC checks.
    internal static void AppendStoryFragments(List<(long Item, long Count)> loot, uint map,
        uint monster, int difficulty, Random random)
    {
        if (difficulty is < 0 or > 4 || NonCombatSlot(map, monster)) return;
        var fragment = StoryFragmentAt(monster, map);
        RollStoryFragment(loot,fragment,difficulty,random);
    }

    private static void RollStoryFragment(List<(long Item, long Count)> loot,StoryItem fragment,
        int difficulty,Random random)
    {
        if (fragment.Id == 0 || difficulty is <0 or >4 || loot.Count>=byte.MaxValue) return;
        foreach (var drop in loot)
            if (drop.Item == fragment.Id) return;

        if (random.Next(1_000_000) >= fragment.Rate(difficulty)) return;
        // Local adaptation: use the same column for amount and probability.
        // The 37 monster rows and the hostile Babylon row have the same five amounts.
        ReadOnlySpan<int> amounts = [1, 3, 5, 8, 4];
        loot.Add((fragment.Id, amounts[difficulty]));
    }

    // StoryItem and NonCombatSlot come from DungeonRewards.StoryIndependent.Pvf.cs.
    // Storm Lane has its own loot path and never calls the ordinary branch.
    private static StoryItem StoryFragmentAt(uint monster, uint map) => (monster, map) switch
    {
        (66315, 92207 or 95148) => new(3229, 300000, 400000, 500000, 600000, 600000), // #8
        (61112, 95137 or 311136) => new(3229, 300000, 400000, 500000, 600000, 600000), // #9
        (61710, 92258 or 95125 or 311143) => new(3229, 300000, 400000, 500000, 600000, 600000), // #11
        (61236, 22443 or 311150) => new(3229, 300000, 400000, 500000, 600000, 600000), // #14
        (61458, 21339 or 311164) => new(3300, 150000, 200000, 250000, 300000, 300000), // #22
        (61804, 21339 or 311164) => new(3300, 150000, 200000, 250000, 300000, 300000), // #23
        (61013, 21360 or 311171) => new(3300, 300000, 400000, 500000, 600000, 600000), // #24
        (61150, 21428 or 100000099) => new(3300, 300000, 400000, 500000, 600000, 600000), // #25
        (61192, 20310 or 20311 or 20312 or 20314 or 20315 or 20316 or 57878 or 311180 or 100000104) => new(3300, 300000, 400000, 500000, 600000, 600000), // #26
        (61194, 20313 or 20317 or 20332) => new(3300, 300000, 400000, 500000, 600000, 600000), // #27
        (61223, 20329 or 20330 or 20331 or 20336 or 20337 or 20338 or 311187) => new(3300, 300000, 400000, 500000, 600000, 600000), // #28
        (66311, 91299) => new(3300, 300000, 400000, 500000, 600000, 600000), // #33
        (61267, 95177) => new(3300, 300000, 400000, 500000, 600000, 600000), // #38
        (61103, 53363) => new(3229, 300000, 400000, 500000, 600000, 600000), // #66
        (61328, 13421 or 36217 or 311009) => new(3229, 300000, 400000, 500000, 600000, 600000), // #67
        (69008, 8514 or 8553 or 55078 or 55086) => new(3229, 300000, 400000, 500000, 600000, 600000), // #341
        (69009, 8554 or 55064) => new(3229, 300000, 400000, 500000, 600000, 600000), // #342
        (63525, 10212 or 10216 or 55147 or 55169 or 57979) => new(3229, 300000, 400000, 500000, 600000, 600000), // #343
        (64070, 10308 or 10321 or 10323 or 10324 or 55202 or 55206) => new(3229, 75000, 100000, 125000, 150000, 150000), // #344
        (64068, 10308 or 10321 or 10323 or 10324 or 55206) => new(3229, 75000, 100000, 125000, 150000, 150000), // #345
        (64067, 10308 or 10321 or 10323 or 10324 or 55206) => new(3229, 75000, 100000, 125000, 150000, 150000), // #346
        (64069, 10308 or 10321 or 10323 or 10324 or 55206) => new(3229, 75000, 100000, 125000, 150000, 150000), // #347
        (69567, 14229 or 14288 or 55310 or 55347) => new(3229, 100000, 133333, 166666, 200000, 200000), // #348
        (69568, 14229 or 14288 or 55347) => new(3229, 100000, 133333, 166666, 200000, 200000), // #349
        (69569, 14229 or 14288 or 55347) => new(3229, 100000, 133333, 166666, 200000, 200000), // #350
        (65630, 14281) => new(3229, 300000, 400000, 500000, 600000, 600000), // #351
        (69564, 14284 or 55332) => new(3229, 300000, 400000, 500000, 600000, 600000), // #352
        (69561, 14278 or 55338) => new(3229, 300000, 400000, 500000, 600000, 600000), // #353
        (69548, 14352 or 55403) => new(3229, 150000, 200000, 250000, 300000, 300000), // #354
        (69549, 14352 or 55403) => new(3229, 150000, 200000, 250000, 300000, 300000), // #355
        (69543, 14257 or 14358 or 92076 or 92086) => new(3229, 300000, 400000, 500000, 600000, 600000), // #356
        (69550, 14347 or 55388 or 92112 or 655914) => new(3229, 300000, 400000, 500000, 600000, 600000), // #357
        (69019, 14304) => new(3229, 300000, 400000, 500000, 600000, 600000), // #358
        (65637, 14314 or 55481) => new(3229, 300000, 400000, 500000, 600000, 600000), // #359
        (69537, 10423 or 55603) => new(3229, 300000, 400000, 500000, 600000, 600000), // #360
        (69536, 10411 or 55561) => new(3229, 300000, 400000, 500000, 600000, 600000), // #361
        (64057, 14198 or 58435) => new(3229, 300000, 400000, 500000, 600000, 600000), // #362
        _ => default
    };
}
