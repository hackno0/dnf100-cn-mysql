#nullable enable
using System.Collections.Generic;

namespace FreshRoot;

internal static partial class PetProgress
{
    // Only resolve conflicts recorded in the CN100 creature/equipment tables.
    // Keep the generated table intact. A future corrected pair takes precedence.
    private static void ResolveNativeEggs(Dictionary<uint, Form> forms)
    {
        void Pair(uint egg, int originalKind, uint item, int kind)
        {
            if (!forms.TryGetValue(egg, out var source) ||
                source is not { Egg:true, Max:>0, Output:0 } || source.Kind != originalKind ||
                !forms.TryGetValue(item, out var target) ||
                target is not { Egg:false, Max:>0 } || target.Kind != kind) return;
            forms[egg] = source with { Kind = kind, Output = item };
        }

        Pair(2681358, 87, 2681359, 88);         // 黑炭头, not the brown variant
        Pair(2747354, 218, 63291, 219);         // explicit output, stats and period all agree
        Pair(100330807, 20001, 100330806, 20000); // 巫女桔梗, second species tag
        Pair(100980071, 565, 100990088, 565);   // egg_navy -> navy, same species and stats
    }
}
