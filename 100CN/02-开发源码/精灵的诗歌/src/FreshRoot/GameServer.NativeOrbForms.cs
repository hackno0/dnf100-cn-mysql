#nullable enable
using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;

namespace FreshRoot;

public sealed partial class GameServer
{
    // CN100 original limited-cube confirmation, common to the two item windows.
    // [u16 dragged slot][u32 dragged item][u16 coupon slot]. A right-click
    // or cancel is never a request to roll. Keep this handler product-specific.
    private async Task HandleNativeOrbFormAsync(Stream stream, GameSession s, byte[] body)
    {
        Task Reject(byte code) =>
            SendAsync(stream, s, 1, 338, Packets.Fail(code), "elf-orb-rejected338");

        if (body.Length != 8 || !ElfOrbTown(s) || s.Selected is not { } before)
        {
            await Reject(20);
            return;
        }

        ushort orbSlot = BinaryPrimitives.ReadUInt16LittleEndian(body);
        uint expectedOrb = BinaryPrimitives.ReadUInt32LittleEndian(body.AsSpan(2));
        ushort ticketSlot = BinaryPrimitives.ReadUInt16LittleEndian(body.AsSpan(6));
        var inventory = CharStore.GetInventory(before);
        if (orbSlot == ticketSlot || !ElfResolveOrb.Bead(expectedOrb) ||
            !inventory.Any(x => x.Slot == orbSlot && x.ItemId == expectedOrb && x.Count > 0) ||
            !inventory.Any(x => x.Slot == ticketSlot && x.ItemId == ElfResolveOrb.Ticket && x.Count > 0))
        {
            await Reject(20);
            return;
        }

        if (CharStore.LockedInBag(before, orbSlot) || CharStore.LockedInBag(before, ticketSlot))
        {
            await Reject(1);
            return;
        }

        var receipt = _store.ConvertElfResolveOrb(before, ticketSlot, orbSlot, expectedOrb, out string error);
        if (receipt == null)
        {
            await Reject(error.StartsWith("消耗品栏空间不足", StringComparison.Ordinal) ? (byte)22 : (byte)20);
            return;
        }

        ApplyTicketRow(s, receipt.Row);
        // The result window checks the object in the returned slot before it
        // renders. Do not send a failure after the inventory transaction commits.
        await SendCraftChangesAsync(stream, s, before);
        var ack = new List<byte>(13) { 1, 0 };
        Wire.PutU32(ack, (uint)receipt.Output);
        Wire.PutU16(ack, 1);
        Wire.PutU32(ack, (uint)receipt.ResultSlot);
        ack.Add(0);
        await SendAsync(stream, s, 1, 338, ack.ToArray(), "elf-orb-converted338");
    }
}
