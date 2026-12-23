using System;
using System.Linq;
using System.Text.Json.Nodes;
namespace FreshRoot;
public sealed partial class CharStore {
 // Ozma entry cost: item 490021188 x1 (ozma.etc [ENTRY COST] / [RETRY ITEM]).
 // Generic item consume, modeled on SpendWisdomStones (CharStore.Revival.cs).
 // Returns the saved row, or null when the character lacks the item or the
 // save lost the optimistic-concurrency race.
 public CharRow SpendItem(CharRow expected, long itemId, long count) {
  var inv = GetInventory(expected);
  if (inv.Where(i => i.ItemId == itemId).Sum(i => i.Count) < count) return null;
  long left = count;
  foreach (var item in inv.Where(i => i.ItemId == itemId).OrderBy(i => i.Slot).ToArray()) {
   var take = Math.Min(left, item.Count);
   inv.Remove(item);
   if (item.Count > take) inv.Add((item.Slot, item.ItemId, item.Count - take));
   left -= take;
   if (left == 0) break;
  }
  return CommitCharacterState(expected, WithInventory(expected.StateJson, inv));
 }
 // Ozma raid entry: daily entry +1 (cap 1/day, wiki). Returns the saved row,
 // or null when the save lost the race; granted=false means the daily entry
 // for this period is already used up.
 public CharRow RecordOzmaEntry(CharRow expected, DateTimeOffset now, out bool granted) {
  granted = false;
  if (expected == null) return null;
  string state = NormalizeDungeonCountsState(expected.StateJson, now, out var counts);
  if (counts.OzmaDaily >= OzmaRun.DailyEntryCap) return expected;
  var root = JsonNode.Parse(state)!.AsObject();
  root["ozma_daily"] = counts.OzmaDaily + 1;
  granted = true;
  return CommitCharacterState(expected, root.ToJsonString());
 }
 // Ozma full-raid clear: weekly clear +1 (cap 2/week, ozma.etc WEEKLY CLEAR
 // COUNT). Returns the saved row, or null when the save lost the race;
 // granted=false means the weekly clears for this period are used up.
 public CharRow RecordOzmaClear(CharRow expected, DateTimeOffset now, out bool granted) {
  granted = false;
  if (expected == null) return null;
  string state = NormalizeDungeonCountsState(expected.StateJson, now, out var counts);
  var root = JsonNode.Parse(state)!.AsObject();
  if (!PlanOzmaClear(root,counts)) return expected;
  var saved=CommitCharacterState(expected,root.ToJsonString());
  granted=saved!=null;
  return saved;
 }

 private static bool PlanOzmaClear(JsonObject root,DungeonCounts counts) {
  if (counts.OzmaWeekly >= OzmaRun.WeeklyClearCap) return false;
  root["ozma_weekly"] = counts.OzmaWeekly + 1;
  return true;
 }
}
