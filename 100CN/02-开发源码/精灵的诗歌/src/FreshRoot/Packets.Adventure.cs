using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.Linq;
using System.Text;

namespace FreshRoot;

public static partial class Packets
{
    // The native 100CN reader handles one length-delimited account block,
    // a separate team name, optional records, then the small fixed footer.
    private const int ProfileSize = 0x1d68;
    private const int MemberSize = 0x34;
    private static Encoding AdventureEncoding => Encoding.GetEncoding(54936);

    private static void PutName(Span<byte> destination, string name)
    {
        // The fixed character name fields are NUL-terminated byte strings.
        AdventureEncoding.GetEncoder().Convert((name ?? "").AsSpan(), destination[..^1], true,
            out _, out _, out _);
    }

    private static void WriteTeamString(List<byte> bytes, string name)
    {
        Span<byte> encoded = stackalloc byte[16];
        AdventureEncoding.GetEncoder().Convert((name ?? "").AsSpan(), encoded, true,
            out _, out int count, out _);
        Wire.PutU32(bytes, (uint)count);
        bytes.AddRange(encoded[..count].ToArray());
    }

    // CN100 N2 mode 0 角色块 +0x32 读零结尾的团名，+0x43 起是另一个整数。
    // 固定 17 字节，账号命名时的上限为 16 字节。空名同样清掉样例内容。
    internal static void WriteSceneAdventureName(byte[] packet,string? name)
    {
        var field = packet.AsSpan(5+0x32,17);
        field.Clear();
        PutName(field,name ?? "");
    }

    internal static byte[] AdventureName(string name)
    {
        var packet = new List<byte>();
        WriteTeamString(packet, name);
        packet.Add(1);
        return packet.ToArray();
    }

    private static void WriteCollectionMember(Span<byte> entry, CharRow member)
    {
        entry[0] = (byte)member.Job;
        entry[1] = (byte)AdventureRules.Branch(member);
        BinaryPrimitives.WriteUInt32LittleEndian(entry[4..], CharStore.GetEquipment(member)
            .FirstOrDefault(e => e.EquipSlot == 11).ItemId);
        BinaryPrimitives.WriteInt32LittleEndian(entry[8..], member.Id);
        PutName(entry.Slice(12, 30), member.Name);
        entry[42] = (byte)Math.Clamp(member.Level, 1, 100);
        BinaryPrimitives.WriteUInt16LittleEndian(entry[44..], (ushort)AdventureRules.Stage(member));
    }

    private static void PutAdventureBlock(List<byte> output, byte[] block)
    {
        Wire.PutU32(output, (uint)block.Length);
        output.AddRange(block);
    }

