#nullable enable
using System.Text.Json.Nodes;

namespace FreshRoot;

public sealed partial class CharStore
{
    // FIX-0020. CN100 etc/emotionexpressiondata.etc and guide_text_71.
    // 0 clears the effect. Only 1..9 are unconditional. Neither title,
    // event nor spouse rewards may be granted by a selection request.
    internal static bool IsBasicMood(ushort id) => id <= 9;

    internal static ushort BasicMood(CharRow? row)
    {
        if (row == null) return 0;
        using var json=System.Text.Json.JsonDocument.Parse(row.StateJson);
        return json.RootElement.ValueKind==System.Text.Json.JsonValueKind.Object &&
               json.RootElement.TryGetProperty("mood_id",out var value) &&
               value.ValueKind==System.Text.Json.JsonValueKind.Number &&
               value.TryGetUInt16(out var id) && IsBasicMood(id) ? id : (ushort)0;
    }

    internal CharRow? SaveBasicMood(CharRow expected, ushort id)
    {
        if (!IsBasicMood(id) || JsonNode.Parse(expected.StateJson) is not JsonObject state)
            return null;
        if (state["mood_id"] is { } previous)
        {
            if (previous is not JsonValue value || !value.TryGetValue<int>(out int saved)
                || saved is < 0 or > 9) return null;
            if (saved == id) return expected;
        }

        state["mood_id"] = (int)id;
        return CommitCharacterState(expected, state.ToJsonString());
    }
}
