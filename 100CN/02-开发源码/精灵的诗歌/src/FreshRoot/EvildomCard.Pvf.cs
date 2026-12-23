using System;
using System.IO;
using System.Collections.Generic;
using System.Linq;

namespace FreshRoot;

// FIX-0016. etc/semiraid/evildomwar/evildomwar.etc.
// Each numbered group is independent. Keep no-item rows and the unused
// remainder of 10000. Do not re-normalize the card jar's probability.
public static partial class GiftCatalog
{
    private sealed record Award(int Item,int Count,int Weight,bool Open);
    private static readonly Award[][] Group0 =
    [
        [new(10310783,4,5000,true), new(10310783,5,5000,true)],
        [new(10310786,15,10000,false)],
        [new(10310786,1,5000,true), new(10310786,2,5000,true)],
        [new(-1,0,9372,false), new(10310788,1,500,true)],
    ];
    private static readonly Award[][] Group1 =
    [
        [new(-1,0,1000,false), new(10310783,1,6300,true), new(10310785,1,2025,false), new(10311604,1,675,true)],
        [new(10310786,1,10000,true)],
    ];
    private static readonly Award[][] Group2 =
    [
        [new(10310783,2,3000,true), new(10310783,3,7000,true)],
        [new(10310786,9,10000,false)],
        [new(10310786,1,10000,true)],
        [new(-1,0,9622,false), new(10310788,1,300,true)],
    ];
    private static readonly Award[][] Group3 =
    [
        [new(10315231,4,5000,true), new(10315231,5,5000,true)],
        [new(10310786,15,5000,false), new(10315236,1,5000,true)],
        [new(-1,0,9372,false), new(10310788,1,500,true)],
    ];
    private static readonly Award[][] Group4 =
    [
        [new(-1,0,1000,false), new(10315231,1,4500,true), new(10310785,1,3825,false), new(10311604,1,675,true)],
    ];
    private static Award[][][] GroupsFor(ushort mode) => mode switch
    {
        0 => [Group0],
        1 => [Group0, Group1],
        2 => [Group2],
        4 => [Group3, Group4],
        6 => [Group0],
        _ => []
    };

    internal static (uint Item,uint Count)[] EvildomCard(CharRow row,ushort mode,Random random)
    {
        var result=new List<(uint Item,uint Count)>();
        foreach(var group in GroupsFor(mode))
        foreach(var pool in group)
        {
            int roll=random.Next(10000);
            foreach(var line in pool)
            {
                roll-=line.Weight;
                if(roll>=0)continue;
                if(line.Item<=0 || line.Count<=0)break;
                if(!line.Open)
                {
                    result.Add(((uint)line.Item,(uint)line.Count));
                    break;
                }
                for(int n=0;n<line.Count;n++)
                {
                    if(RuneBook.Box(line.Item) is { } box)
                    {
                        var part=RuneBook.DrawBox(row,box,random)
                            ?? throw new InvalidDataException("魔界大战护石或符文数据缺失。");
                        result.Add((part.Item,1));
                    }
                    else
                    {
                        if(line.Item is not (10310788 or 10311604 or 10315236))
                            throw new InvalidDataException("魔界大战奖励容器没有对应条目。");
                        var extras=new List<Reward>();
                        ReadRandom(Definitions.Value[line.Item],extras);
                        foreach(var p in extras)result.Add((checked((uint)p.Item),checked((uint)p.Count)));
                    }
                }
                break;
            }
        }
        return result.ToArray();
    }
}