    internal static byte[] AdventureInfo(ushort actor, AdventureProfile account, bool reply)
    {
        var output = new List<byte>(ProfileSize + 64);
        if (reply) output.Add(1);
        Wire.PutU16(output, actor);
        Wire.PutU32(output, (uint)account.Since);
        Wire.PutU32(output, 0); // four independent notification flags
        Wire.PutU32(output, 0);

        var block = new byte[ProfileSize];
        var data = block.AsSpan();
        BinaryPrimitives.WriteInt32LittleEndian(data, account.Progress.Level);
        BinaryPrimitives.WriteUInt64LittleEndian(data[8..], account.Progress.Experience);
        // Six activity icons. The second one (PvP wins) is not populated
        // from PvE results. The two most recent raids are in the extension.
        BinaryPrimitives.WriteInt32LittleEndian(data[0x10..], account.Record.Recommended);
        BinaryPrimitives.WriteInt32LittleEndian(data[0x14..], account.LoginDays);
        BinaryPrimitives.WriteInt32LittleEndian(data[0x20..], account.Record.Fiend);
        BinaryPrimitives.WriteInt32LittleEndian(data[0x24..], account.Record.Prey);
        BinaryPrimitives.WriteInt32LittleEndian(data[0x1d0c..], account.Record.Sirocco);
        BinaryPrimitives.WriteInt32LittleEndian(data[0x1d10..], account.Record.Ozma);
        var highest = account.Members.OrderByDescending(m => account.Mastery.GetValueOrDefault(m.Id))
            .ThenBy(m => m.Id).FirstOrDefault();
        if (highest != null && account.Mastery.GetValueOrDefault(highest.Id) is > 0 and var best)
        {
            data[0x38] = (byte)highest.Job;
            data[0x39] = (byte)AdventureRules.Branch(highest);
            BinaryPrimitives.WriteUInt32LittleEndian(data[0x3c..], best);
        }
        var members = account.Collection;
        int count = Math.Min(100, members.Length);
        BinaryPrimitives.WriteUInt16LittleEndian(data[0x44..], (ushort)Math.Min(ushort.MaxValue, account.CharacterCount));
        for (int i = 0; i < count; i++)
        {
            var member = data.Slice(0x48 + i * MemberSize, MemberSize);
            WriteCollectionMember(member, members[i]);
            BinaryPrimitives.WriteUInt32LittleEndian(member[48..], account.Mastery.GetValueOrDefault(members[i].Id));
        }

        // Five shop balances are followed by 256 (item, purchase count) pairs.
        BinaryPrimitives.WriteUInt64LittleEndian(data[0x1498..], (ulong)account.Progress.Points);
        BinaryPrimitives.WriteUInt64LittleEndian(data[0x14a0..], (ulong)account.Progress.Glory);
        BinaryPrimitives.WriteUInt64LittleEndian(data[0x14b0..], (ulong)account.Progress.Coins);
        int offset = 0x14c0;
        foreach (var entry in account.Purchases.OrderBy(k => k.Key).Take(256))
        {
            BinaryPrimitives.WriteInt32LittleEndian(data[offset..], entry.Key);
            BinaryPrimitives.WriteInt32LittleEndian(data[(offset + 4)..], entry.Value);
            offset += 8;
        }
        // The client initializes the twenty display positions to 0..19.
        // Keep these identities even when no member is pinned to a position.
        for (byte i = 0; i < 20; i++) data[0x1cc0 + i * 3] = i;
        BinaryPrimitives.WriteUInt64LittleEndian(data[0x1d00..], account.Progress.Capsule);
        PutAdventureBlock(output, block);
        WriteTeamString(output, account.Name);
        Wire.PutU16(output, 0);
        Wire.PutU32(output, 0);
        Wire.PutU16(output, 0);
        output.Add(0);
        return output.ToArray();
    }

    internal static byte[] AdventureUpdate(ushort actor, AdventureProgress p)
    {
        var packet = new List<byte>();
        Wire.PutU16(packet, actor);
        var data = new byte[40];
        BinaryPrimitives.WriteInt32LittleEndian(data, p.Level);
        BinaryPrimitives.WriteUInt64LittleEndian(data.AsSpan(8), p.Experience);
        BinaryPrimitives.WriteUInt64LittleEndian(data.AsSpan(16), p.Next);
        BinaryPrimitives.WriteUInt64LittleEndian(data.AsSpan(24), p.Capsule);
        PutAdventureBlock(packet, data);
        Wire.PutU32(packet, 0);
        return packet.ToArray();
    }

    // The picker reads a different 52-byte row from the collection summary.
    // Its character id starts at 12 and its name starts at 20.
    internal static byte[] AdventureCandidates(byte group, IEnumerable<CharRow> source)
    {
        var rows = source.Take(byte.MaxValue).ToArray();
        if (rows.Length == 0) return new byte[] { 1, 0 };
        var packet = new List<byte> { 1, 1, group, (byte)rows.Length };
        foreach (var row in rows)
        {
            var entry = new byte[MemberSize];
            entry[0] = (byte)row.Job;
            entry[1] = (byte)AdventureRules.Branch(row);
            BinaryPrimitives.WriteUInt32LittleEndian(entry.AsSpan(4), CharStore.GetEquipment(row)
                .FirstOrDefault(e => e.EquipSlot == 11).ItemId);
            BinaryPrimitives.WriteInt32LittleEndian(entry.AsSpan(8), row.Level);
            BinaryPrimitives.WriteInt32LittleEndian(entry.AsSpan(12), row.Id);
            PutName(entry.AsSpan(20, 30), row.Name);
            BinaryPrimitives.WriteUInt16LittleEndian(entry.AsSpan(50), (ushort)AdventureRules.Stage(row));
            packet.AddRange(entry);
        }
        return packet.ToArray();
    }

    internal static byte[] AdventureMemberChanged(CharRow member)
    {
        var output = new List<byte> { 1 };
        // No additional display position is assigned by changing the member.
        PutAdventureBlock(output, new byte[] { byte.MaxValue, 0, 0 });
        var row = new byte[MemberSize];
        WriteCollectionMember(row, member);
        PutAdventureBlock(output, row);
        return output.ToArray();
    }
}
