using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json.Nodes;

namespace FreshRoot;

public static partial class QuestCatalog
{
    // CN100 的城镇、选图、频道与专用入口。这里只收完成条件，不收剧情图的
    // 进行中条件、转职、觉醒、次数、门票或没有现行任务的旧编号。
    // MOD-0015 与 FIX-0001 对照 CN100 城镇权限、选图、专用入口。两对职业路线各用一条。
    private static readonly uint[] DungeonPrerequisites =
    [
        // 城镇、普通地下城、深渊与特殊地区
        2888, 2903, 2941, 3156, 3161, 3167, 3194, 3200, 3202, 3204, 3206, 3208,
        3209, 3223, 3248, 3280, 3332, 3351, 3428, 3440, 3449, 3466, 3478, 3499,
        3515, 3548, 3554, 3587, 3616, 3622, 3669, 3697, 3748, 3757, 3779, 3858,
        3944, 4831, 4840, 4872, 5759, 5760, 5783, 5936, 6030, 6038, 6071, 6082,
        6116, 6146, 6170, 6201, 6211, 6301, 6338, 6352, 6359, 8665, 8672, 8935, 10104,
        10106, 10108, 10110, 10112, 12829,
        // 6352 为装备指南魔界大战及每周任务频道 54 的完成条件，6359 不能代替。
        // TWN [permission] [need quest] 是独立的通行条件。只完成后面的副本任务
        // 不会替玩家打开艾尔文、西海岸、超时空、魔界大战及切斯特的两个区域。
        3155, 3159, 8664, 6335, 12124, 12350,
        // WDM 15/17/19/32/39/49 [hell quest] 与 49 [hell legend quest]。
        // 保留门票、等级和挑战要求。旧编号 2610/2603/2613 在本版无任务，排除。
        6880, 4391, 4539, 2002, 2900, 6080, 6081,
        // 根特、比拉谢尔、德洛斯矿山、冥域时空、洞察两类入口与团队频道
        12102, 12121, 12122, 12126, 12143, 12167, 12172, 12173, 12177, 12185,
        12196, 12211, 12217, 6229, 12312, 8751, 12353, 12363, 12361, 12380,
        12385, 12395, 12392, 12408, 12412, 12422, 12483,
        // 每周地下城、未央五步及活动入口。只标任务，仍由原开关决定是否开放。
        8709, 8717, 8718, 8719, 8720, 8721, 8884, 8891, 8895, 17000, 17001, 17002, 17003
    ];

    internal sealed record DungeonPlan(string Token, int Total, uint[] Ids, uint[] SharedIds, uint[] ActiveIds);

    internal static DungeonPlan PreviewDungeons(CharRow row)
    {
        var completed = CharStore.GetCompletedQuests(row).ToHashSet();
        var active = CharStore.GetAcceptedQuests(row).ToHashSet();
        int grow = CharStore.GetGrowType(row);
        var missing = new List<uint>();
        int total = 0;
        foreach (uint id in DungeonPrerequisites)
        {
            if (!ById.Value.TryGetValue(id, out var quest))
                throw new InvalidDataException($"当前版本找不到入口任务 #{id}，请核对服务端版本。");
            // 12353/12363、12385/12395 分别是流放者山脉、黑鸦之境的职业分支。
            if (!CharacterEligible(row, quest, grow)) continue;
            total++;
            if (!completed.Contains(id)) missing.Add(id);
        }
        var ids = missing.ToArray();
        string token = CharStore.GmToken(new
        {
            op = "quest-dungeons", row.Id, row.AccountId, row.Job, row.Level, row.StateJson, ids
        });
        return new(token, total, ids, ids.Where(Shared).ToArray(), ids.Where(active.Contains).ToArray());
    }
}

public sealed partial class CharStore
{
    internal object GmUnlockDungeons(CharRow row, string token)
    {
        // 在 GmWrite 的锁内重新计算，只接收预览凭据，不接受界面指定的任务编号。
        var plan = QuestCatalog.PreviewDungeons(row);
        if (!string.Equals(token, plan.Token, StringComparison.Ordinal))
            throw new InvalidDataException("角色或任务进度已变化，请刷新后再核对副本前置。");
        if (plan.Ids.Length == 0)
            return new { message = "该角色的副本前置已齐全，未重复写入。" };

        // 独立于等级任务与日常刷新。只追加缺少的完成标记，移除对应的在接项。
        var root = JsonNode.Parse(row.StateJson)!.AsObject();
        if (root["completed_quests"] is null) root["completed_quests"] = new JsonArray();
        var completed = root["completed_quests"]!.AsArray();
        foreach (uint id in plan.Ids) completed.Add(id);
        if (plan.ActiveIds.Length > 0 && root["accepted_quests"] is JsonArray accepted)
        {
            var remove = plan.ActiveIds.ToHashSet();
            for (int i = accepted.Count - 1; i >= 0; i--)
                if (accepted[i] is JsonValue node && node.TryGetValue<uint>(out var id) && remove.Contains(id))
                    accepted.RemoveAt(i);
        }
        return SaveGm(row, root, $"已补齐 {plan.Ids.Length} 项副本前置，含 {plan.SharedIds.Length} 项账号共用任务。门票、次数和疲劳未变。请重新进入角色。");
    }
}
