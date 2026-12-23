#nullable enable
using System.Collections.Generic;

namespace FreshRoot;

// FIX-0001: 71, 101, 1005, 1006, 1007. [need material] is a per-unit
// purchase price. Keep the STK usage levels separate from shop access.
internal static partial class LostLandCN
{
    internal sealed record Offer(string Name,int Material,int Price,int Min,int Max,bool Gear,uint Shop,uint Other=0);
    private static readonly Dictionary<long,Offer> Goods=new()
    {
        [10003660]=new("黄金之路贸易礼盒",10001802,3,1,int.MaxValue,false,71),
        [10093701]=new("1阶强化器",10092844,50,1,40,false,71),
        [10093702]=new("2阶强化器",10092845,50,1,50,false,71),
        [10093703]=new("3阶强化器",10092846,50,1,60,false,71),
        [10093704]=new("4阶强化器",10092847,50,1,70,false,71),
        [10093705]=new("5阶强化器",10092848,50,1,86,false,71),
        [100351958]=new("红色转移原石",10092849,1500,65,int.MaxValue,true,71),
        [100351959]=new("蓝色转移原石",10092849,1500,65,int.MaxValue,true,71),
        [100351960]=new("白色转移原石",10092849,1500,65,int.MaxValue,true,71),
        [100351961]=new("黑色转移原石",10092849,1500,65,int.MaxValue,true,71),
        [100351979]=new("七彩转移原石",10092849,3000,75,int.MaxValue,true,71),
        [100342922]=new("蓝色气息",10092849,2000,60,int.MaxValue,true,71),
        [100342923]=new("红色气息",10092849,2000,60,int.MaxValue,true,71),
        [100342924]=new("白色气息",10092849,2000,75,int.MaxValue,true,71),
        [100342925]=new("黑色气息",10092849,2000,75,int.MaxValue,true,71),
        [100342943]=new("七彩气息",10092849,4000,75,int.MaxValue,true,71),
        [10092904]=new("梦幻水晶项链 组装图",10092849,100,1,int.MaxValue,false,71),
        [10092906]=new("梦幻水晶手镯 组装图",10092849,100,1,int.MaxValue,false,71),
        [10092905]=new("梦幻水晶戒指 组装图",10092849,100,1,int.MaxValue,false,71),
        [10092907]=new("遗忘水晶项链 组装图",10092849,100,1,int.MaxValue,false,71),
        [10092909]=new("遗忘水晶手镯 组装图",10092849,100,1,int.MaxValue,false,71),
        [10092908]=new("遗忘水晶戒指 组装图",10092849,100,1,int.MaxValue,false,71),
        [10092910]=new("堕落水晶项链 组装图",10092849,100,1,int.MaxValue,false,71),
        [10092912]=new("堕落水晶手镯 组装图",10092849,100,1,int.MaxValue,false,71),
        [10092911]=new("堕落水晶戒指 组装图",10092849,100,1,int.MaxValue,false,71),
        [10092764]=new("牛头械王的变身药水",10092845,10,1,int.MaxValue,false,1005),
        [10092913]=new("贸易商出售的生命药剂 A",10092844,10,25,34,false,1005,1006),
        [10092914]=new("贸易商出售的生命药剂 B",10092845,10,35,44,false,1005,1006),
        [10092915]=new("贸易商出售的生命药剂 C",10092846,10,45,54,false,1005,1006),
        [10092916]=new("贸易商出售的生命药剂 D",10092847,10,55,64,false,1005,1006),
        [10092917]=new("贸易商出售的生命药剂 E",10092848,10,65,85,false,1005,1006),
        [10092928]=new("贸易商出售的魔力药剂 A",10092844,10,25,34,false,1005,1006),
        [10092929]=new("贸易商出售的魔力药剂 B",10092845,10,35,44,false,1005,1006),
        [10092930]=new("贸易商出售的魔力药剂 C",10092846,10,45,54,false,1005,1006),
        [10092931]=new("贸易商出售的魔力药剂 D",10092847,10,55,64,false,1005,1006),
        [10092932]=new("贸易商出售的魔力药剂 E",10092848,10,65,85,false,1005,1006),
        [10092918]=new("贸易商出售的生命秘药 A",10092844,20,25,34,false,1005,1006),
        [10092919]=new("贸易商出售的生命秘药 B",10092845,20,35,44,false,1005,1006),
        [10092920]=new("贸易商出售的生命秘药 C",10092846,20,45,54,false,1005,1006),
        [10092921]=new("贸易商出售的生命秘药 D",10092847,20,55,64,false,1005,1006),
        [10092922]=new("贸易商出售的生命秘药 E",10092848,20,65,85,false,1005,1006),
        [10092933]=new("贸易商出售的魔力秘药 A",10092844,20,25,34,false,1005,1006),
        [10092934]=new("贸易商出售的魔力秘药 B",10092845,20,35,44,false,1005,1006),
        [10092935]=new("贸易商出售的魔力秘药 C",10092846,20,45,54,false,1005,1006),
        [10092936]=new("贸易商出售的魔力秘药 D",10092847,20,55,64,false,1005,1006),
        [10092937]=new("贸易商出售的魔力秘药 E",10092848,20,65,85,false,1005,1006),
        [10092923]=new("贸易商出售的生命圣药 A",10092844,30,25,34,false,1005,1006),
        [10092924]=new("贸易商出售的生命圣药 B",10092845,30,35,44,false,1005,1006),
        [10092925]=new("贸易商出售的生命圣药 C",10092846,30,45,54,false,1005,1006),
        [10092926]=new("贸易商出售的生命圣药 D",10092847,30,55,64,false,1005,1006),
        [10092927]=new("贸易商出售的生命圣药 E",10092848,30,65,85,false,1005,1006),
        [10092938]=new("贸易商出售的魔力圣药 A",10092844,30,25,34,false,1005,1006),
        [10092939]=new("贸易商出售的魔力圣药 B",10092845,30,35,44,false,1005,1006),
        [10092940]=new("贸易商出售的魔力圣药 C",10092846,30,45,54,false,1005,1006),
        [10092941]=new("贸易商出售的魔力圣药 D",10092847,30,55,64,false,1005,1006),
        [10092942]=new("贸易商出售的魔力圣药 E",10092848,30,65,85,false,1005,1006),
        [10092741]=new("哥布林的变身药水",10092845,10,1,int.MaxValue,false,1006),
        [10092845]=new("红色转移晶石",10092844,3,1,int.MaxValue,false,1007),
        [10092846]=new("白色转移晶石",10092845,3,1,int.MaxValue,false,1007),
        [10092847]=new("黑色转移晶石",10092846,3,1,int.MaxValue,false,1007),
        [10092848]=new("金色转移晶石",10092847,3,1,int.MaxValue,false,1007),
        [10092849]=new("七彩转移晶石",10092848,3,1,int.MaxValue,false,1007),
        [10092956]=new("拉特利亚精灵之符",10092844,10,1,int.MaxValue,false,1007),
        [10092955]=new("瑟利斯特精灵之符",10092845,10,1,int.MaxValue,false,1007),
        [10092958]=new("艾丽西娅精灵之符",10092846,10,1,int.MaxValue,false,1007),
        [10092957]=new("希德精灵之符",10092847,10,1,int.MaxValue,false,1007),
        [10093341]=new("免罪符",10092849,5,1,int.MaxValue,false,1007),
        [10093342]=new("瞬移胶囊 (死亡港口)",10092849,10,1,int.MaxValue,false,101),
        [10093343]=new("瞬移胶囊 (纷争之森)",10092849,10,1,int.MaxValue,false,101),
        [10093344]=new("瞬移胶囊 (云雾雪山)",10092849,10,1,int.MaxValue,false,101),
        [10093345]=new("瞬移胶囊 (消失的村庄)",10092849,10,1,int.MaxValue,false,101),
        [10093346]=new("瞬移胶囊 (魔女庄园)",10092849,10,1,int.MaxValue,false,101),
        [10092885]=new("[遗]远古精灵的秘药 (蓝)",10092844,100,25,34,false,101),
        [10092886]=new("[遗]远古精灵的秘药 (红)",10092845,100,35,44,false,101),
        [10092887]=new("[遗]远古精灵的秘药 (白)",10092846,100,45,54,false,101),
        [10092888]=new("[遗]远古精灵的秘药 (黑)",10092847,100,55,64,false,101),
        [10092889]=new("[遗]远古精灵的秘药 (金)",10092848,100,65,74,false,101),
        [10092890]=new("[遗]远古精灵的秘药 (炫)",10092849,20,75,84,false,101),
        [10092891]=new("[遗]远古精灵的灵药 (蓝)",10092844,300,25,34,false,101),
        [10092892]=new("[遗]远古精灵的灵药 (红)",10092845,300,35,44,false,101),
        [10092893]=new("[遗]远古精灵的灵药 (白)",10092846,300,45,54,false,101),
        [10092894]=new("[遗]远古精灵的灵药 (黑)",10092847,300,55,64,false,101),
        [10092895]=new("[遗]远古精灵的灵药 (金)",10092848,300,65,74,false,101),
        [10092896]=new("[遗]远古精灵的灵药 (炫)",10092849,60,75,84,false,101),
    };

