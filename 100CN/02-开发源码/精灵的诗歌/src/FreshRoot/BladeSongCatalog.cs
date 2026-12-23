using System;
using System.Linq;

namespace FreshRoot;

// 2022-04-21 成长加速作战！本版沿用了早期刃影文件名和控制键。
// - 任务表：pvf/curated/songofbladespeceventscript.evt.txt
//   （event/songofbladespeceventscript.evt，[control panel] 原文
//   `event_2107_song_of_blade` `2020-02-01 06:00:00` `2022-06-16 06:00:00`，
//   [exp reward mail info] 指向 event_368_mail_*，任务文本指向 event_851_*）。
//   机械解析固化：57 条任务，[index] 1..57 无缺号；类别 0=日常/周常 5 条、
//   1=成长 12 条、2=20 条、3=20 条。
// - [achieve info] 四个数按 S100 目录字段形状读作
//   目标数 / 未知（本脚本恒为 0，原文无说明，不猜）/ 奖励物品 / 奖励数量。
//   任务 17「达到Lv100」奖励物品为 0，即原文没有给奖励物品。
// - [enable mission reward] N：奖励解锁前置任务 index，无此节记 -1。
//   语义（前置完成还是前置已领才解锁）原文没写，待实测。
// - [reset type]：1=每日（任务 1/2/3）、2=每周（任务 4/5），无此节记 0。
//   脚本未另写日界线，沿用本服地下城计数的北京时间 06:00 / 周四 06:00。
public static class BladeSongCatalog
{
    // 本地活动控制及存档键使用 2107，客户端的任务活动为 851。
    public const ushort ActivityId = 2107;
    // 本区 string/event.chn.str 的 event_368_mail_title_01、event_368_mail_msg_01。
    public const string GrowthTitle = "成长加速作战！";
    public const string GrowthMailBody = "[成长加速作战！]活动奖励已送达， 请注意查收。";
    public const int GrowthWelcomeBox = 490025807;

    internal static bool IsOpen(ActivityControl.Snapshot snapshot)
    {
        return snapshot.MasterEnabled && snapshot.Events.Any(e => e.Id == ActivityId && e.Enabled);
    }

    public sealed record Mission(
        int Id, int Category, int ResetType, int Target, int AchieveUnknown,
        int RewardItem, int RewardCount, int[] Conditions, string Type,
        int EnableMissionReward, string Text);

