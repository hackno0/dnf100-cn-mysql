using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading.Tasks;

namespace FreshRoot;

public sealed partial class CharStore
{
    // CN100: 53 [story book] volumes, each [stack limit] 1,
    // [usable period] 14. Apply no rule to other quest items.
    internal static bool StoryVolume(long item) => item is
        (>= 10149044 and <= 10149088) or (>= 10160467 and <= 10160469) or
        (>= 10162995 and <= 10162998) or 10317368;

    internal static HashSet<uint> UnlockedStoryBooks(CharRow row)
    {
        var result = new HashSet<uint>();
        if (row == null || !row.StateJson.Contains("\"story_books\"", StringComparison.Ordinal)) return result;
        using var data = JsonDocument.Parse(row.StateJson);
        if (data.RootElement.TryGetProperty("story_books", out var list) && list.ValueKind == JsonValueKind.Array)
            foreach (var e in list.EnumerateArray())
                if (e.ValueKind == JsonValueKind.Number && e.TryGetUInt32(out uint id) && QuestCatalog.IsStoryQuest(id))
                    result.Add(id);
        return result;
    }

    private static string WithStoryBooks(string state, HashSet<uint> books)
    {
        var root = JsonNode.Parse(state)!.AsObject();
        root["story_books"] = JsonSerializer.SerializeToNode(books.Order().ToArray());
        return root.ToJsonString();
    }

    // One [story book] item unlocks just the quest named by its action.
    // Its [sequence] describes the book display, not a grant of every part.
    internal CharRow UnlockStoryBook(CharRow expected, ushort slot, long item)
    {
        uint id = QuestCatalog.StoryQuest(item, expected.Level);
        if (id == 0 || !QuestCatalog.CharacterEligible(expected, id)
            || !BladeSongRestrictions.CanAcceptQuest(expected, id)) return null;
        lock (_gate)
        {
            var roster = ListCharacters(expected.AccountId);
            var owner = roster.FirstOrDefault(c => c.Id == expected.Id);
            if (owner == null || owner.StateJson != expected.StateJson || roster.Any(c =>
                GetCompletedQuests(c).Contains(id) || GetAcceptedQuests(c).Contains(id) ||
                UnlockedStoryBooks(c).Contains(id))) return null;
            var inventory = GetInventory(expected);
            if (inventory.Count(i => i.Slot == slot) != 1) return null;
            int index = inventory.FindIndex(i => i.Slot == slot && i.ItemId == item && i.Count > 0);
            var root = JsonNode.Parse(expected.StateJson)!.AsObject();
            if (index < 0 || LockedForCraft(root,slot)) return null;
            // Legacy copies may already occupy one stack. Never drop the rest.
            long left = inventory[index].Count - 1;
            if (left == 0)
            {
                inventory.RemoveAt(index);
                if (!ClearBagPosition(root,expected,slot,false)) return null;
            }
            else inventory[index] = (slot,item,left);
            var state = WithInventory(root.ToJsonString(),inventory);
            var remaining = GetInventory(expected with { StateJson = state }).Where(i=>i.Slot==slot).ToArray();
            if (left == 0 ? remaining.Length != 0 :
                remaining.Length != 1 || remaining[0].ItemId != item || remaining[0].Count != left) return null;
            var books = UnlockedStoryBooks(expected);
            books.Add(id);
            return CommitCharacterState(expected, WithStoryBooks(state, books));
        }
    }
}

public sealed partial class GameServer
{
    private async Task UseStoryBookAsync(Stream stream, GameSession s, ushort slot,
        uint instance, uint code, long item)
    {
        var row = CurrentPlayer(s) && s.Phase == "Town" && (code == 0 || code == item)
            ? _store.UnlockStoryBook(s.Selected, slot, item) : null;
        if (row == null)
        {
            await SendAsync(stream, s, 1, 44, Packets.Fail(20), "story-book-rejected44");
            return;
        }
        ApplyTicketRow(s, row);
        var ack = new List<byte> { 1 };
        Wire.PutU16(ack, slot);
        ack.Add(0);
        Wire.PutU32(ack, instance);
        Wire.PutU32(ack, (uint)item);
        await SendAsync(stream, s, 1, 44, ack.ToArray(), "story-book44");
        long left = CharStore.GetInventory(row).FirstOrDefault(i=>i.Slot==slot && i.ItemId==item).Count;
        await SendAsync(stream, s, 0, 14, Packets.UpdateItem14(slot, left>0 ? item : uint.MaxValue, left), "story-book14");
        await SendAsync(stream, s, 0, 21, Packets.QuestList(row.Level, QuestCatalog.Available(row, Activities)), "story-book21");
    }
}
