#nullable enable
using System;

namespace FreshRoot;

public sealed partial class MiangRunState
{
    // [coin limit] is 100 on all 656 dungeons. Only the current member's
    // actual ticket can lower it. This counter lives for this admission.
    internal int CoinLimit {get;private set;}=100;
    internal int CoinsUsed {get;private set;}
    internal bool AllowStackables {get;private set;}=true;

    private void ReadRestrictions()
    {
        foreach(byte opt in Options)
        {
            if(opt==0 || !MiangCatalog.Current.Data.Effects.TryGetValue(opt,out var effect))continue;
            if(effect.Type=="LimitMemberCoinLimit" && effect.Value>=0)
                CoinLimit=Math.Min(CoinLimit,effect.Value);
            if(effect.Type=="UsableStackable" && effect.Value==0)AllowStackables=false;
        }
    }

    internal static bool SameCell(GameSession a,GameSession b)
    {
        if(a.MiangRun==null && b.MiangRun==null)return true;
        return a.MiangRun is {} one && b.MiangRun is {} two && one.Admission==two.Admission &&
            a.Room==b.Room && a.MapId==b.MapId && one.Active(a) && two.Active(b);
    }

    // Called under the same party gate as the check of the fallen member.
    // The player who actually spends the coin is the one charged.
    internal CharRow? Rescue(CharStore store,GameSession payer,GameSession fallen)
    {
        if(payer.MiangRun!=this || payer.Selected is not {} before || !SameCell(payer,fallen) ||
            !fallen.PlayerDead || (payer!=fallen && payer.PlayerDead) ||
            payer.SettlementStarted || fallen.SettlementStarted || CoinsUsed>=CoinLimit)return null;
        var saved=store.SpendRevivalCoin(before,payer!=fallen);
        if(saved!=null)CoinsUsed++;
        return saved;
    }
}
