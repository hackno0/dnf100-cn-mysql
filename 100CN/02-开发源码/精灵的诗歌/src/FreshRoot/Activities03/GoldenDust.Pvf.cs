using System.Collections.Generic;

namespace FreshRoot;

// 2403 对应 chn_Harvest2017.evt。295 只承载掉落计数，眼瞳和奖励取自客户端同表。
internal static class GoldenDust
{
    internal const ushort Event=2403,Counter=295;
    internal const int Sand=490009248,Light=490009751,Cap=50;
    internal static readonly int[] Eyes=[490009250,490009251,490009252,490009253,490009254];
    internal static readonly int[] Pairs=[490009736,490009737,490009738,490009739,490009740,490009737,490009741,490009742,490009743,490009744,490009738,490009742,490009745,490009746,490009747,490009739,490009743,490009746,490009748,490009749,490009740,490009744,490009747,490009749,490009750];
    internal static readonly (int Total,int Reward)[] Steps=[(5,490009802),(10,490009803),(20,490009804),(40,490009805),(70,490009770),(100,490009771)];
    internal static readonly Dictionary<uint,(int Cost,int Limit,bool Weekly)> Offers=new()
    {
        [400390008]=(40,1,false),[490009752]=(20,3,false),[490009753]=(20,2,false),
        [490009754]=(15,2,false),[490009755]=(10,1,true),[490009756]=(3,2,true),[490009759]=(1,0,false)
    };
    internal static int Cost(long item)=>item switch
    {
        Sand=>9,>=490009772 and <=490009786=>4,_=>1
    };
    internal static void Add(Dictionary<long,string> items)
    {
        items[490009248]="""
[stackable type]
`[booster]`
0	
[move wav]
`BONE_TOUCH`

[booster info]

[etc]
1	490009250	2200	1	490009251	2200	1	490009252	2200	1	490009253	2200	1	490009254	1200	1	
[/etc]

[/booster info]
""";
        items[490009249]="""
[stackable type]
`[booster]`
0	
[move wav]
`BONE_TOUCH`

[booster info]

[etc]
1	490009250	2200	1	490009251	2200	1	490009252	2200	1	490009253	2200	1	490009254	1200	1	
[/etc]

[/booster info]
""";
        items[490009736]="""
[stackable type]
`[booster]`
0	
[move wav]
`BONE_TOUCH`

[booster info]

[etc]
1	490009751	1000	2	
[/etc]

[etc]
1	490009759	1000	2	
[/etc]

[etc]
1	490009772	1000	1	
[/etc]

[/booster info]
""";
        items[490009737]="""
[stackable type]
`[booster]`
0	
[move wav]
`BONE_TOUCH`

[booster info]

[etc]
1	490009751	1000	2	
[/etc]

[etc]
1	490009759	1000	2	
[/etc]

[etc]
1	490009773	1000	1	
[/etc]

[/booster info]
""";
        items[490009738]="""
[stackable type]
`[booster]`
0	
[move wav]
`BONE_TOUCH`

[booster info]

[etc]
1	490009751	1000	2	
[/etc]

[etc]
1	490009759	1000	2	
[/etc]

[etc]
1	490009774	1000	1	
[/etc]

[/booster info]
""";
        items[490009739]="""
[stackable type]
`[booster]`
0	
[move wav]
`BONE_TOUCH`

[booster info]

[etc]
1	490009751	1000	2	
[/etc]

[etc]
1	490009759	1000	2	
[/etc]

[etc]
1	490009775	1000	1	
[/etc]

[/booster info]
""";
        items[490009740]="""
[stackable type]
`[booster]`
0	
[move wav]
`BONE_TOUCH`

[booster info]

[etc]
1	490009751	1000	2	
[/etc]

[etc]
1	490009759	1000	2	
[/etc]

[etc]
1	490009776	1000	1	
[/etc]

[/booster info]
""";
        items[490009741]="""
[stackable type]
`[booster]`
0	
[move wav]
`BONE_TOUCH`

[booster info]

[etc]
1	490009751	1000	2	
[/etc]

[etc]
1	490009759	1000	2	
[/etc]

[etc]
1	490009777	1000	1	
[/etc]

[/booster info]
""";
        items[490009742]="""
[stackable type]
`[booster]`
0	
[move wav]
`BONE_TOUCH`

[booster info]

[etc]
1	490009751	1000	2	
[/etc]

[etc]
1	490009759	1000	2	
[/etc]

[etc]
1	490009778	1000	1	
[/etc]

[/booster info]
""";
        items[490009743]="""
[stackable type]
`[booster]`
0	
[move wav]
`BONE_TOUCH`

[booster info]

[etc]
1	490009751	1000	2	
[/etc]

[etc]
1	490009759	1000	2	
[/etc]

[etc]
1	490009779	1000	1	
[/etc]

[/booster info]
""";
        items[490009744]="""
[stackable type]
`[booster]`
0	
[move wav]
`BONE_TOUCH`

[booster info]

[etc]
1	490009751	1000	2	
[/etc]

[etc]
1	490009759	1000	2	
[/etc]

[etc]
1	490009780	1000	1	
[/etc]

[/booster info]
""";
        items[490009745]="""
[stackable type]
`[booster]`
0	
[move wav]
`BONE_TOUCH`

[booster info]

[etc]
1	490009751	1000	2	
[/etc]

[etc]
1	490009759	1000	2	
[/etc]

[etc]
1	490009781	1000	1	
[/etc]

[/booster info]
""";
        items[490009746]="""
[stackable type]
`[booster]`
0	
[move wav]
`BONE_TOUCH`

[booster info]

[etc]
1	490009751	1000	2	
[/etc]

[etc]
1	490009759	1000	2	
[/etc]

[etc]
1	490009782	1000	1	
[/etc]

[/booster info]
""";
        items[490009747]="""
[stackable type]
`[booster]`
0	
[move wav]
`BONE_TOUCH`

[booster info]

[etc]
1	490009751	1000	2	
[/etc]

[etc]
1	490009759	1000	2	
[/etc]

[etc]
1	490009783	1000	1	
[/etc]

[/booster info]
""";
        items[490009748]="""
[stackable type]
`[booster]`
0	
[move wav]
`BONE_TOUCH`

[booster info]

[etc]
1	490009751	1000	2	
[/etc]

[etc]
1	490009759	1000	2	
[/etc]

[etc]
1	490009784	1000	1	
[/etc]

[/booster info]
""";
        items[490009749]="""
[stackable type]
`[booster]`
0	
[move wav]
`BONE_TOUCH`

[booster info]

[etc]
1	490009751	1000	2	
[/etc]

[etc]
1	490009759	1000	2	
[/etc]

[etc]
1	490009785	1000	1	
[/etc]

[/booster info]
""";
        items[490009750]="""
[stackable type]
`[booster]`
0	
[move wav]
`BONE_TOUCH`

[booster info]

[etc]
1	490009751	1000	2	
[/etc]

[etc]
1	490009759	1000	2	
[/etc]

[etc]
1	490009786	1000	1	
[/etc]

[/booster info]
""";
        items[490009752]="""
[stackable type]
`[booster selection]`
0	
[move wav]
`BONE_TOUCH`

[booster category num]
0	
[booster selection num]
1	
[booster select category]
0	0	
[stackable]
490009760	1	490009761	1	490009762	1	490009763	1	
[/stackable]

[/booster select category]

[booster category name]
{8=`<13::booster_category_defaulttext_3>`}	
[/booster category name]
""";
        items[490009753]="""
[stackable type]
`[booster selection]`
0	
[move wav]
`BONE_TOUCH`

[booster category num]
0	
[booster selection num]
1	
[booster select category]
0	0	
[stackable]
490009764	1	490009765	1	
[/stackable]

[/booster select category]

[booster category name]
{8=`<13::booster_category_defaulttext_3>`}	
[/booster category name]
""";
        items[490009754]="""
[stackable type]
`[booster selection]`
0	
[move wav]
`BONE_TOUCH`

[booster category num]
0	
[booster selection num]
1	
[booster select category]
0	0	
[stackable]
490009766	1	490009767	1	490009768	1	490009769	1	
[/stackable]

[/booster select category]

[booster category name]
{8=`<13::booster_category_defaulttext_3>`}	
[/booster category name]
""";
        items[490009755]="""
[stackable type]
`[booster]`
0	
[move wav]
`BONE_TOUCH`

[booster info]

[etc]
1	490009757	1000	3	
[/etc]

[/booster info]
""";
        items[490009756]="""
[stackable type]
`[booster]`
0	
[move wav]
`BONE_TOUCH`

[booster info]

[etc]
1	490009758	1000	2	
[/etc]

[/booster info]
""";
        items[490009772]="""
[stackable type]
`[booster]`
0	
[move wav]
`BONE_TOUCH`

[booster info]
[etc]
1	490009787	1000	1
[/etc]
[/booster info]
""";
        items[490009773]="""
[stackable type]
`[booster]`
0	
[move wav]
`BONE_TOUCH`

[booster info]
[etc]
1	490009788	1000	1
[/etc]
[/booster info]
""";
        items[490009774]="""
[stackable type]
`[booster]`
0	
[move wav]
`BONE_TOUCH`

[booster info]
[etc]
1	490009789	1000	1
[/etc]
[/booster info]
""";
        items[490009775]="""
[stackable type]
`[booster]`
0	
[move wav]
`BONE_TOUCH`

[booster info]
[etc]
1	490009790	1000	1
[/etc]
[/booster info]
""";
        items[490009776]="""
[stackable type]
`[booster]`
0	
[move wav]
`BONE_TOUCH`

[booster info]
[etc]
1	490009791	1000	1
[/etc]
[/booster info]
""";
        items[490009777]="""
[stackable type]
`[booster]`
0	
[move wav]
`BONE_TOUCH`

[booster info]
[etc]
1	490009792	1000	1
[/etc]
[/booster info]
""";
        items[490009778]="""
[stackable type]
`[booster]`
0	
[move wav]
`BONE_TOUCH`

[booster info]
[etc]
1	490009793	1000	1
[/etc]
[/booster info]
""";
        items[490009779]="""
[stackable type]
`[booster]`
0	
[move wav]
`BONE_TOUCH`

[booster info]
[etc]
1	490009794	1000	1
[/etc]
[/booster info]
""";
        items[490009780]="""
[stackable type]
`[booster]`
0	
[move wav]
`BONE_TOUCH`

[booster info]
[etc]
1	490009795	1000	1
[/etc]
[/booster info]
""";
        items[490009781]="""
[stackable type]
`[booster]`
0	
[move wav]
`BONE_TOUCH`

[booster info]
[etc]
1	490009796	1000	1
[/etc]
[/booster info]
""";
        items[490009782]="""
[stackable type]
`[booster]`
0	
[move wav]
`BONE_TOUCH`

[booster info]
[etc]
1	490009797	1000	1
[/etc]
[/booster info]
""";
        items[490009783]="""
[stackable type]
`[booster]`
0	
[move wav]
`BONE_TOUCH`

[booster info]
[etc]
1	490009798	1000	1
[/etc]
[/booster info]
""";
        items[490009784]="""
[stackable type]
`[booster]`
0	
[move wav]
`BONE_TOUCH`

[booster info]
[etc]
1	490009799	1000	1
[/etc]
[/booster info]
""";
        items[490009785]="""
[stackable type]
`[booster]`
0	
[move wav]
`BONE_TOUCH`

[booster info]
[etc]
1	490009800	1000	1
[/etc]
[/booster info]
""";
        items[490009786]="""
[stackable type]
`[booster]`
0	
[move wav]
`BONE_TOUCH`

[booster info]
[etc]
1	490009801	1000	1
[/etc]
[/booster info]
""";
        items[490009802]="""
[stackable type]
`[booster]`
0	
[move wav]
`BONE_TOUCH`

[booster info]

[etc]
1	490009751	1000	10	
[/etc]

[/booster info]
""";
        items[490009803]="""
[stackable type]
`[booster]`
0	
[move wav]
`BONE_TOUCH`

[booster info]

[etc]
1	490009487	1000	10	
[/etc]

[/booster info]
""";
        items[490009804]="""
[stackable type]
`[booster]`
0	
[move wav]
`BONE_TOUCH`

[booster info]

[etc]
1	490009751	1000	20	
[/etc]

[/booster info]
""";
        items[490009805]="""
[stackable type]
`[booster]`
0	
[move wav]
`BONE_TOUCH`

[booster info]

[etc]
1	490009487	1000	20	
[/etc]

[/booster info]
""";
    }
}
