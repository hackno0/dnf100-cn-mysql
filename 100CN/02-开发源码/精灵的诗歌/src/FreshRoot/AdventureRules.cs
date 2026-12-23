#nullable enable
using System;
using System.Collections.Generic;
using System.Linq;

namespace FreshRoot;

internal readonly record struct AdventureProgress(int Level, ulong Experience, ulong Next, ulong Capsule,
    int Points, ulong PointUnits, int Glory = 0, int Coins = 0, AradMaterials Materials = default);
internal enum ShopEffect { Level, QuestExp, Awakening, Slot }
internal sealed record ShopItem(int Item, int Level, int Price, int Limit, int Min, int Max,
    int Days, int Cooldown, ShopEffect Effect, uint StartQuest, uint EndQuest);

internal static partial class AdventureRules
{
    // The table is indexed by the level being entered. Only the first 40
    // levels are open in this PVF, even though it has further rows.
    internal static AdventureProgress Resolve(ulong earned, ulong capsule, ulong settled, int held)
    {
        ulong balance = earned / 100 * ExperiencePercent + earned % 100 * ExperiencePercent / 100;
        // After a purchase, count only new team EXP intervals. Excess
        // points at the cap don't refill a spend.
        ulong units = balance / PointInterval;
        int points = Math.Min(PointsLimit, held + (int)Math.Min((ulong)PointsLimit, units - Math.Min(units, settled)));
        int level = 1;
        while (level < MaximumLevel && balance >= Required[level + 1])
            balance -= Required[++level];
        return new AdventureProgress(level, level == MaximumLevel ? 0UL : balance,
            level < MaximumLevel ? Required[level + 1] : 0UL, Math.Min(capsule, (ulong)CapsuleCapacity),
            points, Math.Max(settled, units));
    }

    internal static int StatBonus(int level) => Attribute[Math.Clamp(level, 1, MaximumLevel)];
    internal static uint ClearReward(uint basis, int level) =>
        (uint)Math.Min(uint.MaxValue, (ulong)basis * (uint)(100 + ClearPercent[Math.Clamp(level, 1, MaximumLevel)]) / 100);

    internal static int Branch(CharRow c) => c.Job is 9 or 10 ? 1 : CharStore.GetGrowType(c) & 15;
    internal static int Stage(CharRow c) => (CharStore.GetGrowType(c) >> 4) & 7;
    internal static int Key(CharRow c) => c.Job * 16 + Branch(c);

    internal static bool Collectible(CharRow c) =>
        c.Level >= 90 && (uint)c.Job < CollectionBranches.Length && Stage(c) is 2 or 3 &&
        (CollectionBranches[c.Job] & (1 << Branch(c))) != 0;

    internal static CharRow[] Members(IEnumerable<CharRow> roster) =>
        roster.Where(Collectible).OrderByDescending(Stage).ThenByDescending(c => c.Level)
            .ThenBy(c => c.Slot).ThenBy(c => c.Id).ToArray();
}

internal readonly record struct AdventureRecord(int Recommended, int Fiend, int Prey, int Sirocco, int Ozma);

internal sealed record AdventureProfile(string Name, int Since, AdventureProgress Progress,
    CharRow[] Members, CharRow[] Collection, int CharacterCount, int LoginDay, int LoginDays,
    IReadOnlyDictionary<int,int> Purchases, AdventureRecord Record, IReadOnlyDictionary<int, uint> Mastery);
