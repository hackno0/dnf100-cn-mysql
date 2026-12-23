using System;
using System.Text.Json.Nodes;

namespace FreshRoot;

public sealed partial class CharStore
{
    // Sirocco Raid (kind 10): daily entry cap 1, weekly clear cap 2 (Saturday 06:00 reset).
    public CharRow RecordSiroccoRaidEntry(CharRow expected, DateTimeOffset now, out bool granted)
    {
        granted = false;
        if (expected == null) return null;
        string state = NormalizeDungeonCountsState(expected.StateJson, now, out var counts);
        if (counts.SiroccoRaidDaily >= SiroccoDungeons.DailyEntryCap || counts.SiroccoRaidWeekly >= SiroccoDungeons.WeeklyClearCap)
            return expected;
        var root = JsonNode.Parse(state)!.AsObject();
        root["sirocco_raid_daily"] = counts.SiroccoRaidDaily + 1;
        granted = true;
        return CommitCharacterState(expected, root.ToJsonString());
    }

    public CharRow RecordSiroccoRaidClear(CharRow expected, DateTimeOffset now, out bool granted, bool hard=false)
    {
        granted = false;
        if (expected == null) return null;
        string state = NormalizeDungeonCountsState(expected.StateJson, now, out var counts);
        var root = JsonNode.Parse(state)!.AsObject();
        if (!PlanSiroccoClear(root,counts,now,hard)) return expected;
        var saved=CommitCharacterState(expected,root.ToJsonString());
        granted=saved!=null;
        return saved;
    }

    private static bool PlanSiroccoClear(JsonObject root,DungeonCounts counts,DateTimeOffset now,bool hard)
    {
        if (counts.SiroccoRaidWeekly >= SiroccoDungeons.WeeklyClearCap) return false;
        if (hard)
        {
            if (SiroccoHardUsed(root,now)) return false;
            root["sirocco_hard_clear_week"]=PreyWeek(now);
        }
        root["sirocco_raid_weekly"] = counts.SiroccoRaidWeekly + 1;
        return true;
    }
}
