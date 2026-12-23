#nullable enable
using System;
using System.Globalization;
using System.IO;
using System.Text.Json.Nodes;
using System.Threading.Tasks;

namespace FreshRoot;

public sealed partial class CharStore
{
    internal const string StoryCards = "pending_story_cards";

    // The shared round assigns a free item or stack and gold to each member.
    // The clicked tile determines the reveal order, never the prize.
    private static bool PlanStoryCard(GameSession s, JsonObject root)
    {
        if (s.CardRound is not { } round || s.FreeCardClaimed || s.FreeCardIndex >= 0) return false;
        int slot = Array.IndexOf(round.Members,s);
        if (slot < 0 || !round.Rewards.TryGetValue(slot,out var item) || item != s.CardEquipment ||
            !round.Gold.TryGetValue(slot,out uint gold) || gold is < 170 or > 23000) return false;
        bool stacked = round.DaybreakCounts.TryGetValue(slot,out var count);
        if (stacked != DaybreakCard.OnRoute(s) ||
            (stacked ? (!DaybreakCard.Won(s) || !DaybreakCard.Valid(item,count))
                     : !DungeonRewards.OrdinaryCardItem(item))) return false;
        string key = $"card:{s.DungeonEnteredAt.UtcTicks}";
        if (root["dungeon_reward_receipts"]?[key] != null || root[StoryMailQueue]?[key] != null ||
            (root[StoryCards] ??= new JsonObject()) is not JsonObject pending || pending.ContainsKey(key)) return false;
        var entry = stacked ? DaybreakCard.Stack(item,count) : new JsonObject { ["item"] = item };
        entry["gold"] = checked((int)gold);
        pending[key] = entry;
        return true;
    }

    private static bool ReadStoryCard(string key, JsonNode? value, out uint item, out int gold, out uint count)
    {
        item = 0;
        gold = 0;
        count = 1;
        if (!key.StartsWith("card:",StringComparison.Ordinal) ||
            !long.TryParse(key.AsSpan(5),NumberStyles.None,CultureInfo.InvariantCulture,out var ticks) || ticks <= 0 ||
            value is not JsonObject raw || raw["gold"] is not JsonValue g ||
            !g.TryGetValue(out gold) || gold is < 170 or > 23000) return false;
        if (raw.ContainsKey("dungeon") || raw.ContainsKey("count"))
            return DaybreakCard.Read(raw,out item,out count);
        return raw["item"] is JsonValue i && i.TryGetValue(out item) && DungeonRewards.OrdinaryCardItem(item);
    }

    // Bag and mail use the same entry. Never remove a card for a different
    // character, dungeon visit, gold amount or equipment item.
    private static bool ConsumeStoryCard(JsonObject root,string key,long item,int gold,long count = 1)
    {
        if (!key.StartsWith("card:",StringComparison.Ordinal)) return true;
        bool reserved = DaybreakCard.Valid(item,count);
        if (!root.ContainsKey(StoryCards)) return !reserved;
        if (root[StoryCards] is not JsonObject pending) return false;
        if (!pending.TryGetPropertyValue(key,out var value)) return !reserved;
        if (!ReadStoryCard(key,value,out var id,out var amount,out var expectedCount) ||
            item != id || gold != amount || count != expectedCount) return false;
        pending.Remove(key);
        if (pending.Count == 0) root.Remove(StoryCards);
        return true;
    }

    internal CharRow RecoverStoryCards(CharRow row)
    {
        if (!row.StateJson.Contains(StoryCards,StringComparison.Ordinal) ||
            JsonNode.Parse(row.StateJson)?[StoryCards] is not JsonObject pending) return row;
        foreach (var (key,value) in pending)
        {
            if (!ReadStoryCard(key,value,out uint item,out int gold,out uint count)) continue;
            row = GrantDungeonLoot(row,key,[(item,count)],gold)
                ?? ReserveStoryCardMail(row,key,item,gold,count) ?? row;
        }
        return row;
    }
}

public sealed partial class GameServer
{
    private async Task RecoverStoryCardsAsync(Stream stream,GameSession s)
    {
        if (s.Phase != "Town" || s.Selected is not { } row || !CurrentPlayer(s) ||
            !row.StateJson.Contains(CharStore.StoryCards,StringComparison.Ordinal)) return;
        var saved = _store.RecoverStoryCards(row);
        if (ReferenceEquals(saved,row)) return;
        ApplyTicketRow(s,saved);
        await SendQuestInventoryChangesAsync(stream,s,row,saved);
        await DeliverStoryCardMailAsync(s);
    }
}
