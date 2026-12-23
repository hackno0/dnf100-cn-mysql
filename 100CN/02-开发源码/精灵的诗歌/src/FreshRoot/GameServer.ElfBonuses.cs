#nullable enable
using System;
using System.Linq;

namespace FreshRoot;

public sealed partial class GameServer
{
    // Only commit a recipe when all three individual bonuses AND its set
    // bonus have a consumer. The recipe window alone is not the bonus.
    private static bool SupportsElfRing(FestivalRules.Effect[] effects)
    {
        if (effects.Length!=4 || effects.Take(3).Select(e=>e.Id).Distinct().Count()!=3) return false;
        var key=string.Concat(effects.Take(3).OrderBy(e=>e.Id)
            .Select(e=>FestivalRules.Gems.SingleOrDefault(g=>g.Id==e.Id)?.Name));
        return FestivalRules.Sets.Any(set=>set.Key==key && set.Id==effects[^1].Id) &&
            effects.All(effect=>FestivalRules.Effects.Contains(effect) && SupportsJewelBonus(effect.Buff));
    }

    private static bool SupportsJewelBonus(int buff) => buff switch
    {
        // Server-side hunter/clear EXP, wisdom drop and entry discount.
        1360 or 1364 or 1366 => true,
        1369 or 1380 => JewelWatcherInstalled(), // ADF / BDF require both original room and combat layers.
        1365 => true, // ABG: worn N14; CanApplyJewelSet03 checks actual weapon.
        1390 => true, // DEG: Red Jade's actual virtual stone drop and pickup.
        1387 => CrowJewelInstalled(), // BDE: extra visitor and follower bonus require both resources.
        1381 or 1382 => HasJewelResources03(), // N2164, Oculus and Jenna
        1384 or 1386 or 1385 => HasJewelResources03(), // N2165, Sirocco and Khazan
        1391 => HasJewelResources03(), // Ozma camp recovery, N2066
        1383 => HasJewelResources03(), // Prey Slenikon speed and health, N570/574/583
        1376 => true, // Set 38: paid ordinary reinforcement only.
        1368 => true, // Set 20: village move speed. Town profile only.
        _ => JewelRewardRates.Supports(buff) || NativeJewelBonus03(buff)
    };

    // etc/variousbufflist.etc has the same exclusions for all 42 entries.
    private bool JewelChannel(GameSession s) =>
        LoginChannelType(s) is not (4 or 5 or 7 or 8 or 9 or 10 or 13 or 14 or 20 or 24 or 31 or 34 or 35 or 41);

    private static void RememberRing(GameSession s,string account,Ring? ring)
    {
        s.ElfRingAccount=account;
        s.ElfRing=ring;
    }

    // Read the saved account when selecting, returning, or changing
    // characters. C39 reads only this session's bound view, never a recipe
    // from another player or a list of client-supplied buff numbers.
    private async System.Threading.Tasks.Task LoadElfRingAsync(GameSession s)
    {
        s.ElfRing=null;
        s.ElfRingAccount=null;
        if (_store.PostgresUp || !CurrentPlayer(s) || s.Selected is not {} row ||
            !JewelChannel(s) || !VisibleTogether(4181)) return;
        var state=await EnsureAuctionStateAsync();
        await _auctionLock.WaitAsync();
        try
        {
            if (CurrentPlayer(s) && s.Selected==row && s.Account==row.AccountId)
                RememberRing(s,row.AccountId,ReadFestival(state,row.AccountId).ActiveRing);
        }
        finally { _auctionLock.Release(); }
    }

    private Ring? CurrentElfRing(GameSession s)
    {
        if (s.ElfRing is not {} ring || s.Selected is not {} row || s.ElfRingAccount!=row.AccountId ||
            !CurrentPlayer(s) || !JewelChannel(s) || !VisibleTogether(4181) ||
            ring.Gems.Length!=3 || ring.Gems.Any(i=>i is <1 or >7) ||
            ring.Gems.Distinct().Count()!=3 || ring.Set is <11 or >45 ||
            !ring.Active(DateTimeOffset.UtcNow.ToUnixTimeSeconds()) || !ReadyJewelRecipe03(row,ring)) return null;
        return ring;
    }

    private bool JewelDungeonBonus(GameSession s,uint dungeon,int set) =>
        CurrentElfRing(s) is {} ring && ring.Set==set &&
        ring.Effect.Dungeons.Contains(dungeon) && EligibleElfRing(s,ring.Effect);

    // CDG. Check the actual, current account state at payment time.
    // Never discount amplification, forging, a fixed ticket, or a free tool.
    private bool JewelKiriDiscount(GameSession s) =>
        CurrentElfRing(s) is { Set:38,Effect.Buff:1376 } ring &&
        ring.Gems.OrderBy(x=>x).SequenceEqual(new[]{3,4,7});

    private bool OpalExp(GameSession s) => CurrentElfRing(s)?.Gems.Contains(2)==true;

    // 1360 changes monster and dungeon-clear experience only. Keep quest,
    // book and capsule amounts on their own original paths.
    private static uint OpalExpAmount(ulong value,bool active) =>
        (uint)Math.Min((ulong)uint.MaxValue,Math.Min((ulong)uint.MaxValue,value)*(active ? 2UL : 1UL));
}
