using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;

namespace FreshRoot;

// 阿拉德战令（活动 2520 阿拉德探险记）赛季数据。
// 来源：客户端 Script.pvf 的 etc/chn_battlepass.etc（PVF entry 2021071），
// 机械转换，不是手写数值。文件以 EmbeddedResource 编进 DLL
// （见 FreshRoot.csproj），加载方式与 QuestCatalog 的 quest-catalog.json 相同。
public static class BattlePassCatalog
{
    public sealed record Mission(int Id, int Required, int Exp, int Type, int Param, string Name);
    public sealed record Reward(int Item, int Count, int Track);
    public sealed record Data(int Certificate, int Package, int WeeklyClaimLimit, int GoldenRatio,
        Mission[] Missions, int[][] Daily, int[][] Weekly, int[] Seasonal,
        Dictionary<string, Reward[]> Rewards, Dictionary<string, int> Exp, int CeraConsumptionPercent=50);

    private static readonly Lazy<Data> _data = new(() =>
    {
        var asm = typeof(BattlePassCatalog).Assembly;
        using var input = asm.GetManifestResourceStream(asm.GetManifestResourceNames().Single(n => n.EndsWith("battlepass-catalog.json")))!;
        return JsonSerializer.Deserialize<Data>(input)!;
    });

    public static Data Value => _data.Value;

    public static Mission MissionById(int id) => Value.Missions.FirstOrDefault(m => m.Id == id);

    // Exp 表是“离开该等级所需经验”，100 级为 0（没有下一级）。
    public static int ExpForLevel(int level) => Value.Exp.TryGetValue(level.ToString(), out var e) ? e : 0;

    public static Reward[] RewardsForLevel(int level) => Value.Rewards.TryGetValue(level.ToString(), out var r) ? r : Array.Empty<Reward>();
}
