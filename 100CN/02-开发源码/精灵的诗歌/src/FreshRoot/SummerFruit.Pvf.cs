#nullable enable
using System;
using System.Collections.Generic;
using System.Text.Json.Nodes;

namespace FreshRoot;

// 2018-07-19 果汁福利。04-任务记录/原版修复/FIX-0009/03-活动联修/戌-果汁礼盒依据。
// No extra roll for the package: the original has three independent [etc] blocks.
internal static class SummerFruit
{
    internal const long Elixir=490008902;
    internal const long EpicElixir=490008903;
    internal const string EpicKey="fruit_epic_until_ms";
    internal const string ExperienceKey="fruit_clear_exp_until_ms";
    internal static bool Goods(long item) => item is >=490008888 and <=490008904 or >=490008930 and <=490008933;
    internal static bool Box(long item) => item is 490008900 or >=490008930 and <=490008933;
    internal static void AddBoxes(Dictionary<long,string> target)
    {
        target.TryAdd(490008900,"[minimum level]\n1\n[stackable type]\n`[booster]`\n0\n[booster info]\n[etc]\n1 490008901 5000 1 490008902 4000 1 490008903 800 1 490008904 200 1\n[/etc]\n[/booster info]");
        target.TryAdd(490008930,"[minimum level]\n1\n[stackable type]\n`[booster]`\n0\n[booster info]\n[etc]\n1 490008888 100000 10\n[/etc]\n[/booster info]");
        target.TryAdd(490008931,"[minimum level]\n1\n[stackable type]\n`[booster]`\n0\n[booster info]\n[etc]\n1 490008889 100000 10\n[/etc]\n[/booster info]");
        target.TryAdd(490008932,"[minimum level]\n1\n[stackable type]\n`[booster]`\n0\n[booster info]\n[etc]\n1 490008890 100000 10\n[/etc]\n[/booster info]");
        target.TryAdd(490008933,"[minimum level]\n1\n[stackable type]\n`[booster]`\n0\n[booster info]\n[etc]\n1 490008888 100000 10\n[/etc]\n[etc]\n1 490008889 100000 10\n[/etc]\n[etc]\n1 490008890 100000 10\n[/etc]\n[/booster info]");
    }

    // The original transformation's [action usable dungeon] is a list, not a level range.
    private static readonly HashSet<uint> TransformationMaps =
    [
        1,2,3,4,5,6,7,8,9,11,12,13,14,15,17,
        21,22,23,24,25,26,27,31,32,33,34,35,36,37,40,
        41,42,43,44,45,50,51,52,53,60,61,62,63,64,65,
        66,67,70,71,72,73,74,75,76,77,80,81,82,83,84,
        85,86,87,88,89,92,93,101,102,103,104,111,112,130,131,
        132,133,134,135,140,141,144,145,146,147,148,149,150,151,152,
        153,154,155,156,157,158,159,160,161,162,163,164,165,166,167,
        168,169,170,171,172,180,181,182,183,184,185,190,191,192,193,
        194,200,201,202,203,204,205,206,239,240,241,242,308,310,311,
        312,313,314,501,502,515,516,517,518,519,520,521,522,523,1000,
        1001,1002,1003,1004,1500,1501,1502,1504,1506,1507,3066,3200,3201,3202,5000,
        5040,5041,5042,5043,5044,5045,5046,5047,5048,5049,5050,5051,5052,5053,6006,
        6007,6008,6009,6010,6011,7101,7102,7103,7104,7105,7106,7107,7165,7166,7167,
        7168,7169,7170,7171,7172,7173,7174,7175,7176,7177,7178,7179,11076,11077,11078,
        11079,11080,11081,11082,11083,11084,11085,11086,11087,11088,11089,11090,11091,11092,11093,
        11094,11095,11096,11097,11098,11099,11100,11101,11102,11103,11104,11105,11106,11107,
    ];

    internal static bool Allows(GameSession s,long item)
    {
        if (!Goods(item)) return false;
        if (Box(item) || item==490008899) return s.Phase=="Town";
        if (item==EpicElixir) return s.Phase=="Town" && !s.PlayerDead;
        if (s.PlayerDead || s.Phase is not ("Town" or "Dungeon") ||
            s.Phase=="Dungeon" && (s.SettlementStarted || s.DungeonId==0)) return false;
        if (item==490008901) return s.Phase=="Dungeon" && s.Selected is { Level:>=20 } &&
            TransformationMaps.Contains(s.DungeonId);
        return true;
    }

    // 490004407 与 490008903 同名、同组 251、同为十分钟。后者只写增加，
    // 按前者的两倍适配。只在已接入的两种史诗地面掉落使用，其他地图不改。
    internal static int EpicFactor(CharRow row,DateTimeOffset now)
    {
        if (!row.StateJson.Contains(EpicKey,StringComparison.Ordinal)) return 1;
        return JsonNode.Parse(row.StateJson)?[EpicKey] is JsonValue end &&
            end.TryGetValue<long>(out var until) && until>now.ToUnixTimeMilliseconds() ? 2 : 1;
    }

    internal static bool HasClearElixir(CharRow row,DateTimeOffset now)
    {
        if (!row.StateJson.Contains(ExperienceKey,StringComparison.Ordinal)) return false;
        return JsonNode.Parse(row.StateJson)?[ExperienceKey] is JsonValue end &&
            end.TryGetValue<long>(out var until) && until>now.ToUnixTimeMilliseconds();
    }
}
