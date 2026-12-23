#nullable enable
using System;
using System.Collections.Generic;
using System.Linq;

namespace FreshRoot;

public sealed partial class CharStore
{
    // CN100 inventory 1 uses 0x78 base positions; the last index is 119.
    internal const int AvatarBagLast = 119;
    internal sealed record AvatarMove(CharRow Row, long Item, ushort Destination, bool Worn, List<int> Changed);

    internal AvatarMove? MoveAvatar(CharRow row, byte firstList, ushort first, uint firstCode,
        byte secondList, ushort second, uint secondCode, uint count)
    {
        if (count > 1 || first == ushort.MaxValue) return null;
        var bag = GetAvatarInventory(row);
        if (bag.Select(a => a.Slot).Distinct().Count() != bag.Count) return null;
        static bool Matches(uint code, long item) => (code == uint.MaxValue ? 0L : code) == item;
        int last = LastAvatarSlot(row);
        bool Position(int slot, long item) => slot >= 0 && (slot <= last ||
            (slot <= 511 && item > 0));
        static bool Fits(long item, int slot)
        {
            int part = AvatarWornSlot(item);
            return part >= 0 && (part == slot || slot == 24 && part == 9);
        }
        bool auto = second == ushort.MaxValue;
        var changed = new List<int>();
        int destination;
        long moved;
        // Before a high legacy slot is vacated, remember the stage already
        // exposed to the client. A failed move commits neither change.
        string state = PersistAvatarCapacity(row.StateJson, last);
        if (firstList == 1 && secondList == 1)
        {
            if (auto || first == second) return null;
            var a = bag.FirstOrDefault(x => x.Slot == first);
            var b = bag.FirstOrDefault(x => x.Slot == second);
            if (!Position(first, a.ItemId) || !Position(second, b.ItemId) ||
                !Matches(firstCode, a.ItemId) || !Matches(secondCode, b.ItemId) ||
                a.ItemId == 0 && b.ItemId == 0 || a.Count > 1 || b.Count > 1) return null;
            bag.RemoveAll(x => x.Slot == first || x.Slot == second);
            if (a.ItemId > 0) bag.Add(a with { Slot = second });
            if (b.ItemId > 0) bag.Add(b with { Slot = first });
            state = ExchangeTints(state,row,first,second,first);
            state = SkillSwitchCN.Move(state,1,first,1,second);
            changed.Add(first);
            changed.Add(second);
            destination = second;
            moved = a.ItemId != 0 ? a.ItemId : b.ItemId;
        }
        else
        {
            bool wornFirst = firstList is 3 or 17;
            if (wornFirst ? secondList != 1 : firstList != 1 || secondList is not (3 or 17)) return null;
            int Free() => FirstFreeSlot(bag.Select(a => a.Slot).ToHashSet(), 0, last);
            int slot = wornFirst ? (auto ? Free() : second) : first;
            var incoming = bag.FirstOrDefault(a => a.Slot == slot);
            if (!Position(slot, incoming.ItemId)) return null;
            int actor = wornFirst ? first : auto ? ActorSlotForEquipSlot(AvatarWornSlot(incoming.ItemId)) : second;
            if (actor is < 0 or > 11) return null;
            int part = InternalSlotForActorSlot(actor);
            if (part == 24 && (GetEquipSlotStat(row) & 8) == 0) return null;
            var eq = GetEquipment(row).ToList();
            var worn = GetWornAvatars(row);
            if (eq.Count(i => i.EquipSlot == part) > 1 || worn.Count(i => i.Slot == part) > 1) return null;
            var outgoing = eq.FirstOrDefault(e => e.EquipSlot == part);
            var details = worn.FirstOrDefault(i => i.Slot == part);
            if (outgoing.ItemId == 0 && incoming.ItemId == 0 ||
                details.ItemId != 0 && details.ItemId != outgoing.ItemId ||
                !Matches(firstCode, wornFirst ? outgoing.ItemId : incoming.ItemId) ||
                !auto && !Matches(secondCode, wornFirst ? incoming.ItemId : outgoing.ItemId)) return null;
            if (outgoing.ItemId != 0 && !Fits(outgoing.ItemId, part)) return null;
            long now = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
            if (incoming.ItemId != 0 && (incoming.ItemId >= uint.MaxValue ||
                !Fits(incoming.ItemId, part) || !AvatarOptionRules.CanWear(row, incoming.ItemId, incoming.Ability) ||
                Packets.AvatarExpiry(incoming.Period, incoming.PurchasedAt, now).AvatarValue == uint.MaxValue))
                return null;

            // Some legacy bags hold several copies in the same row. A swap
            // consumes one and needs another position for the outgoing item.
            changed.Add(slot);
            int returnSlot = slot;
            if (incoming.Count > 1 && outgoing.ItemId > 0)
            {
                returnSlot = Free();
                if (returnSlot < 0) return null;
                changed.Add(returnSlot);
            }
            if (outgoing.ItemId != 0)
            {
                eq.Remove(outgoing);
                if (details.ItemId != 0) worn.Remove(details);
            }
            if (incoming.ItemId != 0)
            {
                bag.Remove(incoming);
                if (incoming.Count > 1) bag.Add(incoming with { Count = incoming.Count - 1 });
                eq.Add((part, (uint)incoming.ItemId));
                worn.Add((part, incoming.ItemId, incoming.Period, incoming.PurchasedAt, incoming.Ability));
            }
            if (outgoing.ItemId != 0)
                bag.Add((returnSlot, outgoing.ItemId, details.ItemId == 0 ? 3 : details.Period,
                    details.ItemId == 0 ? now : details.PurchasedAt, 1, details.Ability));
            state = WithWornAvatars(WithEquipment(state, eq), worn);
            state = ExchangeTints(state,row,slot,WornTint+part,returnSlot);
            state = SkillSwitchCN.Move(state,1,slot,3,actor,returnSlot);
            var planned = row with { StateJson = state };
            if (!GetEquipment(planned).OrderBy(v => v.EquipSlot).SequenceEqual(eq.OrderBy(v => v.EquipSlot)) ||
                !GetWornAvatars(planned).OrderBy(v => v.Slot).SequenceEqual(worn.OrderBy(v => v.Slot))) return null;
            moved = incoming.ItemId != 0 ? incoming.ItemId : outgoing.ItemId;
            destination = wornFirst ? slot : actor;
        }
        state = WithAvatarInventory(state, bag);
        if (bag.Select(i => i.Slot).Distinct().Count() != bag.Count ||
            !GetAvatarInventory(row with { StateJson = state }).OrderBy(i => i.Slot)
                .SequenceEqual(bag.OrderBy(i => i.Slot))) return null;
        var saved = CommitCharacterState(row, state);
        return saved == null ? null : new(saved, moved, (ushort)destination, firstList != secondList, changed);
    }
}
