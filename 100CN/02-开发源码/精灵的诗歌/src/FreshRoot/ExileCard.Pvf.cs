using System;
using System.IO;
using System.Linq;
using System.Collections.Generic;

namespace FreshRoot;

// FIX-0016. dungeonspecialreward.etc, entry groups 0 and 5. Normal_1p
// uses the same table as normal. The separate grade and event groups
// cannot be folded into the regular pool.
public static partial class GiftCatalog
{
    private static readonly (uint Item,int Weight)[] ExileNormal=[(10317435,822), (10317436,1750), (10317437,1550), (10317438,1350), (10317439,1000), (10317919,1000), (10317920,128), (10317440,1600), (10317441,400), (10329038,100), (10317442,300)];
    private static readonly (uint Item,int Weight)[] ExileGuide=[(10318312,3100), (10318313,2400), (10318314,1100), (10318315,1013), (10318316,900), (10318321,600), (10318322,77), (10318317,480), (10318318,120), (10329038,30), (10318319,180)];

    internal static (uint Item,uint Count)[] ExileCard(uint dungeon,Random random,JewelRewardRates jewel=default)
    {
        bool guide=dungeon==ExileRun.GuideExtinction;
        if(!guide && dungeon is not (ExileRun.MapExtinction or ExileRun.SoloExtinction))return [];
        var table=guide ? ExileGuide : ExileNormal;
        int roll=random.Next(jewel.CardTotal(table));
        foreach(var (item,weight) in table)
        {
            roll-=jewel.Tickets(item,weight);
            if(roll>=0)continue;
            // Each [etc] in the selected booster is a separate award.
            // Keep unopened night-molt boxes and unidentified stones intact.
            var parts=new List<Reward>();
            ReadRandom(Definitions.Value[item],parts);
            if(parts.Count is <2 or >3 || parts.Any(p=>p.Item<=0 || p.Count<=0))
                throw new InvalidDataException("流放者山脉奖励数据不完整。");
            uint count=guide ? (random.Next(10000)<9200?4u:6u) : (random.Next(10000)<8000?6u:8u);
            return parts.Select(p=>(checked((uint)p.Item),checked((uint)p.Count)))
                .Append((10317434u,count)).ToArray();
        }
        throw new InvalidDataException("流放者山脉翻牌权重有误。");
    }
}
