using System;
using System.Collections.Generic;
using System.Linq;
using System.Security.Cryptography;

namespace FreshRoot;

// Normal Sirocco, guides, squads and zero-chaos Ozma do not have a pool.
// The weekly group is shared by the local account for the whole raid week.
// Use a stable local weekly rotation where the operator's calendar is absent.
internal static partial class AssaultAuction
{
    private readonly record struct Choice(uint Item,int Weight);
    internal readonly record struct Lot(uint Item,int Cost,string Text,byte Kind);
    private static uint Draw(Choice[] pool)
    {
        int ticket=RandomNumberGenerator.GetInt32(pool.Sum(p=>p.Weight));
        foreach (var p in pool)
            if ((ticket-=p.Weight)<0)return p.Item;
        throw new InvalidOperationException();
    }
    internal static Lot[] Roll(int pool,string saturday)
    {
        if (pool is <0 or >3)return [];
        var list=new List<Lot>(5);
        void Pick(Choice[] choices,byte category)
        {
            uint item=Draw(choices);
            var (cost,text)=Prize(item);
            list.Add(new(item,cost,text,category));
        }
        // Weights in [BIDDING REWARD COUNT], not item weights.
        int n=pool==0 ? RandomNumberGenerator.GetInt32(125000)<100000 ? 1 : 2
            : pool+(RandomNumberGenerator.GetInt32(100000) switch {<50000=>0,<90000=>1,_=>2});
        int weekRoll=new Random(int.Parse(saturday)*3+(pool==0 ? 0 : 1)).Next(100000);
        int group=weekRoll switch {<15000=>0,<45000=>1,<85000=>2,_=>3};
        int rate=pool switch {0=>10000,1=>25000,2=>50000,_=>100000};
        if (RandomNumberGenerator.GetInt32(100000)<rate)Pick(Weekly[group+(pool==0 ? 0 : 4)],1);
        if (pool==3 && RandomNumberGenerator.GetInt32(100000)<5000)Pick(Weekly[8],2);
        for(int i=0;i<n&&list.Count<5;i++)Pick(Ordinary[pool],0);
        list.Reverse();
        return list.ToArray();
    }
}

