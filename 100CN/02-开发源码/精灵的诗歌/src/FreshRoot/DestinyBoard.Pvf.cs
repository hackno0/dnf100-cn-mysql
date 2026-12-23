#nullable enable
using System;

namespace FreshRoot;

// 0914_decisionsuntodestiny2. Grid and preset IDs on the wire are zero based.
// Each string is [node preset] in [id] order. The client uses the same two
// IDs for [hide], wave and map data. A concealed node still has a fixed type.
internal static class DestinyBoard
{
    internal const byte Start=1, Normal=2, Boss=3, Elite=4, Shop=5, Rest=6, Golden=7;
    internal const uint StartMap=400005147;
    internal const int MaxBlessing=130000, MaxSins=77000, StoryCount=6;
    internal const int Reroll=100;
    internal const int Stages=5;
    internal const int Traits=7;

    internal sealed record Layout(byte[][] Exits,string[] Presets);
    internal static readonly Layout[] Layouts=
    [
        new([[1,2,3],[4],[5],[6],[7,8],[9],[9,10],[11],[12],[13],[13],[14],[14],[14],[]],
            ["122222525222643","122227655226463","122222552424643","122222625527643","152222525624643"]),
        new([[1,2],[3],[4],[5,6],[6],[7],[8],[9],[9],[]],
            ["1222524253","1225624753","1225522453","1522224253","1226224453"]),
        new([[1],[2],[3],[4],[5],[]],
            ["124543","147453","126243","125443","122273"]),
        new([[1,2,3],[4],[4],[4],[5,6,7],[8,9],[10],[10],[11],[11],[11],[]],
            ["122275224643","122245224643","122225627643","122265652643","125242254643"]),
        new([[1],[2,3,4],[5,6,7],[7],[7,8],[9],[9,10],[10,11],[11],[12],[12],[12],[]],
            ["1222252527643","1272262254643","1266252524643","1222256544443","1224562624443"]),
    ];

    internal static ReadOnlySpan<int> BlessingCap => [5,5,5,3,5,5,5];
    internal static ReadOnlySpan<int> BlessingCost => [5000,6000,3000,5000,3000,3000,3000];
    internal static ReadOnlySpan<int> SinCap => [5,5,5,1,1,3,3];
    internal static ReadOnlySpan<int> SinValue => [2000,3000,3000,5000,5000,5000,4000];

    internal static int Total(int[] values,bool sins)
    {
        if (values.Length!=Traits) return -1;
        var max=sins ? SinCap : BlessingCap;
        var cost=sins ? SinValue : BlessingCost;
        int total=0;
        for (int i=0;i<Traits;++i)
        {
            if ((uint)values[i]>max[i]) return -1;
            total+=cost[i]*values[i];
        }
        return total;
    }

    internal static int Points(int phase,int kind) => kind switch
    {
        Normal=>100+phase*10,
        Boss=>200+phase*100,
        Elite=>120+phase*30,
        Shop=>50+phase*5,
        Rest=>80+phase*10,
        Golden=>600,
        _=>0
    };

    // Both percentage columns agree. They never multiply the daily seals.
    internal static int Additional(int sins) => sins switch
    {
        >=60000=>50, >=45000=>40, >=30000=>30, >=15000=>20, >=10000=>10, _=>0
    };

    internal static uint PhaseChest(int phase) => checked(490023499u+(uint)phase);
}
