using System;
using System.Linq;
using System.Collections.Generic;
using System.Text.Json.Nodes;
namespace FreshRoot;
public sealed partial class CharStore
{
    // PVF etc/sptable.etc: one TP per level 50 through 100 inclusive.
    public static int AvailableTp(CharRow row)
    {
        if (row == null || row.Level < 50) return 0;
        byte grow = GetGrowType(row);
        int available = Math.Min(row.Level,100)-49+PanelBonus(row,"gm_tp");
        // The single-player quest writes its receipt at the same time as
        // 2674. A level ticket or repeated skill refresh cannot grant TP.
        if (GetCompletedQuests(row).Contains(2674u) &&
            JsonNode.Parse(row.StateJson)?["solo_duel_tp"]?.GetValue<int>()==2) available+=2;
        foreach (var (id,skill) in GetSkills(row))
        {
            var def = SkillBranches.Get(row.Job,id,grow);
            if (def?.UsesTp!=true) continue;
            for (int rank=1;rank<=skill.Level;rank++)
            {
                available -= SkillCatalog.Cost(def,rank);
                if (available <= 0) return 0;
            }
        }
        return available;
    }
    // Store the item and all of its per-slot data in the same revision.
    // Only the affected slots change. Preserve the original JSON values,
    // including any fields that a newer save may carry.
    private static bool TransferEquipmentRecords(JsonObject root, CharRow before, int first, int second)
    {
        var bag = GetInventory(before);
        var worn = GetEquipment(before);
        bool HasBag(int slot) => bag.Any(e => e.Slot == slot);
        bool HasWorn(int slot) => worn.Any(e => e.EquipSlot == slot);
        bool Occupied(int slot) => slot >= 65536 ? HasWorn(slot - 65536) : HasBag(slot);

        foreach (string name in new[] { "unsealed", "durability", "equipment_craft", "change_ability" })
        {
            if (root[name] == null) continue;
            if (root[name] is not JsonObject attributes) return false;
            if (name is "unsealed" or "durability")
            {
                // Older worn items used the bare slot. A real bag item
                // has priority over a worn item with the same slot number.
                foreach (int key in new[] { first, second })
                {
                    int slot = key >= 65536 ? key - 65536 : key;
                    if (HasBag(slot) || !HasWorn(slot)) continue;
                    string legacy = slot.ToString(), canonical = (65536 + slot).ToString();
                    if (attributes[legacy] is not { } old || attributes[canonical] != null) continue;
                    attributes.Remove(legacy);
                    attributes[canonical] = old;
                }
            }

            string a = first.ToString(), b = second.ToString();
            var fromA = Occupied(first) ? attributes[a] : null;
            var fromB = Occupied(second) ? attributes[b] : null;
            attributes.Remove(a);
            attributes.Remove(b);
            if (fromA != null) attributes[b] = fromA;
            if (fromB != null) attributes[a] = fromB;
        }
        return true;
    }

    internal static int FreeEquipmentSlot(CharRow row)
    {
        var used = GetInventory(row).Select(i => i.Slot).ToHashSet();
        var root = JsonNode.Parse(row.StateJson)!.AsObject();
        int last = 40 + GetExpansionExtraSlots(row);
        for (int slot = 9; slot <= last; ++slot)
            if (!used.Contains(slot) && !LockedForCraft(root, slot)) return slot;
        return -1;
    }

    internal static bool SecondMyth(IReadOnlyList<(int EquipSlot,uint ItemId)> worn,long incoming,int slot) =>
        incoming>0 && EquipmentMetadata.Rarity(incoming)==7 &&
        worn.Any(i=>i.EquipSlot!=slot && EquipmentMetadata.Rarity(i.ItemId)==7);

