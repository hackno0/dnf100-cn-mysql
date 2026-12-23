using System;
using System.IO;
using System.Linq;
using System.Collections.Generic;

namespace FreshRoot;

// FIX-0012. dungeonspecialreward.etc group 0. Each selected booster
// contains independent [etc] pools, including the two separate ores.
public static partial class GiftCatalog
{
    private static readonly (uint Item,int Weight)[] CrowDaily=[(490020685,9212), (490020686,41), (490023467,41), (490020687,700), (490020688,6)];
    private static readonly (uint Item,int Weight)[] CrowAdventure=[(490020691,8991), (490020692,51), (490023468,51), (490020693,900), (490020694,7)];
    private static readonly (uint Item,int Weight)[] CrowGuide=[(10321182,7868), (10321183,500), (10321184,180), (10321185,60), (10321186,1392)];
    private static readonly (uint Item,int Weight)[] CrowSquad=[(10321188,7324), (10321189,500), (10321190,240), (10321191,80), (10321192,1856)];
    private static readonly (uint Item,int Weight)[] CrowStage1=[(10319605,6780), (10319606,500), (10319607,300), (10319608,100), (10319609,2320)];
    private static readonly (uint Item,int Weight)[] CrowStage2=[(10319611,5850), (10319612,500), (10319613,300), (10319614,100), (10319616,3250)];
    private static readonly (uint Item,int Weight)[] CrowStage3=[(10319618,5120), (490023039,500), (10319619,500), (10319625,300), (10319626,100), (10319627,3480)];
    private static readonly (uint Item,int Weight)[] CrowStage4=[(10320235,4880), (490023040,500), (10320236,500), (10320237,300), (10320238,100), (10320239,3720)];
    private static readonly (uint Item,int Weight)[] CrowStage5=[(10320235,4780), (490023040,500), (10320236,500), (10320237,300), (10320238,100), (10320239,3720), (10320241,100)];

    internal static (uint Item,uint Count)[] BlackCrowCard(BlackCrowRun run,byte difficulty,Random random,JewelRewardRates jewel=default)
    {
        var table=run.EntryDungeon switch
        {
            BlackCrowRun.Guide=>CrowGuide,
            BlackCrowRun.Squad=>CrowSquad,
            BlackCrowRun.Weekly or BlackCrowRun.Solo=>run.RewardStage switch
            {
                0=>CrowStage1,1=>CrowStage2,2=>CrowStage3,
                3 when run.InvasionTriggered=>CrowStage4,
                3=>CrowStage5,
                _=>throw new InvalidDataException("黑鸦奖励阶段有误。")
            },
            _ when BlackCrowRun.IsDailyDungeon(run.EntryDungeon)=>difficulty==2?CrowAdventure:CrowDaily,
            _=>throw new InvalidDataException("黑鸦入口有误。")
        };
        int roll=random.Next(jewel.CardTotal(table));
        foreach(var (item,weight) in table)
        {
            roll-=jewel.Tickets(item,weight);
            if(roll>=0)continue;
            var parts=new List<Reward>();
            ReadRandom(Definitions.Value[item],parts);
            if(parts.Count is <2 or >3 || parts.Any(p=>p.Item<=0 || p.Count<=0))
                throw new InvalidDataException("黑鸦翻牌内容有误。");
            return parts.Select(p=>(checked((uint)p.Item),checked((uint)p.Count))).ToArray();
        }
        throw new InvalidDataException("黑鸦翻牌权重有误。");
    }
}