    public static readonly Mission[] Missions =
    {
        new(1, 0, 1, 1, 0, 490025849, 5, Array.Empty<int>(), "daily login", -1, "活动角色每日登录游戏"),
        new(2, 0, 1, 5, 0, 490025856, 1, new[]{100000151,100002511,100002512}, "dungeon clear", -1, "通关5次智慧的引导/裂缝注视者/ 终末的引导"),
        new(3, 0, 1, 5, 0, 490026027, 1, new[]{400002101,400002102,400002103,400002104}, "dungeon clear", -1, "通关5次成长资源地下城"),
        new(4, 0, 2, 20, 0, 490025852, 1, Array.Empty<int>(), "clear proper dungeon", -1, "通关20次推荐地下城"),
        new(5, 0, 2, 30, 0, 490025853, 2, Array.Empty<int>(), "clear proper dungeon", -1, "通关30次推荐地下城"),
        new(6, 1, 0, 4, 0, 490025839, 4, new[]{7,8,9,10}, "clear mission", -1, ""),
        new(7, 1, 0, 1, 0, 490025835, 1, new[]{1}, "character awakening", -1, "活动角色完成一次觉醒任务"),
        new(8, 1, 0, 1, 0, 490025836, 1, new[]{649}, "clear quest", -1, "开启辅助装备栏"),
        new(9, 1, 0, 1, 0, 490025837, 1, new[]{650}, "clear quest", -1, "开启魔法石栏"),
        new(10, 1, 0, 1, 0, 490025838, 1, new[]{2}, "character awakening", -1, "活动角色完成二次觉醒任务"),
        new(11, 1, 0, 4, 0, 490025847, 1, new[]{12,13,14,15}, "clear mission", 6, ""),
        new(12, 1, 0, 1, 0, 490025840, 1, new[]{32}, "equip item", 6, "装备勋章"),
        new(13, 1, 0, 1, 0, 490025841, 1, new[]{2}, "use awakening skill", 6, "使用1次二次觉醒技能"),
        new(14, 1, 0, 1, 0, 490025842, 1, new[]{2636}, "clear quest", 6, "开启耳环栏"),
        new(15, 1, 0, 1, 0, 490025846, 1, Array.Empty<int>(), "set switching skill", 6, "获得Buff强化效果"),
        new(16, 1, 0, 1, 0, 490025848, 1, new[]{17}, "clear mission", -1, ""),
        new(17, 1, 0, 100, 0, 0, 0, Array.Empty<int>(), "character levelup", 11, "达到Lv100"),
        new(18, 2, 0, 4, 0, 490025855, 1, new[]{19,20,21,22}, "clear mission", 16, ""),
        new(19, 2, 0, 1, 0, 490025854, 2, new[]{3}, "character awakening", 16, "完成三次觉醒"),
        new(20, 2, 0, 1, 0, 490025854, 2, new[]{100000151,100002511,100002512}, "dungeon clear", 16, "通关1次智慧的引导/裂缝注视者/ 终末的引导"),
        new(21, 2, 0, 5, 0, 490025854, 2, new[]{100000151,100002511,100002512}, "dungeon clear", 16, "通关5次智慧的引导/裂缝注视者/ 终末的引导"),
        new(22, 2, 0, 1, 0, 490025854, 2, new[]{3}, "use awakening skill", 16, "使用1次三次觉醒技能"),
        new(23, 2, 0, 4, 0, 490025860, 1, new[]{24,25,26,27}, "clear mission", 18, ""),
        new(24, 2, 0, 30, 0, 490025856, 1, new[]{100000151,100002511,100002512}, "dungeon clear", 18, "通关30次智慧的引导/裂缝注视者/ 终末的引导"),
        new(25, 2, 0, 60, 0, 490025856, 1, new[]{100000151,100002511,100002512}, "dungeon clear", 18, "通关60次智慧的引导/裂缝注视者/ 终末的引导"),
        new(26, 2, 0, 15, 0, 490025857, 1, new[]{400002101}, "dungeon clear", 18, "通关15次"),
        new(27, 2, 0, 15, 0, 490025858, 1, new[]{400002102}, "dungeon clear", 18, "通关15次"),
        new(28, 2, 0, 4, 0, 490025990, 1, new[]{29,30,31,32}, "clear mission", 23, ""),
        new(29, 2, 0, 90, 0, 490025856, 1, new[]{100000151,100002511,100002512}, "dungeon clear", 23, "通关90次智慧的引导/裂缝注视者/ 终末的引导"),
        new(30, 2, 0, 120, 0, 490025856, 1, new[]{100000151,100002511,100002512}, "dungeon clear", 23, "通关120次智慧的引导/裂缝注视者/ 终末的引导"),
        new(31, 2, 0, 30, 0, 490025857, 1, new[]{400002101}, "dungeon clear", 23, "通关30次"),
        new(32, 2, 0, 30, 0, 490025858, 1, new[]{400002102}, "dungeon clear", 23, "通关30次"),
        new(33, 2, 0, 4, 0, 490025859, 1, new[]{34,35,36,37}, "clear mission", 28, ""),
        new(34, 2, 0, 150, 0, 490025848, 1, new[]{100000151,100002511,100002512}, "dungeon clear", 28, "通关150次智慧的引导/裂缝注视者/ 终末的引导"),
        new(35, 2, 0, 180, 0, 490025848, 1, new[]{100000151,100002511,100002512}, "dungeon clear", 28, "通关180次智慧的引导/裂缝注视者/ 终末的引导"),
        new(36, 2, 0, 45, 0, 490025857, 1, new[]{400002101}, "dungeon clear", 28, "通关45次"),
        new(37, 2, 0, 45, 0, 490025858, 1, new[]{400002102}, "dungeon clear", 28, "通关45次"),
        new(38, 3, 0, 4, 0, 490026170, 1, new[]{39,40,41,42}, "clear mission", 33, ""),
        new(39, 3, 0, 10, 0, 490025861, 1, new[]{400002103}, "dungeon clear", 33, "通关10次"),
        new(40, 3, 0, 20, 0, 490025861, 1, new[]{400002103}, "dungeon clear", 33, "通关20次"),
        new(41, 3, 0, 35, 0, 490025861, 1, new[]{400002103}, "dungeon clear", 33, "通关35次"),
        new(42, 3, 0, 50, 0, 490025861, 1, new[]{400002103}, "dungeon clear", 33, "通关50次"),
        new(43, 3, 0, 4, 0, 490026173, 1, new[]{44,45,46,47}, "clear mission", 38, ""),
        new(44, 3, 0, 10, 0, 490025869, 1, new[]{400002104}, "dungeon clear", 38, "通关10次"),
        new(45, 3, 0, 20, 0, 490025869, 1, new[]{400002104}, "dungeon clear", 38, "通关20次"),
        new(46, 3, 0, 35, 0, 490025869, 1, new[]{400002104}, "dungeon clear", 38, "通关35次"),
        new(47, 3, 0, 50, 0, 490025869, 1, new[]{400002104}, "dungeon clear", 38, "通关50次"),
        new(48, 3, 0, 4, 0, 490025863, 1, new[]{49,50,51,52}, "clear mission", 43, ""),
        new(49, 3, 0, 1, 0, 490026171, 1, new[]{6}, "clear raid", 43, "通关1次希洛克攻坚战 (任意模式)"),
        new(50, 3, 0, 2, 0, 490025862, 1, new[]{6}, "clear raid", 43, "通关2次希洛克攻坚战 (任意模式)"),
        new(51, 3, 0, 1, 0, 490026173, 1, new[]{7}, "clear raid", 43, "通关1次奥兹玛攻坚战 (任意模式)"),
        new(52, 3, 0, 2, 0, 490026173, 1, new[]{7}, "clear raid", 43, "通关2次奥兹玛攻坚战 (任意模式)"),
        new(53, 3, 0, 4, 0, 490025991, 1, new[]{54,55,56,57}, "clear mission", 48, ""),
        new(54, 3, 0, 3, 0, 490026171, 1, new[]{6}, "clear raid", 48, "通关3次希洛克攻坚战 (任意模式)"),
        new(55, 3, 0, 4, 0, 490026172, 1, new[]{6}, "clear raid", 48, "通关4次希洛克攻坚战 (任意模式)"),
        new(56, 3, 0, 3, 0, 490025870, 1, new[]{7}, "clear raid", 48, "通关3次奥兹玛攻坚战 (任意模式)"),
        new(57, 3, 0, 4, 0, 490026173, 1, new[]{7}, "clear raid", 48, "通关4次奥兹玛攻坚战 (任意模式)"),
    };

