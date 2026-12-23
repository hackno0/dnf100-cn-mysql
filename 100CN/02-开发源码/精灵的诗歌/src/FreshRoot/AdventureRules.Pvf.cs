// 100CN etc/adventurersystem/adventurersystem2018.etc. Generated in FIX-0004.
#nullable enable
namespace FreshRoot;

internal static partial class AdventureRules
{
    internal const int MaximumLevel = 40;
    internal const int ExperiencePercent = 30;
    internal const int CapsuleCapacity = 116914950;
    internal const int CapsuleUnit = 11691495;
    internal const int CapsuleMaxCount = 10;
    internal const int CapsuleMinLevel = 50;
    internal const int CapsuleMaxLevel = 94;
    internal const int CapsuleReward = 1000000;
    internal const int PointsLimit = 250;
    internal const int PointInterval = 15000000;
    private static readonly ulong[] Required = [0,
        0UL, 500000000UL, 530000000UL, 561800000UL, 595508000UL,
        631238480UL, 669112788UL, 709259556UL, 751815129UL, 796924037UL,
        844739479UL, 895423848UL, 949149279UL, 1006098235UL, 1066464130UL,
        1130451977UL, 1198279096UL, 1270175842UL, 1346386392UL, 1427169576UL,
        1512799751UL, 1603567736UL, 1699781800UL, 1801768708UL, 1909874830UL,
        2024467320UL, 2145935359UL, 2274691481UL, 2411172970UL, 2555843348UL,
        2709193949UL, 2871745586UL, 3044050321UL, 3226693340UL, 3420294941UL,
        9616082053UL, 17603507941UL, 27587790301UL, 39568929133UL, 51550067965UL,
    ];
    private static readonly int[] Attribute = [0, 0, 10, 30, 50, 70, 90, 110, 125, 140, 155, 170, 185, 185, 185, 185, 200, 200, 215, 215, 230, 230, 230, 230, 230, 245, 245, 245, 245, 245, 260, 260, 260, 260, 260, 275, 275, 275, 275, 275, 290];
    private static readonly int[] ClearPercent = [0, 0, 10, 10, 10, 10, 10, 10, 10, 10, 10, 10, 10, 10, 10, 10, 10, 10, 10, 10, 10, 10, 10, 10, 10, 10, 10, 10, 10, 10, 10, 10, 10, 10, 10, 10, 10, 10, 10, 10, 10];
    private static readonly int[] CollectionBranches = [62, 30, 62, 62, 30, 30, 30, 30, 62, 2, 2, 62, 30, 30, 30, 30];
    internal static ShopItem? Product(long item) => item switch
    {
        10304122 => new(10304122, 2, 1, 20, 0, 94, 7, 1800000, ShopEffect.QuestExp, 0, 0),
        10303908 => new(10303908, 4, 1, 7, 10, 19, 7, 1000, ShopEffect.Level, 0, 0),
        10303909 => new(10303909, 6, 2, 7, 20, 29, 7, 1000, ShopEffect.Level, 0, 0),
        10303910 => new(10303910, 8, 4, 7, 30, 39, 7, 1000, ShopEffect.Level, 0, 0),
        10303911 => new(10303911, 10, 6, 5, 40, 49, 7, 1000, ShopEffect.Level, 0, 0),
        10303912 => new(10303912, 12, 8, 5, 50, 69, 7, 1000, ShopEffect.Level, 0, 0),
        10303913 => new(10303913, 15, 12, 2, 70, 85, 7, 1000, ShopEffect.Level, 0, 0),
        10312577 => new(10312577, 20, 50, 3, 86, 89, 7, 1000, ShopEffect.Level, 0, 0),
        10312578 => new(10312578, 25, 70, 2, 90, 94, 7, 1000, ShopEffect.Level, 0, 0),
        10303916 => new(10303916, 10, 50, 1, 75, 100, 7, 1000, ShopEffect.Awakening, 0, 0),
        10303917 => new(10303917, 15, 100, 1, 60, 100, 7, 1000, ShopEffect.Slot, 674, 649),
        10303918 => new(10303918, 20, 150, 1, 65, 100, 7, 1000, ShopEffect.Slot, 675, 650),
        10303919 => new(10303919, 25, 200, 1, 90, 100, 7, 1000, ShopEffect.Slot, 2635, 2636),
        _ => null
    };
}
