#nullable enable
using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;

namespace FreshRoot;

internal static partial class AdventureMastery
{
    internal static bool Eligible(CharRow row)
    {
        if (row.Level < 100) return false;
        if (row.Job is 9 or 10) return AdventureRules.Stage(row) >= 1;
        int branch = AdventureRules.Branch(row);
        return branch > 0 && SkillBranches.HasBranch(row.Job, branch);
    }

    internal static ulong Limit => Thresholds[^1];

    internal static uint Level(ulong experience)
    {
        int index = Array.BinarySearch(Thresholds, experience);
        return (uint)(index >= 0 ? index : ~index - 1);
    }
}

public sealed partial class CharStore
{
    // Old aggregate team EXP cannot identify an earning character. Start
    // individual totals only on a known award to that character.
    private static AdventureAccount WithCharacterMastery(AdventureAccount data, CharRow character, ulong earned)
    {
        if (earned == 0 || !AdventureMastery.Eligible(character)) return data;
        var totals = data.MasteryByCharacter == null ? new Dictionary<int,ulong>() : new(data.MasteryByCharacter);
        ulong previous = totals.GetValueOrDefault(character.Id);
        if (previous >= AdventureMastery.Limit) return data;
        totals[character.Id] = Math.Min(AdventureMastery.Limit, SumExperience(previous, earned));
        return data with { MasteryByCharacter = totals };
    }

    internal ulong CharacterMastery(CharRow row)
    {
        if (!AdventureMastery.Eligible(row)) return 0;
        lock (_gate)
            return _file.AdventureAccounts.GetValueOrDefault(row.AccountId)?.MasteryByCharacter?.GetValueOrDefault(row.Id) ?? 0UL;
    }

    internal CharRow? UseMasteryCapsule(CharRow row, int slot)
    {
        if (!AdventureMastery.Eligible(row) || LockedInBag(row,slot)) return null;
        lock (_gate)
        {
            var source = AdventureData(row.AccountId);
            // 10316681 grants honor XP only. Do not credit the team a
            // second time or generate another growth capsule from it.
            var next = WithCharacterMastery(source, row, AdventureMastery.CapsuleAmount);
            if (ReferenceEquals(source, next)) return null;
            var inventory = GetInventory(row);
            int index = inventory.FindIndex(i => i.Slot == slot && i.ItemId == AdventureMastery.CapsuleId && i.Count > 0);
            if (index < 0 || inventory.Count(i => i.Slot == slot) != 1) return null;
            var item = inventory[index];
            if (item.Count == 1) inventory.RemoveAt(index);
            else inventory[index] = (slot, item.ItemId, item.Count - 1);
            return CommitTeamAndCharacter(row, next, WithInventory(row.StateJson, inventory), row.Level);
        }
    }
}

public sealed partial class GameServer
{
    // The standard N37 sent by Packets.ExpBody has no variable entries.
    // The native reader takes a level and a 64-bit mastery total here,
    // independently of the capped level-100 character EXP at offset 1.
    private byte[] ProjectMastery(GameSession session, byte[] packet)
    {
        var row = session.Selected;
        if (row == null || row.AccountId != session.Account || row.Level < 100 ||
            packet.Length != 91 || packet[0] != 100 || packet[50] != 0) return packet;
        ulong total = _store.CharacterMastery(row);
        session.LastMasteryExperience = total;
        if (total == 0) return packet;
        var copy = (byte[])packet.Clone();
        BinaryPrimitives.WriteUInt32LittleEndian(copy.AsSpan(59), AdventureMastery.Level(total));
        BinaryPrimitives.WriteUInt64LittleEndian(copy.AsSpan(63), total);
        return copy;
    }

    private async Task SendMasteryIfChangedAsync(Stream stream, GameSession s, bool force)
    {
        var row = s.Selected;
        if (row == null || row.Level < 100 || row.AccountId != s.Account) return;
        ulong total = _store.CharacterMastery(row);
        if (total == s.LastMasteryExperience && (!force || total == 0)) return;
        await SendAsync(stream, s, 0, 37, Packets.ExpBody((byte)row.Level, CharStore.GetExp(row),
            (ushort)AvailableSp(s, row.Level)), "adventure-mastery37");
    }

    private async Task UseMasteryCapsuleAsync(Stream stream, GameSession s, ushort slot, uint instance)
    {
        var before = s.Selected;
        var row = before == null ? null : _store.UseMasteryCapsule(before, slot);
        if (row == null || before == null)
        {
            await SendAsync(stream, s, 1, 44, Packets.Fail(20), "adventure-mastery-rejected44");
            return;
        }
        ApplyTicketRow(s, row);
        var ack = new List<byte> { 1 };
        Wire.PutU16(ack, slot);
        ack.Add(0);
        Wire.PutU32(ack, instance);
        Wire.PutU32(ack, AdventureMastery.CapsuleId);
        await SendAsync(stream, s, 1, 44, ack.ToArray(), "adventure-mastery44");
        await SendQuestInventoryChangesAsync(stream, s, before, row);
        await SendMasteryIfChangedAsync(stream, s, force: false);
    }
}