    public static Mission MissionById(int id) => Missions.FirstOrDefault(m => m.Id == id);

    // 本版 490025001/chn_4900258*.stk 及 string/stackable.chn.str 的对应达成礼盒。
    // 只处理 368 的主动领取，不套用 event_193 的自动奖励。
    public sealed record LevelReward(int Level, int Item, int Count);
    public static readonly LevelReward[] LevelRewards =
    {
        new(10, 490025811, 1), new(20, 490025814, 1), new(30, 490025816, 1),
        new(40, 490025818, 1), new(50, 490025820, 1), new(60, 490025822, 1),
        new(70, 490025825, 1), new(80, 490025827, 1), new(90, 490025828, 1),
        new(95, 490025831, 1), new(100, 490025832, 1)
    };

    // 2022-04-21 同期说明：53 级指定从 50 级礼盒起领，未满 10 级要先升到 10。
    // 首档取绑定时等级决定，不因升级、重登或一次跨越多档而跳过尚未领取的礼盒。
    internal static LevelReward? NextLevelReward(int initial, int claimed, int current)
    {
        // 无法确认旧档绑定等级时，不从 10 级开始盲目补发。
        if (initial is < 1 or > 100 || current < initial) return null;
        int first = LevelRewards.LastOrDefault(r => r.Level <= initial)?.Level ?? LevelRewards[0].Level;
        return LevelRewards.FirstOrDefault(r => r.Level >= first && r.Level > claimed && r.Level <= current);
    }

    // 修炼等级表 / 徽记兑换表：缺口。手头原文（evt + characgrowth etc）
    // 里没有修炼等级经验表，也没有徽记兑换表；成长通行证脚本是 2111 线
    // （无字节证据，不发），不能拿它的 pass 表冒充。留空，状态字段先行。
    public sealed record TrainLevel(int Level, long Exp);
    public static readonly TrainLevel[] TrainLevels = Array.Empty<TrainLevel>();
    public sealed record BadgeExchange(string Key, int CostItem, int CostCount, int Item, int Count);
    public static readonly BadgeExchange[] BadgeExchanges = Array.Empty<BadgeExchange>();

    // characgrowtheventdungeon.etc.txt 原文（活动角色/专属副本约束，
    // 地下城线与任务线共用；经验惩罚/加成表不在核心协议范围，未收录）：
    // [max creation count] 1——每账号最多 1 个活动角色。
    public const int MaxCreationCount = 1;
    // [acceptable quest list] 原文顺序。
    public static readonly int[] AcceptableQuestIds =
    {
        12443, 12444, 12445, 12446, 12450, 12451, 12452, 12453, 12454, 12455,
        12456, 12457, 12458, 12459, 12460, 12461, 649, 650, 674, 675, 2635,
        2636, 12486, 12487, 12488, 12489, 12490, 12491, 12492, 12493, 12494,
        12495, 12496, 12497,
    };
    // [recommend level by stage]：阶段 1..10 的推荐等级区间（原文五元组
    // 阶段/下限/上限，逐行抄录）。
    public static readonly (int Stage, int MinLevel, int MaxLevel)[] RecommendLevelByStage =
    {
        (1, 17, 27), (2, 28, 36), (3, 37, 45), (4, 46, 53), (5, 54, 62),
        (6, 63, 71), (7, 72, 81), (8, 82, 91), (9, 92, 99), (10, 100, 100),
    };
}
