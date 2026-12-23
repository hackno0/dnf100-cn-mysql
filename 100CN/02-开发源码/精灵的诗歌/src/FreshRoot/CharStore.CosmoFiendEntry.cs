using System;
using System.Text.Json.Nodes;

namespace FreshRoot;

public sealed partial class CharStore
{
    // 超时空漩涡 (kind 12) 入场与通关次数持久化:
    //   日入场 1 次 (cosmofiend_daily, 每日 06:00 重置), 周通关 2 次 (cosmofiend_weekly, 每周六 06:00 重置).
    public CharRow RecordCosmoFiendClear(CharRow expected, DateTimeOffset now, out bool granted)
    {
        granted = false;
        if (expected == null) return null;
        string state = NormalizeDungeonCountsState(expected.StateJson, now, out var counts);
        if (counts.CosmoFiendWeekly >= CosmoFiendWarRun.WeeklyClearCap) return expected;
        var root = JsonNode.Parse(state)!.AsObject();
        root["cosmofiend_weekly"] = counts.CosmoFiendWeekly + 1;
        granted = true;
        return CommitCharacterState(expected, root.ToJsonString());
    }
}
