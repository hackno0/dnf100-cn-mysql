// 取自 7th_aniv_spec.evt、list/itemshop.lst 和 500000103.shp，限购与叶子价格取各 .stk。
namespace FreshRoot;

internal static partial class FestivalRules
{
    internal sealed record Award(int Threshold, long Item, int Count);
    internal sealed record Offer(uint Item, int Price, string Period, int Cap, int MinLevel);
    internal static readonly Offer[] ElderShop =
    [
        new(490025678,30,"weekly",1,1), // [期限]无尽之裂缝注视者通行证礼盒
        new(490025794,5,"daily",1,1), // 成长数据卡礼盒 (5个)
        new(490025684,20,"weekly",8,1), // 攻坚战入场材料自选礼盒
        new(490025680,80,"weekly",1,0), // 装备品级调整箱礼盒 (2个)
        new(490025681,150,"weekly",1,1), // 神话专属属性调整箱 (1属性)
        new(490025682,600,"accumulate",1,1), // 黄金品级调整箱
        new(490025683,700,"accumulate",1,1), // 稀有克隆装扮升级券
        new(490025689,200,"accumulate",2,1), // 精灵传说·世界树传说卡片自选礼盒
        new(490025692,100,"accumulate",2,1), // 精灵传说·世界树神器卡片自选礼盒
        new(490025695,100,"weekly",1,1), // 精灵宝石自选礼盒
        new(490025696,10,"none",0,1), // 牛头统帅变身药水
        new(490026072,1,"daily",3,1), // 精灵战歌追加参与券
        new(490025697,10,"none",0,1), // 闪亮的雷米援助礼盒 (10个)
    ];
    internal sealed record Mission(string Group, int Id, string Kind, int Goal, long Item, int Count, int Points);
    internal static readonly Mission[] TreeMissions =
    [
        new("daily",0,"proper dungeon clear",3,490025698,10,10),
        new("daily",1,"defense play",1,490025698,25,30),
        new("daily",2,"30 sec dungeon reward",1,490025698,25,30),
        new("daily",3,"jewel craft play",1,490025698,25,30),
        new("weekly",4,"login",3,490025698,25,100),
        new("weekly",5,"defense last stage",1,490025698,50,100),
        new("weekly",6,"30 sec dungeon reward",3,490025698,50,100),
        new("weekly",7,"jewel craft play",3,490025698,50,100),
        new("challenge",0,"login",15,490025698,150,0),
        new("challenge",1,"proper dungeon clear",100,490025698,150,0),
        new("challenge",2,"raid clear",6,490025698,150,0),
        new("challenge",3,"defense play",20,490025677,1,0),
        new("challenge",4,"defense boss",30,490025698,150,0),
        new("challenge",5,"defense last stage",3,490025698,150,0),
        new("challenge",6,"jewel craft play",20,490025698,150,0),
        new("challenge",7,"jewel craft recipe",35,490025698,300,0),
        new("challenge",8,"30 sec dungeon reward",20,490025698,150,0),
        new("challenge",9,"30 sec dungeon stage",20,490025698,150,0),
    ];
    internal static readonly Award[] TreePoints = [new(200,490025663,1), new(800,490025664,1), new(1000,490025665,3), new(1200,490025669,1), new(1800,490025671,1), new(2000,490025672,1), new(2200,490025673,1), new(2400,490025674,1), new(3000,490025671,1), new(3200,490025672,1), new(3400,490025675,1), new(4100,490025676,1)];
}
