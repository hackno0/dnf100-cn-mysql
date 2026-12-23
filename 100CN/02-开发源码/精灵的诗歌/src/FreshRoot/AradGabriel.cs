#nullable enable
using System;
using System.Linq;

namespace FreshRoot;

internal sealed class AradGabrielState
{
    public int Day { get; set; } = -1;
    public int Opens { get; set; }
    public uint Item { get; set; }
    public bool Sold { get; set; }
    [System.Text.Json.Serialization.JsonIgnore]
    public bool Open => AradGabriel.Current(this) != null;
}

internal sealed record AradGabrielOffer(uint Item,int Price,int Weight);

internal static class AradGabriel
{
    // CN100 aradadventure/aradadvinfo.evt [gabriel], normal rate only.
    // [reward count] = 1. The displayed item itself is the gift box.
    private const int OpenRate = 5;
    private const int DailyLimit = 5;
    private static readonly AradGabrielOffer[] Pool =
    [
        new(10316619,70,1550), new(10316620,130,1100),
        new(10316621,180,840), new(10316622,220,650),
        new(10316623,250,450), new(10316624,270,225),
        new(10316625,280,100), new(10316626,320,50),
        new(10316627,360,25), new(10316628,400,10),
        new(10319284,50,3500), new(10319285,100,1000),
        new(10319286,200,500)
    ];

    internal static AradGabrielOffer? Current(AradGabrielState state) =>
        state.Item == 0 ? null : Pool.FirstOrDefault(x=>x.Item==state.Item);

    // adv_tab_shop_help_14 closes even an unpurchased encounter on Thursday.
    // DateOnly day zero is a Monday, so add four days before dividing.
    internal static void RollOver(AradGabrielState state, int day)
    {
        if (state.Day >= day) return;
        if (state.Day >= 0 && (state.Day + 4) / 7 != (day + 4) / 7) Close(state);
        state.Day = day;
        state.Opens = 0;
    }

    internal static bool Encounter(AradGabrielState state,int day)
    {
        if (day<0 || day<state.Day) return false;
        RollOver(state, day);
        // adv_tab_shop_gabriel_00: the current shop must be closed before
        // another encounter. Changing character or day cannot reroll the box.
        if (state.Open || state.Opens>=DailyLimit || Random.Shared.Next(100)>=OpenRate)
            return false;
        int ticket=Random.Shared.Next(Pool.Sum(x=>x.Weight));
        foreach (var offer in Pool)
        {
            ticket-=offer.Weight;
            if (ticket>=0) continue;
            state.Item=offer.Item;
            state.Sold=false;
            state.Opens++;
            return true;
        }
        return false;
    }

    // The caller commits the wallet, inventory and private account copy together.
    internal static AradGabrielOffer? Buy(AradGabrielState state,uint item)
    {
        if (state.Sold || Current(state) is not { } offer || offer.Item!=item) return null;
        state.Sold=true;
        return offer;
    }

    internal static bool Close(AradGabrielState state)
    {
        if (!state.Open) return false;
        state.Item=0;
        state.Sold=false;
        return true;
    }
}