    internal static bool Shop(uint shop) => shop is 71 or 101 or 1005 or 1006 or 1007;
    internal static bool ExperiencePotion(long item) => item is >=10092885 and <=10092896;
    internal static Offer? Offered(uint shop,uint item) => Shop(shop) && Goods.TryGetValue(item,out var offer) &&
        (offer.Shop==shop || offer.Other==shop) ? offer : null;
    internal static bool WithinLevel(long item,int level) =>
        !Goods.TryGetValue(item,out var offer) || (level>=offer.Min && level<=offer.Max);
    internal static string LevelHint(long item) => Goods.TryGetValue(item,out var offer)
        ? $"{offer.Name}适用于 Lv.{offer.Min}～{offer.Max} 的角色" : "角色等级不符";
    internal static bool Machine(long item) => item is >=10093701 and <=10093705;
    private static (int Min,int Max) TargetRange(long item) => item switch
    {
        10093701 => (1,29),
        10093702 => (30,39),
        10093703 => (40,49),
        10093704 => (50,59),
        10093705 => (60,69),
        _ => (1,0)
    };
    internal static bool CanUpgrade(long machine,int roleLevel,int equipLevel,int from)
    {
        var range=TargetRange(machine);
        return WithinLevel(machine,roleLevel) && equipLevel>=range.Min && equipLevel<=range.Max && from is >=0 and <=9;
    }
    internal static string UpgradeHint(long machine)
    {
        var range=TargetRange(machine);
        return $"{LevelHint(machine)}，请在城镇选择 Lv.{range.Min}～{range.Max}、强化低于 +10 且未锁定的普通强化装备。未扣强化器。";
    }
}
