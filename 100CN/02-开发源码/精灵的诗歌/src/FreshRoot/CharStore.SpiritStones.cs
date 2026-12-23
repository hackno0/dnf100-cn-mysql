using System;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace FreshRoot;

public sealed partial class CharStore
{
    // chn_490020105.stk: account-bound, 600 per stack, weekly delete 4.
    // This material shares the existing Thursday 06:00 China reset. A week
    // belongs to its container, not to one character or a particular slot.
    internal const long SpiritStone = 490020105;
    private const string SpiritBagWeek = "spirit_stone_inventory_week";
    private const string SpiritCargoWeek = "spirit_stone_cargo_week";
    // Legacy over-limit stacks in these groups can be reduced by a manual split.
    private static int SplitLimit(long item) => item switch
    {
        _ when CollectBoxCN.StackOfThousand(item) => 1000,
        >=ElfResolveOrb.First and <=ElfResolveOrb.Last or 490710864 => ElfResolveOrb.Stack,
        10318076 or 10318078 or 10318080 or 10318082 or 10318084 or 10318086 => 1000,
        >=490009185 and <=490009187 => 10000,
        490019636 or 490019637 or 490020114 => 100,
        490019759 or 490019760 or 490020112 or 490708176 => 1000,
        >=490019631 and <=490019634 => 1000,
        >=490019763 and <=490019766 or 490019769 => 1000,
        _ when AeternaCN.OutfitBox(item) => 1,
        _ when GoldAmplificationBook(item) || FestivalSupplies.QuickPotion(item) => 1,
        >=490008888 and <=490008890 or 490026070 or 490026071 or >=490026086 and <=490026092
            or 490026151 or 490026152 => 1000,
        >=2681922 and <=2681925 => 1,
        _ when FatiguePotions.CashShop(item) => 1,
        490022049 or >=490711028 and <=490711031 or 490711035 or 490711036 or
            >=490711040 and <=490711045 => 1000,
        10092741 or 10092764 or EnlightenmentItem or ElfForest.Spice or ElfRewards.WeeklyBox or ElfRewards.WeeklyPass => 1,
        10093452 or >=10092885 and <=10092896 => 1,
        >=10310267 and <=10310280 or >=10312108 and <=10312110 or 10318029 => 1,
        10147358 => 10,
        490000338 => 30, // CN100 8557 reward, [quest] stack
        10302653 => 1, // Original epic prototype selection box: each copy has its own two-day lifetime.
        10303266 => 1, // Tower of Grief hidden jar
        >=10093341 and <=10093346 or 10093473 => 100,
        >=10093469 and <=10093472 or >=10092913 and <=10092942 or >=10092955 and <=10092958
            or >=10093701 and <=10093705 or 10003660 => 1000,
        >=10092850 and <=10092855 or >=10092857 and <=10092883 => 100,
        10092856 => 10000,
        10094602 or 10305900 or 490711016 or 490711017 or >=490711078 and <=490711080 => 1000,
        _ when ExpertSupplies.LimitThousand(item) => 1000,
        _ when PassItems.Limit(item) is > 0 and var cap => cap,
        _ when ModCatalog.Data.StackLimits.TryGetValue(item,out int capacity) && capacity is >0 and <=65535 => capacity,
        _ => ChallengeFrames.Limit(item)
    };

    private static long StackCapacity(long item) => item switch
    {
        _ when SplitLimit(item) is > 0 and var limit => limit,
        10002610 or 10002617 => 1000L,
        _ when AvatarDyes.IsMaterial(item) => 1000L,
        _ when SpecialSingle(item) => 1L,
        HopeShops.GoldenBox => 1L,
        SpiritStone => 600L,
        10093456 or 2749124 => 100L,
        2749134 or 2749505 => 1000L,
        490007905 or 490007906 or >=490007908 and <=490007911 => 1L,
        10308807 => 4000L,
        490024593 => 1000L,
        10316307 or 490021197 or 490021198 or 490021199 or 490021214 or 490023186 => 1L,
        _ => int.MaxValue
    };

    private static bool OldSpiritWeek(string week) =>
        week is { Length: 8 } && string.CompareOrdinal(week, DungeonCountsWeek(DateTimeOffset.UtcNow)) < 0;

    private static bool OldSpiritBag(JsonElement state) =>
        state.TryGetProperty(SpiritBagWeek, out var week) && week.ValueKind == JsonValueKind.String &&
        OldSpiritWeek(week.GetString());

    private static bool OldSpiritCargo(JsonObject state) =>
        state[SpiritCargoWeek] is JsonValue value && value.TryGetValue<string>(out var week) && OldSpiritWeek(week);

    private static void SetSpiritWeek(JsonObject state, string key, bool present)
    {
        if (present) state[key] = DungeonCountsWeek(DateTimeOffset.UtcNow);
        else state.Remove(key);
    }

    private static void CopySpiritCargoWeek(JsonObject target, JsonObject source)
    {
        if (source[SpiritCargoWeek] is JsonValue stamp) target[SpiritCargoWeek] = stamp.DeepClone();
        else target.Remove(SpiritCargoWeek);
    }
}
