namespace FreshRoot;

internal static partial class AdventureRules
{
    // Explicit [recommended level] in the 100CN .dgn records indexed by
    // list/dungeon.lst. Never turn a minimum or EXP basis into a range.
    internal static bool RecommendedDungeon(uint dungeon, int level) => dungeon switch
    {
        4000 => level is >= 25 and <= 86,
        11006 => level == 60,
        11007 => level is >= 65 and <= 70,
        5109 or 5110 or 5111 or 5112 => level is >= 86 and <= 88,
        5113 or 5114 => level == 86,
        100000002 or 100000151 => level is >= 96 and <= 100,
        // Use the 144 actual world-map 182 routes, not the numeric span:
        // there are unrelated maps and dungeons in the gaps.
        _ when StormLane.Is(dungeon) => level is >= 96 and <= 100,
        100000176 or 100000177 => level is >= 98 and <= 100,
        100000178 or 100000179 or 100000180 or 100000181 or 100000199 or
        100000209 or 100000210 or 100000211 or 100000212 or 100000214 or 100000215 or
        100000498 or 100000522 or 100000523 or 100000524 or 100000525 or
        100002511 or 100002512 => level == 100,
        _ => false
    };
}
