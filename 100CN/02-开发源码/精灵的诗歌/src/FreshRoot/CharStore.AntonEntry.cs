using System;
using System.Linq;
using System.Text.Json.Nodes;

namespace FreshRoot;

public sealed partial class CharStore
{
    // Anton weekly clear (anton.etc WEEKLY CLEAR COUNT 2; S100 anton_week /
    // anton_week_clears). Week key = Thursday 06:00 China time
    // (DungeonCountsWeek, same as the other raid counters). The clear counts
    // only when the phase-1 rewards are fully collected (both flip cards +
    // the auto-granted squad item), per S100 AntonRaidService.SelectCard;
    // a phase-0 clear does NOT consume a weekly clear.
    public static int GetAntonWeekClears(CharRow row, DateTimeOffset now)
    {
        if (row == null) return 0;
        try
        {
            JsonObject root = JsonNode.Parse(row.StateJson)?.AsObject();
            if (root == null) return 0;
            string week = DungeonCountsWeek(now);
            if (!string.Equals(root["anton_week"]?.GetValue<string>(), week, StringComparison.Ordinal))
                return 0;
            if (root["anton_week_clears"] is JsonValue v && v.GetValueKind() == System.Text.Json.JsonValueKind.Number)
                return Math.Max(0, v.GetValue<int>());
        }
        catch { }
        return 0;
    }

    public CharRow RecordAntonClear(CharRow expected, DateTimeOffset now, out bool granted)
    {
        granted = false;
        if (expected == null) return null;
        string week = DungeonCountsWeek(now);
        JsonObject root = JsonNode.Parse(expected.StateJson)?.AsObject() ?? new JsonObject();
        int clears = 0;
        if (string.Equals(root["anton_week"]?.GetValue<string>(), week, StringComparison.Ordinal)
            && root["anton_week_clears"] is JsonValue v && v.GetValueKind() == System.Text.Json.JsonValueKind.Number)
            clears = Math.Max(0, v.GetValue<int>());
        if (clears >= AntonRaidCatalog.WeeklyClearLimit) return expected;
        root["anton_week"] = week;
        root["anton_week_clears"] = clears + 1;
        granted = true;
        return CommitCharacterState(expected, root.ToJsonString());
    }

    public static int GetAntonTicketCount(CharRow row)
        => row == null ? 0 : (int)GetInventory(row)
            .Where(i => i.ItemId == AntonRaidCatalog.TicketItemId).Sum(i => i.Count);
}