    public CharRow? CommitEquipmentMove(CharRow expected,
        IReadOnlyList<(int EquipSlot,uint ItemId)> equipment,
        List<(int Slot,long ItemId,long Count)> inventory, int bag, int worn)
    {
        // A wear request must exchange exactly these two items. Verify the
        // snapshots at the save boundary as well as in the client handler.
        if (bag < 3 || bag > 40 + GetExpansionExtraSlots(expected) ||
            (worn is < 11 or > 23 && worn != OffHandSlot)) return null;
        var oldBag = GetInventory(expected);
        var oldWorn = GetEquipment(expected);
        if (oldBag.Count(i => i.Slot == bag) > 1 || oldWorn.Count(i => i.EquipSlot == worn) > 1 ||
            inventory.Count(i => i.Slot == bag) > 1 || equipment.Count(i => i.EquipSlot == worn) > 1)
            return null;
        var fromBag = oldBag.FirstOrDefault(i => i.Slot == bag);
        var fromWorn = oldWorn.FirstOrDefault(i => i.EquipSlot == worn);
        var toBag = inventory.FirstOrDefault(i => i.Slot == bag);
        var toWorn = equipment.FirstOrDefault(i => i.EquipSlot == worn);
        if (SecondMyth(oldWorn,toWorn.ItemId,worn)) return null;
        if(toWorn.ItemId!=0 && EquipmentMetadata.Rarity(toWorn.ItemId)==5 &&
           GetWornTalismans(expected).Count>0)return null;
        if (fromBag.ItemId == 0 && fromWorn.ItemId == 0 ||
            fromBag.ItemId != toWorn.ItemId || fromWorn.ItemId != toBag.ItemId ||
            fromBag.ItemId > 0 && fromBag.Count != 1 || toBag.ItemId > 0 && toBag.Count != 1 ||
            !oldBag.Where(i => i.Slot != bag).OrderBy(i => i.Slot)
                .SequenceEqual(inventory.Where(i => i.Slot != bag).OrderBy(i => i.Slot)) ||
            !oldWorn.Where(i => i.EquipSlot != worn).OrderBy(i => i.EquipSlot)
                .SequenceEqual(equipment.Where(i => i.EquipSlot != worn).OrderBy(i => i.EquipSlot)))
            return null;
        var state = WithInventory(WithEquipment(expected.StateJson, equipment), inventory);
        var root = JsonNode.Parse(state)!.AsObject();
        if (LockedForCraft(root, bag) || LockedForCraft(root, 65536 + worn) ||
            !TransferEquipmentRecords(root, expected, bag, 65536 + worn)) return null;
        // A sealed item becomes bound when the player actually wears it.
        if (AmalgamationCN.NeedsBinding(toWorn.ItemId) &&
            !MarkWornBinding(root,65536 + worn,toWorn.ItemId)) return null;
        if (AmalgamationCN.NeedsBinding(fromWorn.ItemId) &&
            !MarkWornBinding(root,bag,fromWorn.ItemId)) return null;
        var planned = expected with { StateJson = root.ToJsonString() };
        // Refuse a partial write if either of the legacy JSON helpers kept
        // its input. Count each copy individually, including equal item IDs.
        if (!GetEquipment(planned).OrderBy(i => i.EquipSlot).SequenceEqual(equipment.OrderBy(i => i.EquipSlot)) ||
            !GetInventory(planned).OrderBy(i => i.Slot).SequenceEqual(inventory.OrderBy(i => i.Slot))) return null;
        string moved=SkillSwitchCN.Move(planned.StateJson,0,bag,3,ActorSlotForEquipSlot(worn));
        return CommitCharacterState(expected, moved);
    }

    internal CharRow? CommitBagMove(CharRow expected,
        List<(int Slot,long ItemId,long Count)> inventory, int first, int second, bool moveEquipment, bool stacking)
    {
        var previous = GetInventory(expected);
        if (first == second || LockedInBag(expected, first) || LockedInBag(expected, second) ||
            inventory.Select(i => i.Slot).Distinct().Count() != inventory.Count ||
            !previous.Where(i => i.Slot != first && i.Slot != second).OrderBy(i => i.Slot)
                .SequenceEqual(inventory.Where(i => i.Slot != first && i.Slot != second).OrderBy(i => i.Slot))) return null;
        var before = previous.Where(i => i.Slot == first || i.Slot == second);
        var after = inventory.Where(i => i.Slot == first || i.Slot == second);
        // A stack created before its PVF limit was enforced can be
        // split by the player. Only shrink an old excess in its original slot.
        if (after.Any(i => i.Count > StackCapacity(i.ItemId) &&
            !(i.Slot == first && SplitLimit(i.ItemId)>0 &&
              before.Any(old=>old.Slot==first && old.ItemId==i.ItemId && old.Count>i.Count)))) return null;
        if (!before.GroupBy(i => i.ItemId).Select(g => (g.Key, g.Sum(i => i.Count))).OrderBy(g => g.Key)
            .SequenceEqual(after.GroupBy(i => i.ItemId).Select(g => (g.Key, g.Sum(i => i.Count))).OrderBy(g => g.Key)))
            return null;
        var state = WithInventory(expected.StateJson, inventory);
        if (!GetInventory(expected with { StateJson = state }).OrderBy(i => i.Slot)
            .SequenceEqual(inventory.OrderBy(i => i.Slot))) return null;
        if (stacking && SharedStone(previous.FirstOrDefault(i=>i.Slot==first).ItemId))
        {
            state=MoveStoneCount(expected,state,first,second,
                inventory.Any(i=>i.Slot==first),previous.Any(i=>i.Slot==second),previous.First(i=>i.Slot==first).ItemId);
            if (state==null) return null;
        }
        else if (first != second && (expected.StateJson.Contains(AdventureExpiry, StringComparison.Ordinal) || state.Contains(AdventureExpiry, StringComparison.Ordinal)))
            state = MoveAdventureTimes(expected, state, new Dictionary<int,int> { [first] = second, [second] = first });
        if (moveEquipment)
        {
            var root = JsonNode.Parse(state)!.AsObject();
            if (!TransferEquipmentRecords(root, expected, first, second)) return null;
            state = SkillSwitchCN.Move(root.ToJsonString(),0,first,0,second);
        }
        return CommitCharacterState(expected, state);
    }
}
