#nullable enable
using System;
using System.Collections.Generic;
using System.Linq;

namespace FreshRoot;

// Account material container 44. Keep the two kinds of gem and all three
// ticket sources separate. The event table defines their consumption order.
internal readonly record struct AradMaterials(int EventTicket, int SpecialTicket, int Ticket, int Gem, int OtherGem, int Undying = 0,
    int CompassA = 0,int CompassS = 0,int CompassSS = 0,int CompassSSS = 0, FestivalMaterials Festival = default)
{
    internal static int[] Ids => AradRoster.DrawCosts;
    // Display the account raid currency after the five original slots.
    // It never participates in the Arad recruitment cost loop.
    internal static readonly int[] DisplayIds=[..AradRoster.DrawCosts,(int)CharStore.SongId,
        490017334,490017335,490017336,490017337,..FestivalMaterials.Ids];
    internal static bool IsCompassFragment(long id)=>id is >=490017334 and <=490017337;
    internal bool ChangeFragment(int id,int amount,out AradMaterials result)
    {
        result=this;
        long count=(long)Count(id)+amount;
        if(!IsCompassFragment(id) || Count(id)<0 || count is <0 or >int.MaxValue)return false;
        result=id switch
        {
            490017334=>this with {CompassA=(int)count},
            490017335=>this with {CompassS=(int)count},
            490017336=>this with {CompassSS=(int)count},
            _=>this with {CompassSSS=(int)count}
        };
        return true;
    }
    internal int Count(int id) => id switch {
        10319277 => EventTicket, 10316892 => SpecialTicket, 10316385 => Ticket,
        10316361 => Gem, 10316410 => OtherGem, (int)CharStore.SongId => Undying,
        490017334 => CompassA, 490017335 => CompassS, 490017336 => CompassSS, 490017337 => CompassSSS, _ => Festival.Count(id)
    };

    internal bool Change(int id, int delta, out AradMaterials result)
    {
        result = this;
        long value = (long)Count(id) + delta;
        if (value is < 0 or > int.MaxValue || !Ids.Contains(id)) return false;
        int n = (int)value;
        result = id switch {
            10319277 => this with { EventTicket = n },
            10316892 => this with { SpecialTicket = n },
            10316385 => this with { Ticket = n },
            10316361 => this with { Gem = n },
            _ => this with { OtherGem = n }
        };
        return true;
    }

    internal bool Pay(int amount, out AradMaterials result)
    {
        var wallet = this;
        result = this;
        if (amount < 1) return false;
        foreach (int id in Ids)
        {
            int take = Math.Min(wallet.Count(id), amount);
            if (take < 1) continue;
            if (!wallet.Change(id, -take, out var next)) return false;
            wallet = next;
            amount -= take;
            if (amount == 0) { result = wallet; return true; }
        }
        return false;
    }
}

internal sealed class AradAccount
{
    public AradRosterState Roster { get; set; } = new();
    public AradPreset? Current { get; set; }
    public int ActivePlayer { get; set; }
    public AradCampaignState Campaign { get; set; } = new();
    public AradGabrielState Gabriel { get; set; } = new();
    public int[] Skills { get; set; } = new int[4];
    public int ConnectDay { get; set; } = -1;
    public bool TutorialGift { get; set; }
    public bool Recruited { get; set; }
    public int FirstAdventure { get; set; }
}

internal sealed record AradView(CharRow Player, CharRow[] Characters, AradAccount State,
    AdventureProgress Team, int Today, AradPick[]? Picks = null, int Credit = 0, AradSettlement? Result = null,
    bool Encounter = false);
