using System.Linq;
// Equipment repair price, grade and maximum durability are exported from the current Script.pvf.
using System;
using System.Collections.Generic;

namespace FreshRoot;

public static class RepairCatalog
{
	// PVF equipment/pricetable.tbl
	public const float RepairRate = 0.08415f;
	public const int QuickRepairPercent = 150;

	// etc/upgrade.etc "repair cost rate by upgrade level"（108 项）。
	// 本版 108 项均为 1。见 FIX-0008/修理强化原文/ etc/upgrade.etc。
	public static readonly float[] UpgradeMultipliers = new float[108]
	{
		1.0f, 1.0f, 1.0f, 1.0f, 1.0f, 1.0f, 1.0f, 1.0f, 1.0f, 1.0f,
		1.0f, 1.0f, 1.0f, 1.0f, 1.0f, 1.0f, 1.0f, 1.0f, 1.0f, 1.0f,
		1.0f, 1.0f, 1.0f, 1.0f, 1.0f, 1.0f, 1.0f, 1.0f, 1.0f, 1.0f,
		1.0f, 1.0f, 1.0f, 1.0f, 1.0f, 1.0f, 1.0f, 1.0f, 1.0f, 1.0f,
		1.0f, 1.0f, 1.0f, 1.0f, 1.0f, 1.0f, 1.0f, 1.0f, 1.0f, 1.0f,
		1.0f, 1.0f, 1.0f, 1.0f, 1.0f, 1.0f, 1.0f, 1.0f, 1.0f, 1.0f,
		1.0f, 1.0f, 1.0f, 1.0f, 1.0f, 1.0f, 1.0f, 1.0f, 1.0f, 1.0f,
		1.0f, 1.0f, 1.0f, 1.0f, 1.0f, 1.0f, 1.0f, 1.0f, 1.0f, 1.0f,
		1.0f, 1.0f, 1.0f, 1.0f, 1.0f, 1.0f, 1.0f, 1.0f, 1.0f, 1.0f,
		1.0f, 1.0f, 1.0f, 1.0f, 1.0f, 1.0f, 1.0f, 1.0f, 1.0f, 1.0f,
		1.0f, 1.0f, 1.0f, 1.0f, 1.0f, 1.0f, 1.0f, 1.0f
	};

	// (Price, Grade, Maximum) —— .equ 实测值。称号（400330435）无 [durability]，不可修，不在表内。
	// 101011020 太刀 / 100160672 护肩 / 100060745 上衣 / 100210696 腰带 / 100110732 下装 / 100260712 鞋。
    private static readonly Dictionary<int,(int Price,int Grade,int Maximum)> Rules=LoadRules();
    private static Dictionary<int,(int Price,int Grade,int Maximum)> LoadRules(){
        var asm=typeof(RepairCatalog).Assembly;
        using var input=asm.GetManifestResourceStream("FreshRoot.equipment-repair.json")!;
        return System.Text.Json.JsonSerializer.Deserialize<Dictionary<int,int[]>>(input)!
            .ToDictionary(pair=>pair.Key,pair=>(pair.Value[0],pair.Value[1],pair.Value[2]));
    }

	public static (int Price, int Grade, int Maximum)? Rule(int itemId)
	{
		return Rules.TryGetValue(itemId, out var r) ? r : null;
	}

	// 耐久上限（PVF [durability]）；未知/不可修返回 0。
	public static int MaxDurability(int itemId)
	{
		return Rules.TryGetValue(itemId, out var r) ? r.Maximum : 0;
	}

	public static bool IsRepairable(int itemId)
	{
		return Rules.ContainsKey(itemId);
	}

	// S100 Cost：(Price*(Grade+5)/10) * rate / Maximum * (Maximum-current)
	//   * multiplier[reinforcement] * (quick ? quickPercent*0.01 : 1) + 0.5，截断。
	// current >= Maximum 时费用 0。reinforcement = 物品 raw[10]（强化等级，0-107）。
	public static long Cost(int itemId, int current, byte reinforcement, bool quick)
	{
		var rule = Rule(itemId);
		if (rule == null) return 0;
		int max = rule.Value.Maximum;
		if (current >= max) return 0;
		if (current < 0) current = 0;
		double mult = (reinforcement < UpgradeMultipliers.Length)
			? UpgradeMultipliers[reinforcement]
			: 1.0;
		double cost = (rule.Value.Price * (rule.Value.Grade + 5) / 10.0)
			* RepairRate / max * (max - current) * mult;
		if (quick) cost *= QuickRepairPercent * 0.01;
		cost += 0.5;
		return (long)cost;
	}
}
