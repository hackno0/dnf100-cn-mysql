#nullable enable
using System.Collections.Generic;

namespace FreshRoot;

// FIX-0005/135-配方成品使用依据.tsv, derived from the 100CN product .stk
// files. None of these 47 IDs satisfies the four native potion title lists.
internal static class ExpertSupplies
{
    private static readonly Dictionary<long,RegularPotions.Potion> Supplies = new()
    {
        [1110] = new(36, 10000, 0, false, 0),
        [1111] = new(46, 10000, 0, false, 0),
        [1116] = new(36, 10000, 1, false, 0),
        [1117] = new(46, 10000, 1, false, 0),
        // FIX-0014 / chn_contract_devil / chn_quest_helper_*.stk
        [2681922] = new(1, 900000, 100, false, 0),
        [2681923] = new(1, 900000, 100, false, 0),
        [2681924] = new(1, 900000, 100, false, 0),
        [2681925] = new(1, 900000, 100, false, 0),
        [2600029] = new(25, 900000, 100, false, 0),
        [2600030] = new(25, 900000, 100, false, 0),
        [2600031] = new(25, 900000, 100, false, 0),
        [2600032] = new(25, 900000, 100, false, 0),
        [2600033] = new(30, 900000, 100, false, 0),
        [2600034] = new(30, 900000, 100, false, 0),
        [2600035] = new(30, 900000, 100, false, 0),
        [2600036] = new(30, 900000, 100, false, 0),
        [2600037] = new(35, 900000, 100, false, 0),
        [2600038] = new(35, 900000, 100, false, 0),
        [2600039] = new(35, 900000, 100, false, 0),
        [2600040] = new(35, 900000, 100, false, 0),
        [2600041] = new(40, 900000, 100, false, 0),
        [2600042] = new(40, 900000, 100, false, 0),
        [2600043] = new(40, 900000, 100, false, 0),
        [2600044] = new(40, 900000, 100, false, 0),
        [2600045] = new(55, 900000, 100, false, 0),
        [2600046] = new(45, 900000, 100, false, 0),
        [2600047] = new(45, 900000, 100, false, 0),
        [2600048] = new(50, 900000, 100, false, 0),
        [2600049] = new(50, 900000, 100, false, 0),
        [2600050] = new(50, 900000, 100, false, 0),
        [2600051] = new(55, 900000, 100, false, 0),
        [2600052] = new(45, 900000, 100, false, 0),
        [2600053] = new(55, 900000, 100, false, 0),
        [2600154] = new(45, 300000, 100, false, 0),
        [2600258] = new(60, 900000, 100, false, 0),
        [2600259] = new(60, 900000, 100, false, 0),
        [2600260] = new(60, 900000, 100, false, 0),
        [2600261] = new(60, 900000, 100, false, 0),
        [2600262] = new(35, 900000, 100, false, 0),
        [2600263] = new(35, 900000, 100, false, 0),
        [2600264] = new(35, 900000, 100, false, 0),
        [2600265] = new(35, 900000, 100, false, 0),
        [2600578] = new(70, 900000, 100, false, 0),
        [2600579] = new(65, 900000, 100, false, 0),
        [2600580] = new(60, 900000, 100, false, 0),
        [2600581] = new(50, 900000, 100, false, 0),
        [2600582] = new(50, 900000, 100, false, 0),
        [10015717] = new(80, 900000, 100, false, 0),
        [10015719] = new(70, 900000, 100, false, 0),
        [10015720] = new(75, 900000, 100, false, 0),
        [10015721] = new(75, 900000, 100, false, 0),
    };

    internal static RegularPotions.Potion? Rule(long item) => Supplies.GetValueOrDefault(item);
    internal static bool LimitThousand(long item) =>
        item is 2600154 or 10015717 or 10015719 or 10015720 or 10015721;

    internal static bool CanUse(long item, string phase, uint dungeon, bool dead)
    {
        if (!Supplies.TryGetValue(item,out var rule) || rule.Key!=100) return true;
        // Only the native summon items belong to group 100 in this table.
        // Delilah's [limit dungeon] is a deny list, not an extra summon.
        if (phase!="Dungeon" || dungeon==0 || dead) return false;
        return item!=2600154 || dungeon is not (9650 or >=400000147 and <=400000160 or
            >=400000897 and <=400000916);
    }
}
