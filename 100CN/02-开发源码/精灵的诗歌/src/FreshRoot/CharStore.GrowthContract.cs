#nullable enable
using System;
using System.Collections.Generic;

namespace FreshRoot;

public sealed partial class CharStore
{
    // premiumlist_new.etc 84 and chn_490706835.stk. The bonus applies to
    // actual monster and quest EXP. It does not multiply level catch-up,
    // clear rewards, mastery transfers or fixed event-level assignments.
    private bool GrowthContractActive(CharRow row)
    {
        long now=DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        if (PostgresUp) return PremiumExpirations(row.AccountId).GetValueOrDefault((byte)84)>now;
        lock (_gate)
            return _file.PremiumExpirations.TryGetValue(row.AccountId,out var entries) &&
                entries.GetValueOrDefault((byte)84)>now;
    }

    internal uint GrowthContractExp(CharRow row,uint basis,bool quest)
    {
        uint prior=quest ? QuestDrugExp(row,basis) : basis;
        if (basis==0 || row.Level>=100 || !GrowthContractActive(row)) return prior;
        // Both the adventure shop drug and the contract use the same base.
        return (uint)Math.Min(uint.MaxValue,(ulong)prior+(ulong)basis*20/100);
    }

    // Rates are integral percent in quest data. Keep fractional percent
    // when applying the relative 20% bonus. Upper limit stays 100%.
    private static bool WinQuestItem(int percent,bool contract,Func<int>? oldDraw,bool helper=false)
    {
        if (percent<=0) return false;
        int rate=Math.Min(10000,percent*(contract?120:100));
        // CN100 [quest_helper] 100 / 70 / 30. The original formula isn't
        // published. Treat 70% as the guarantee threshold and add 30 points
        // after the growth bonus. Never convert a disabled drop to a hit.
        if (helper) rate=rate>=7000 ? 10000 : rate+3000;
        if (rate==10000) return true;
        int roll=oldDraw==null ? Random.Shared.Next(10000) : oldDraw()*100;
        return roll>=0 && roll<rate;
    }
}
