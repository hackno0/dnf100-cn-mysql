using System;

namespace FreshRoot;

internal static partial class WeaponRules
{
    private static bool AllowsJob(int job, int mask) =>
        mask == 0 || (uint)job < 16 && (mask & (1 << job)) != 0;

    internal static bool HasWeaponSkill(CharRow row)
    {
        int skill = row.Job switch { 0 or 9 => 33, 11 => 95, _ => 0 };
        return skill > 0 && CharStore.GetSkills(row).TryGetValue(skill, out var learned) && learned.Level > 0;
    }

    // [usable job] uses QuestCatalog's exact 16 job IDs. Several professions
    // share a weapon family. Only check a skill if this particular .equ lists it.
    internal static bool CanWear(CharRow row, long item, int slot, out int minimum)
    {
        minimum = EquipmentMetadata.Level(item);
        int bit = slot switch { 18 => 1, 19 => 2, 20 => 16, _ => 0 };
        if (bit != 0 && (CharStore.GetEquipSlotStat(row) & bit) == 0) return false;
        if (slot != 11 && slot != CharStore.OffHandSlot) return true;

        var data = Entries;
        int left = 0, right = data.Length / 5 - 1;
        while (left <= right)
        {
            int mid = left + (right - left) / 2;
            var rule = data.Slice(mid * 5, 5);
            if (item < rule[0]) { right = mid - 1; continue; }
            if (item > rule[1]) { left = mid + 1; continue; }
            if (rule[4] != 0) minimum = rule[4];
            return AllowsJob(row.Job, rule[2]) && (rule[3] == 0 || HasWeaponSkill(row));
        }
        return true;
    }
}

public sealed partial class CharStore
{
    internal bool CanPutOn(CharRow row, long item, int slot)
    {
        if (!WeaponRules.CanWear(row, item, slot, out int minimum)) return false;
        // CN100 stackable 30 / premium type 22 extends the minimum by ten levels.
        if (minimum > row.Level && (minimum > row.Level + 10 ||
            !PremiumExpirations(row.AccountId).TryGetValue(22, out long until) ||
            until <= DateTimeOffset.UtcNow.ToUnixTimeSeconds())) return false;
        return slot != OffHandSlot || FitsOffHand(row, item);
    }
}
