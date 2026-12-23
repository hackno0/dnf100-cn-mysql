using System;
using System.IO;
using System.Linq;
using System.Collections.Generic;

namespace FreshRoot;

// FIX-0017. dungeonspecialreward.etc, difficulty 4, main reward group.
// Ordinary and 1p share a table. The guide uses its own reduced amounts.
public static partial class GiftCatalog
{
    private static readonly (uint Item,int Weight)[] OculusNormal=[(10313450,3000), (10313451,3000), (10313452,3000), (10313453,300), (10313454,195), (10313455,500), (10313456,5)];
    private static readonly (uint Item,int Weight)[] OculusGuide=[(10316310,8100), (10316311,1000), (10316312,500), (10316315,395), (10316316,5)];
    private static readonly (uint Item,int Weight)[] OculusAbyss=[(10315129,9860), (490015833,50), (490015803,50), (490015804,30), (490015805,10)];

    internal static (uint Item,uint Count)[] OculusCard(int mode,bool bonus,Random random,JewelRewardRates jewel=default)
    {
        var parts=new List<Reward>();
        if(bonus)
        {
            var table=mode switch
            {
                0 or 6=>OculusNormal,2=>OculusGuide,3=>OculusAbyss,
                _=>throw new InvalidDataException("无对应洞察奖励。")
            };
            int ticket=random.Next(jewel.CardTotal(table));
            foreach(var (item,weight) in table)
            {
                ticket-=jewel.Tickets(item,weight);
                if(ticket>=0)continue;
                ReadRandom(Definitions.Value[item],parts);
                break;
            }
            if(parts.Count is <1 or >5 || parts.Any(p=>p.Item<=0||p.Count<=0))
                throw new InvalidDataException("洞察奖励分组有误。");
        }
        var result=parts.Select(p=>(Item:checked((uint)p.Item),Count:checked((uint)p.Count))).ToList();
        // Preserve the standalone server's 3-8 Ezra souls per abyss clear.
        // Freeze that draw with the bonus so bag pressure cannot lose it.
        if(mode==3)result.Add((10315126u,(uint)random.Next(3,9)));
        return result.GroupBy(p=>p.Item).Select(g=>(g.Key,checked((uint)g.Sum(p=>(long)p.Count)))).ToArray();
    }
}
