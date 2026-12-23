#nullable enable
using System;
using System.Collections.Generic;

namespace CN100.Mods;

// 合并器和单机服务共享的纯数据协议。无二进制插件、程序集路径或数据库操作。
internal sealed class ModRules
{
    public int Version {get;init;} = 1;
    public string Pvf {get;set;} = "";
    [System.Text.Json.Serialization.JsonIgnore(Condition=System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public string? Sanctuary224 {get;set;}
    // 本版灵魂仓库有固定槽位，只有提供对应物品售价的作品才允许售出。
    [System.Text.Json.Serialization.JsonIgnore(Condition=System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public Dictionary<long,int>? SoulSales {get;set;}
    public Dictionary<long,string> Gifts {get;init;} = new();
    public Dictionary<long,int> StackLimits {get;init;} = new();
    public Dictionary<long,Bead> Beads {get;init;} = new();
    public Dictionary<uint,int> CardFame {get;init;} = new();
    public sealed record Bead(uint Card,int Parts,int MinRarity,int CoolTime);
    public Dictionary<long,string> Kinds {get;init;} = new();
    public Dictionary<long,string> Binding {get;init;} = new();
    [System.Text.Json.Serialization.JsonIgnore(Condition=System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public Dictionary<long,Flag>? Flags {get;set;}
    public sealed record Flag(int Rarity,int Level,string[] Jobs,bool Restricted,int Fame);
    public Dictionary<long,Avatar> Avatars {get;init;} = new();
    public Dictionary<uint,Pet> Pets {get;init;} = new();
    public List<long> Travel {get;init;} = new();
    public List<Sale> Shop {get;init;} = new();

    // MOD-0002 0.5.2。仅合并成功且所有根盒和售卖渠道配套时写入。
    // 原版、停用及旧版作品没有这个字段，保持原规则。
    [System.Text.Json.Serialization.JsonIgnore(Condition=System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault)]
    public bool CollectionMall {get;set;}
    // 旧版金币开关不授予点券购买权限。仅在礼包表与展示资料全部编译完成时写入新单价。
    [System.Text.Json.Serialization.JsonIgnore(Condition=System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault)]
    public int CollectionCera {get;set;}
    internal const int CollectionPrice=2000;
    internal const uint FirstCollectionSale=1999101;
    // 依据历代礼包 02-森中仙灵在售.csv，按 82 普通、14 至尊固定顺序。子盒不在表中。
    internal static ReadOnlySpan<uint> CollectionRoots =>
    [
        490947306,490950992,490946078,490961997,490947307,490950993,490946076,490947308,
        490946075,490946074,490947309,490946073,490946072,490962985,490960016,490947310,
        490946071,490946070,490963722,490947311,490946069,490946068,490946067,490963840,
        490967908,490946062,490947312,490946061,490946063,490946066,490946064,490946065,
        490940210,490947313,490946058,490946060,490946059,490960118,490947314,490946057,
        490946056,490945962,490947096,490945965,490947315,490945963,490947321,490945967,
        490945966,490947330,490947327,490945131,490947316,490947326,490947323,490947328,
        490947324,490960133,490947325,490947689,490960170,490946705,490945699,490946602,
        490947107,490945387,490946676,490946004,490947329,490947186,490949153,490947815,
        490949024,490949582,490947864,490948532,490949620,490950354,490950470,490950858,
        490951011,490960057,490967583,490960121,490960132,490960134,490945439,490946035,
        490946019,490948162,490948632,490948161,490947999,490949630,490950552,490950902,
    ];
    internal static uint CollectionItem(uint sale)
    {
        uint offset=unchecked(sale-FirstCollectionSale);
        return offset<CollectionRoots.Length ? CollectionRoots[(int)offset] : 0;
    }
    internal static ReadOnlySpan<uint> ForestImports =>
    [
        490712378,490718507,490718089,490719662,490719042,490717909,490716381,490718429,
    ];
    public sealed record Avatar(string[] Jobs,int[] Options,int AbilityCase);
    public sealed record Pet(int Species,byte Start,byte Max);
    public sealed record Sale(uint Npc,uint ShopId,uint Item,int Price,int Jobs,int Limit,
        [property:System.Text.Json.Serialization.JsonIgnore(Condition=System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault)] uint Material=0,
        [property:System.Text.Json.Serialization.JsonIgnore(Condition=System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault)] int Cera=0);
    [System.Text.Json.Serialization.JsonIgnore(Condition=System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public Dictionary<long,Coin>? Coins {get;set;}
    public sealed record Coin(int Sell,int DropPerTenThousand);

    // 本版职业共用的上衣技能表，值是 100CN 原版技能选项样本。
    public static int CoatSample(int index) => index switch
    {
        50=>40776,150=>44787,250=>48775,350=>52737,450=>56662,550=>1640037,
        650=>2740557,750=>2742176,850=>107500184,1150=>112500103,1250=>413500019,
        1350=>414500002,1450=>415500001,1550=>416500076,_=>0
    };
}
