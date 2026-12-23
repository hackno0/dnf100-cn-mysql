#nullable enable
using System;
using System.Collections.Generic;
using System.Linq;

namespace FreshRoot;

public static partial class Packets
{
    // N1382 contains a list of owners. Only the caller's own verified team
    // is sent here. Unlike N2, slots in this list are zero-based APC slots
    // and the actor's name precedes the level, job and advancement.
    internal static byte[]? EliteCharacters(ushort owner, EliteActor[] actors)
    {
        var packet = new List<byte> { 1 };
        Wire.PutU16(packet, owner);
        packet.Add((byte)actors.Length);
        foreach (var actor in actors)
        {
            var row = actor.Role;
            int grow = CharStore.GetGrowType(row);
            var name = AdventureEncoding.GetBytes(row.Name);
            var equipment = CharStore.EquipmentForClient(row);
            var skills = actor.Skills.Where(s => s.Value.Level > 0 && s.Key is >= 0 and < 512)
                .OrderBy(s => s.Key).ToArray();
            if (name.Length is 0 or > 30 || equipment.Count > byte.MaxValue || skills.Length > byte.MaxValue)
                return null;
            packet.Add((byte)actor.Slot);
            Wire.PutU32(packet, (uint)name.Length);
            packet.AddRange(name);
            Wire.PutU16(packet, checked((ushort)row.Id));
            packet.Add((byte)row.Level);
            packet.Add((byte)row.Job);
            packet.Add((byte)grow);
            packet.AddRange(new byte[7]); // two bytes, a DWORD and one flag

            // Shared native stats and equipment readers. Reuse their two
            // existing encoders only, excluding unrelated N2 header/tail data.
            PutAdventureBlock(packet, CharacterStats.BuildStatsBlock(row.Job, row.Level, grow));
            packet.AddRange(new byte[11]); // BB D, empty optional list, D
            packet.AddRange(new byte[3]);
            packet.Add((byte)CharStore.GetEquipSlotStat(row));
            var template = S100LogBytes.DungeonOp2_549;
            var dressed = Mode1WithEquipment(equipment, template, CharStore.GetWornAvatars(row),
                CharStore.GetUnsealed(row), CharStore.GetCraftState(row), CharStore.GetDurability(row),
                CharStore.GetChangeAbility(row));
            // Mode1WithEquipment replaces three original rows at 134..478.
            // Keep the count and every variable-length row before its tail.
            int end = dressed.Length - (template.Length - 479);
            packet.AddRange(dressed.AsSpan(133, end - 133).ToArray());
            packet.AddRange(new byte[6]); // DWORD and two optional list counts
            Wire.PutU16(packet, 0);

            packet.Add((byte)skills.Length);
            packet.Add(0);
            foreach (var skill in skills)
            {
                int slot = skill.Value.Slot;
                packet.Add(slot is >= 0 and < 255 ? (byte)slot : byte.MaxValue);
                Wire.PutU16(packet, (ushort)skill.Key);
                packet.Add((byte)Math.Clamp(skill.Value.Level, 1, 255));
            }
            Wire.PutU32(packet, 0);
            packet.AddRange(new byte[5 * 4 + 8 + 8 + 1]);
        }
        return packet.ToArray();
    }
}
