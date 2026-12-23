using System;

namespace FreshRoot;

// CN100 etc/dungeonspecialreward.etc [dungeon special reward add].
// Only group 0 is included. Each ordinary row awards one item.
// Resolve a roll once per eligible settlement. The caller owns the
// character / account limits, inventory transaction and receipt.
internal static class AdventureWeeklyRewards
{
    private readonly record struct Reward(int Item, int Weight);
    // Gent has a daily special reward and an adventure bonus but no column
    // in N706. Index 28 belongs only to the server's local daily ledger.
    internal const int Gent = 28;
    private static readonly Reward[] GentNormal = [new(10313357,85195),new(10313337,14805)];
    private static readonly Reward[] GentHard = [new(10313362,8191),new(10313348,1809)];

    // Order and weights are the raw PVF values. In particular the two
    // mines' rare entries come after the first 100000 points of weight.
    private static readonly Reward[] MineEasy =
        [new(10313359, 89215), new(10313339, 10785), new(490015898, 30)];
    private static readonly Reward[] MineHard =
        [new(10313364, 86815), new(10313350, 13185), new(490015899, 50)];
    private static readonly Reward[] MemoryEasy =
        [new(10313358, 89215), new(10313338, 10785), new(490015896, 30)];
    private static readonly Reward[] MemoryHard =
        [new(10313363, 86815), new(10313349, 13185), new(490015897, 50)];
    private static readonly Reward[] CryptEasy =
        [new(10313360, 929412), new(10313340, 70000), new(10313369, 588)];
    private static readonly Reward[] CryptHard =
        [new(10313365, 909265), new(10313351, 90000), new(10313371, 735)];
    private static readonly Reward[] TempleEasy =
        [new(10313361, 929412), new(10313341, 70000), new(10313370, 588)];
    private static readonly Reward[] TempleHard =
        [new(10313366, 909265), new(10313352, 90000), new(10313372, 735)];
    private static readonly Reward[] Revelation =
    [
        new(10319266, 3700), new(10318132, 2800), new(10319267, 2300),
        new(10318133, 505), new(10318134, 95), new(10318135, 100),
        new(10318136, 100), new(10318137, 100), new(10318138, 100),
        new(10318139, 100), new(10318140, 100)
    ];

    private static int Draw(Reward[] pool, JewelRewardRates jewel = default)
    {
        int total = 0;
        foreach (var row in pool) total = checked(total + jewel.Tickets((uint)row.Item,row.Weight));
        int roll = Random.Shared.Next(total);
        foreach (var row in pool)
        {
            int tickets = jewel.Tickets((uint)row.Item,row.Weight);
            if (roll < tickets) return row.Item;
            roll -= tickets;
        }
        throw new InvalidOperationException("Invalid weekly dungeon reward weights.");
    }

    internal static (int Column, int Limit, int Item, int Count, int Extra, int ExtraCount)
        Resolve(uint dungeon, int difficulty, int teamLevel, JewelRewardRates jewel = default)
    {
        // The C16 / N28 difficulty is an index into each dungeon's own
        // [difficulty level] slots. Do not shift it to a common 0/1 scale.
        switch (dungeon)
        {
            case 100000002 when difficulty is 0 or 1:
            {
                bool extra = teamLevel is >=15 and <=40;
                return (Gent,6,Draw(difficulty==0 ? GentNormal : GentHard),1,
                    extra ? 10313056 : 0,extra ? 3 : 0);
            }
            case 100000176 or 100000177 when difficulty is 1 or 2:
            {
                bool mine = dungeon == 100000176;
                var pool = mine
                    ? (difficulty == 1 ? MineEasy : MineHard)
                    : (difficulty == 1 ? MemoryEasy : MemoryHard);
                // [adventure level add reward] awards one extra extinction
                // crystal to teams Lv25..40 on these two dungeons only.
                bool extra = teamLevel is >= 25 and <= 40;
                return (mine ? 10 : 11, 3, Draw(pool,jewel), 1, extra ? 10313057 : 0, extra ? 1 : 0);
            }
            case 100000178 when difficulty is 2 or 3:
                return (12, 2, Draw(difficulty == 2 ? CryptEasy : CryptHard,jewel), 1, 0, 0);
            case 100000179 or 100000180 or 100000181 when difficulty is 2 or 3:
                return (13, 2, Draw(difficulty == 2 ? TempleEasy : TempleHard,jewel), 1, 0, 0);
            case 100000548 when difficulty == 1:
                // [dungeon account] gives the account's weekly cap.
                // The caller also checks the separate two entries per day.
                return (21, 6, Draw(Revelation), 1, 0, 0);
            case >= 400001010 and <= 400001016 when difficulty == 4:
                // [dungeon special reward count share] maps all seven to
                // 400001010. Each has a single different group-0 reward.
                return (26, 3, 490019551 + (int)(dungeon - 400001010u), 1, 0, 0);
            default:
                return default;
        }
    }
}

