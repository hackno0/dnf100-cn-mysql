using System;
using System.Linq;
using System.Text.Json.Nodes;

namespace FreshRoot;

public sealed partial class CharStore
{
    internal CharRow? EnterLevelAcceleration(CharRow expected, LevelAcceleration.Route route)
    {
        if (!route.Levels.Contains(expected.Level) || expected.Level is < 1 or >= 100 ||
            !GetBladeSong(expected.AccountId, expected.Id).HasAcceleration(expected.Id)) return null;
        var normalized = NormalizeFatigueState(expected.StateJson, DateTimeOffset.UtcNow);
        var root = JsonNode.Parse(normalized)!.AsObject();
        int fatigue = root["fatigue"]?.GetValue<int>() ?? GetFatigue(expected);
        int cost = GmPanelRates.Cost(route.Fatigue);
        if (fatigue < cost) return null;
        root["fatigue"] = fatigue - cost;
        return CommitCharacterState(expected, root.ToJsonString());
    }

    // [dungeon clear exp] 是每张图的固定值。首图 5260 正好是 1→5 级所需的累计经验。
    // 既不乘普通副本倍率，也不附带刃影或普通击杀经验。沿用角色升级、技能授予和并发提交。
    internal CharRow? FinishLevelAcceleration(CharRow expected, LevelAcceleration.Route route,
        bool assaultPotion, bool joann, uint entryPet, int paidFatigue, out uint credited)
    {
        credited = 0;
        if (!route.Levels.Contains(expected.Level) || expected.Level >= 100 ||
            !GetBladeSong(expected.AccountId, expected.Id).HasAcceleration(expected.Id)) return null;
        ulong before = Math.Max(GetExp(expected), TotalExpForLevel(expected.Level));
        ulong cap = TotalExpForLevel(100);
        if (before >= cap) return null;
        ulong experience = route.ClearExp;
        if (assaultPotion) experience = experience * 3 / 2;
        if (joann) experience *= 2;
        credited = (uint)Math.Min(cap - before, experience);
        ulong total = before + credited;
        int level = LevelForTotalExp(total);
        // Unlike a normal C46, this branch never runs RecordQuestClear. Apply the same
        // paid-fatigue rule only to the pet present on entry, in the same character save.
        string state = WithExpAndLevel(expected.StateJson, total, level);
        state = PetProgress.Grow(expected, state, entryPet, Math.Min(paidFatigue, route.Fatigue));
        return CommitCharacterState(expected, state, level);
    }
}
