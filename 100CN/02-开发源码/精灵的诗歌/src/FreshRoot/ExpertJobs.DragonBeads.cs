// 100CN [items] identifies the card for these three recipes. Their packed
// [int data] names the orb. Each orb's [monster card id] links back to the card.
using System.Collections.Generic;
namespace FreshRoot;

internal static partial class ExpertJobs
{
    private static readonly Dictionary<int,Formula> DragonBeads = new()
    {
        [10002594] = new(1, 9, 10002600, 1, [10002603, 1, 3227, 50, 3167, 25, 3262, 25, 2610041, 3]),
        [10002595] = new(1, 9, 10002601, 1, [10002604, 1, 3227, 50, 3167, 30, 3262, 40, 2610041, 4]),
        [10002596] = new(1, 9, 10002602, 1, [10002605, 1, 3227, 50, 3167, 30, 3262, 40, 2610041, 4]),
    };
    internal static bool FormulaFor(int id, out Formula rule) =>
        Recipes.TryGetValue(id,out rule) || DragonBeads.TryGetValue(id,out rule);

    internal static readonly HashSet<long> Materials = new()
    {
        3227, 3779, 3780, 3781, 3782, 3783, 3784, 3785, 3786, 3787,
        3788, 3789, 3790, 3791, 3792, 2610013, 2610024, 2610025, 2610027, 2610030,
        2610031, 2610032, 2610033, 2610034, 2610035, 2610036, 2610037, 2610038, 2610039, 2610040,
        2610041, 2610042, 2610043, 2610044, 2610047, 2610048, 10002603, 10002604, 10002605, 10015515,
    };
    internal static readonly HashSet<long> CraftBeads = new()
    {
        2600601, 2600602, 2600603, 2600604, 2600605, 2600606, 2600607, 2600608, 2600609, 2600610,
        2600611, 2600612, 2600613, 2600614, 10002600, 10002601, 10002602,
    };
}
