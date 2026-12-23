#nullable enable
using System;
using System.IO;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace FreshRoot;

// These settings belong to the local launcher. No per-account timed contracts are edited.
internal readonly record struct SoloPerks(int PcRoom, bool BlackDiamond)
{
    public static readonly SoloPerks Legacy = new(2, false);
    // 0.8.12 stored the two QQ reward grades as 1 (A) and 2 (S).
    // The independent room identity has no QQ reward grade.
    public bool HasRoom => PcRoom is 1 or 2 or 3;
    public bool HasRewardGrade => PcRoom is 1 or 2;
    public bool Epic => PcRoom == 2;
    public byte RoomType => PcRoom switch { 2 => 128, 1 => 129, _ => 0 };
    public long LoginItem => PcRoom switch { 2 => 490007905, 1 => 490007906, _ => 0 };

    public static SoloPerks Read(string stateDir)
    {
        try
        {
            string file = Path.Combine(Directory.GetParent(Path.GetFullPath(stateDir))!.FullName, "solo-perks.json");
            if ((File.GetAttributes(file) & (FileAttributes.ReparsePoint | FileAttributes.Directory)) != 0) return default;
            using var stream = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete);
            if (stream.Length is < 2 or > 4096) return default;
            using var doc = JsonDocument.Parse(stream);
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object) return default;
            int count = 0;
            foreach (var field in root.EnumerateObject()) ++count;
            if (count != 3 || !root.TryGetProperty("version",out var version) || version.ValueKind!=JsonValueKind.Number ||
                !version.TryGetInt32(out int v) || v!=1 ||
                !root.TryGetProperty("pcRoom",out var room) || room.ValueKind!=JsonValueKind.Number ||
                !room.TryGetInt32(out int tier) || tier is <0 or >3 ||
                !root.TryGetProperty("blackDiamond",out var diamond) ||
                diamond.ValueKind is not (JsonValueKind.True or JsonValueKind.False)) return default;
            return new(tier,diamond.GetBoolean());
        }
        catch (FileNotFoundException) { return Legacy; }
        catch (DirectoryNotFoundException) { return Legacy; }
        catch (Exception e) when (e is IOException or JsonException or UnauthorizedAccessException) { return default; }
    }
}

public sealed partial class CharStore
{
    private const string DiamondState = "solo_black_diamond";
    private const int DiamondExtra = 32;

    private static void ResetDiamond(JsonObject root, int limit)
    {
        if (root[DiamondState] is not JsonObject ledger) return;
        int extra = Math.Clamp(ledger["extra"]?.GetValue<int>() ?? 0, 0, Math.Min(limit, DiamondExtra));
        if (extra == 0) root.Remove(DiamondState);
        else ledger["baseLeft"] = limit - extra;
    }

    // Keep the original balance at activation. Spend the extra pool first and
    // park only the unused part on disable, including on a partially spent day.
    internal CharRow ApplyDiamond(CharRow row, bool enabled, DateTimeOffset now)
    {
        if (!enabled && !row.StateJson.Contains("\"solo_black_diamond\"",StringComparison.Ordinal)) return row;
        string normalized = NormalizeFatigueState(row.StateJson, now);
        var root = JsonNode.Parse(normalized)!.AsObject();
        var ledger = root[DiamondState] as JsonObject;
        int limit = Math.Clamp(root["fatigue_limit"]?.GetValue<int>() ?? 156, 0, ushort.MaxValue);
        int left = Math.Clamp(root["fatigue"]?.GetValue<int>() ?? limit, 0, limit);
        int extra = Math.Clamp(ledger?["extra"]?.GetValue<int>() ?? 0, 0, Math.Min(limit, DiamondExtra));
        if (enabled == (extra > 0)) return row; // Normal daily reset runs after the select ACK.
        if (enabled)
        {
            int bonus = Math.Min(DiamondExtra, ushort.MaxValue - limit);
            if (bonus == 0) return row;
            int unused = Math.Clamp(ledger?["unused"]?.GetValue<int>() ?? bonus, 0, bonus);
            root[DiamondState] = new JsonObject { ["extra"]=bonus, ["baseLeft"]=left };
            root["fatigue_limit"] = limit + bonus;
            root["fatigue"] = left + unused;
        }
        else
        {
            int original = limit - extra;
            int anchor = Math.Clamp(ledger!["baseLeft"]?.GetValue<int>() ?? original, 0, original);
            int unused = Math.Clamp(left - anchor, 0, extra);
            root[DiamondState] = new JsonObject { ["unused"]=unused };
            root["fatigue_limit"] = original;
            root["fatigue"] = left - unused;
        }
        return CommitCharacterState(row,root.ToJsonString()) ?? throw new IOException("Cannot update local fatigue allowance.");
    }
}
