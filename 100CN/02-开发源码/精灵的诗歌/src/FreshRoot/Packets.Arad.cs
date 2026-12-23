#nullable enable
using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.Linq;

namespace FreshRoot;

public static partial class Packets
{
    internal static byte[] AradInventory(AradMaterials wallet)
    {
        var output = new List<byte> { 44, 0, 0 };
        for (int slot = 0; slot < AradMaterials.DisplayIds.Length; ++slot)
        {
            int id = AradMaterials.DisplayIds[slot], n = wallet.Count(id);
            if (n < 1) continue;
            output.AddRange(InventoryRow156(slot, id, n)[3..]);
            output[1]++;
        }
        return output.ToArray();
    }

    internal static byte[] AradSkills(AradView v) => AradSkills(v.Team.Level,v.State.Skills);

    internal static byte[] AradSkills(int level,int[] skills)
    {
        var output = new List<byte>();
        Wire.PutU32(output, (uint)Math.Max(0, level - skills.Sum()));
        foreach (int points in skills) Wire.PutU16(output, checked((ushort)points));
        return output.ToArray();
    }

    internal static byte[] AradStatus(AradView v)
    {
        var output = new List<byte>();
        Wire.PutU32(output, (uint)v.State.Roster.Capsules);
        Wire.PutU32(output, AradRoster.GoldAvailable(v.State.Roster, v.Today) ? 0u : 1u);
        output.Add((byte)(v.State.FirstAdventure > 0 ? 1 : 0));
        output.Add((byte)(v.State.Recruited ? 1 : 0));
        // Zero asks the client to send C1805 immediately. Don't loop on
        // a full wallet. Its daily eligibility is kept until coins can fit.
        output.Add((byte)(AradRoster.LoginDue(v.State,v.Today)>0 && v.Team.Coins < AdventureRules.AdventureCoinLimit ? 0 : 1));
        return output.ToArray();
    }

    private static void AradInt(Span<byte> dest, int offset, int value) =>
        BinaryPrimitives.WriteInt32LittleEndian(dest[offset..], value);

    internal static AradSeat ReadAradSeat(ReadOnlySpan<byte> field) =>
        new(BinaryPrimitives.ReadUInt32LittleEndian(field[8..]),
            BinaryPrimitives.ReadUInt32LittleEndian(field), BinaryPrimitives.ReadUInt32LittleEndian(field[4..]));

    internal static void WriteAradSeat(Span<byte> field, AradSeat seat)
    {
        if (seat.Empty) seat = default;
        else if (seat.Mercenary is not (0 or uint.MaxValue)) seat = new(0, seat.Mercenary, 0);
        else seat = new(seat.Character, 0, seat.Region);
        BinaryPrimitives.WriteUInt32LittleEndian(field, seat.Mercenary);
        BinaryPrimitives.WriteUInt32LittleEndian(field[4..], seat.Region);
        BinaryPrimitives.WriteUInt32LittleEndian(field[8..], seat.Character);
    }

    // Zero is the last battle party. The ten editable slots follow it,
    // including empty rows which the client searches for when saving.
    internal static byte[] AradPresets(AradView v)
    {
        var output = new byte[4 + 11 * 73];
        AradInt(output, 0, 11);
        for (int i = 0; i <= 10; ++i)
        {
            var row = output.AsSpan(4 + i * 73, 73);
            AradInt(row, 0, i);
            var group = i == 0 ? v.State.Current : v.State.Roster.Presets.FirstOrDefault(g => g.Index == i);
            if (group == null) continue;
            PutName(row.Slice(4, 21), group.Name);
            for (int j = 0; j < 4; ++j) WriteAradSeat(row[(25 + 12 * j)..], group.Seats[j]);
        }
        return output;
    }

    internal static byte[] AradMembers(AradView v, byte region, bool heroes, bool update)
    {
        var members = heroes ? v.State.Roster.Heroes : v.State.Roster.Mercenaries;
        var output = new byte[8 + members.Count * 69];
        AradInt(output, 0, update ? 1 : 0);
        AradInt(output, 4, members.Count);
        for (int i = 0; i < members.Count; ++i)
        {
            var unit = members[i];
            var row = output.AsSpan(8 + 69 * i, 69);
            if (unit.Own)
            {
                row[0] = region;
                AradInt(row, 1, unit.Id);
                PutName(row.Slice(9, 30), v.Characters.First(c => c.Id == unit.Id).Name);
            }
            else AradInt(row, 5, unit.Id);
            AradInt(row, 39, unit.Grade - 1);
            row[43] = checked((byte)unit.Job);
            row[44] = checked((byte)unit.Grow);
            AradInt(row, 45, unit.Level);
            AradInt(row, 49, unit.Exp);
            AradInt(row, 53, unit.Power);
            AradInt(row, 61, unit.RewardLevel);
            var seat = unit.Own ? new AradSeat((uint)unit.Id, 0, region) : new AradSeat(0, (uint)unit.Id, 0);
            AradInt(row, 65, (int)Math.Clamp(AradCampaign.RestUntil(v.State.Campaign, seat), 0, int.MaxValue));
        }
        return output;
    }

    internal static byte[] AradPicks(AradPick[] picks)
    {
        var output = new List<byte> { 1 };
        Wire.PutU32(output, (uint)picks.Length);
        foreach (var p in picks)
        {
            Wire.PutU32(output, (uint)p.Unit.Id);
            Wire.PutU32(output, (uint)(p.Unit.Grade - 1));
            Wire.PutU32(output, (uint)p.Unit.Job);
            Wire.PutU32(output, (uint)p.Unit.Grow);
            output.Add((byte)(p.Duplicate ? 1 : 0));
        }
        return output.ToArray();
    }
}
