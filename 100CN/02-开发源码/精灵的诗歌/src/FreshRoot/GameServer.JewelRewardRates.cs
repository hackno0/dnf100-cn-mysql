#nullable enable
using System;
using System.Linq;

namespace FreshRoot;

// FIX-0009. Jewel_Craft, dungeon_special_reward_rate_up.
// Only group 0 selects a premium booster. Award amounts, extra pools,
// party rewards and clear limits remain in their existing settlement paths.
internal readonly struct JewelRewardRates
{
    private readonly int _buff;
    internal JewelRewardRates(int buff) => _buff=buff;

    internal static bool Supports(int buff) => buff is 1388 or 1389 or 1392 or 1393 or 1394 or 1395;

    // The PVF lists (group, item, rate). Interpret rate as a percentage
    // increase of that row's relative weight, not a guaranteed extra reward.
    // Keep the factor of 100 until drawing so +20 on 1392/1856 is exact.
    internal int Tickets(uint item,int weight)
    {
        if (_buff==0) return weight;
        int bonus=_buff switch
        {
            1388 when item is 10313338 or 10313349 or 10313339 or 10313350 => 100,
            1389 when item is 10313340 or 10313369 or 10313351 or 10313371 or
                10313341 or 10313370 or 10313352 or 10313372 => 100,
            1392 when item is >=10313453 and <=10313456 or >=10316313 and <=10316316 => 100,
            1393 when item is 10317439 or 10317919 or 10317920 or 10317441 or 10317442 or
                10318316 or 10318321 or 10318322 or 10318318 or 10318319 => 100,

            // On CN100 the daily Crow tables use the higher-ore CN variants.
            // Each keeps its difficulty, prize type and original base rate.
            // 10320222/23/24 and 490023469 -> 490020686/7/8 and 490023467.
            // 10320230/31/32 and 490023470 -> 490020692/3/4 and 490023468.
            1394 when item is 490020686 or 490020687 or 490020688 or 490023467 or
                490020692 or 490020693 or 490020694 or 490023468 => 100,
            1395 when item is 10319609 or 10319616 or 10319627 or 10320239 or 10321186 or 10321192 => 20,
            1395 when item is 10319607 or 10319608 or 10319613 or 10319614 or
                490023039 or 10319625 or 10319626 or 490023040 or 10320237 or 10320238 or
                10321184 or 10321185 or 10321190 or 10321191 => 100,
            _ => 0
        };
        return checked(weight*(100+bonus));
    }

    // Oculus, Exile and Crow each already draw one row from 10,000 tickets.
    // The mine and shrine tables have different totals and sum their own rows.
    internal int CardTotal((uint Item,int Weight)[] pool)
    {
        if (_buff==0) return 10000;
        int total=0;
        foreach (var row in pool) total=checked(total+Tickets(row.Item,row.Weight));
        return total;
    }
}

public sealed partial class GameServer
{
    // Only the owning player's already validated account recipe can affect a
    // confirmed settlement. RecordTreeFactAsync advances the charge later.
    private JewelRewardRates JewelRatesFor(GameSession s)
    {
        if (s.DungeonEnteredAt==default || s.DungeonId==0 ||
            !(s.SettlementStarted || s.SettlementPublished) ||
            CurrentElfRing(s) is not { Remaining: >0 } ring) return default;
        var effect=ring.Effect;
        if (effect.Kind!="dungeon_end" || !JewelRewardRates.Supports(effect.Buff) ||
            !effect.Dungeons.Contains(s.DungeonId) || !EligibleElfRing(s,effect)) return default;
        return new JewelRewardRates(effect.Buff);
    }
}
