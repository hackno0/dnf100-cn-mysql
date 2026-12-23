#nullable enable
using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading.Tasks;

namespace FreshRoot;

public sealed partial class CharStore
{
    internal sealed record AvatarTint(long Item, int Period, long Started, ushort Color);

    // Slot numbers in the bag and on the actor are independent. An empty
    // entry has no tint. Old characters don't need a data conversion.
    internal const int WornTint = 65536;
    internal static Dictionary<int,AvatarTint> AvatarTints(CharRow row)
    {
        using var json = JsonDocument.Parse(row.StateJson);
        if (!json.RootElement.TryGetProperty("avatar_dyes", out var data)) return new();
        return data.Deserialize<Dictionary<int,AvatarTint>>() ?? new();
    }

    private static string WriteTints(string state,Dictionary<int,AvatarTint> tints)
    {
        var root = JsonNode.Parse(state)!.AsObject();
        if (tints.Count == 0) root.Remove("avatar_dyes");
        else root["avatar_dyes"] = JsonSerializer.SerializeToNode(tints);
        return root.ToJsonString();
    }

    private static string ExchangeTints(string state, CharRow row, int incoming, int outgoing, int returned)
    {
        var tints = AvatarTints(row);
        if (tints.Count == 0) return state;
        tints.Remove(incoming,out var a);
        tints.Remove(outgoing,out var b);
        tints.Remove(returned);
        if (a != null) tints[outgoing] = a;
        if (b != null) tints[returned] = b;
        return WriteTints(state,tints);
    }

    internal sealed record DyeResult(CharRow Row, long Material, long Remaining, ushort Color);

    internal DyeResult? DyeAvatar(CharRow row,ushort source,ushort target)
    {
        var bag = GetInventory(row);
        if (bag.Count(i => i.Slot == source) != 1) return null;
        var material = bag.First(i => i.Slot == source);
        if (!AvatarDyes.IsMaterial(material.ItemId) || material.Count <= 0 ||
            !AllowedBagPosition(row,material.ItemId,source)) return null;
        var avatars = GetAvatarInventory(row);
        if (avatars.Count(i => i.Slot == target) != 1) return null;
        var item = avatars.First(i => i.Slot == target);
        if (item.Count != 1 || MayRewardsCN.PandaOutfit(item.ItemId) || GiftCatalog.AvatarSlot(item.ItemId) is < 0 or > 7 ||
            Packets.AvatarExpiry(item.Period,item.PurchasedAt,DateTimeOffset.UtcNow.ToUnixTimeSeconds()).AvatarValue == uint.MaxValue)
            return null;
        var root = JsonNode.Parse(row.StateJson)!.AsObject();
        if (LockedForCraft(root,source) || root["avatar_locks"] != null &&
            (root["avatar_locks"] is not JsonObject locks || locks.ContainsKey(target.ToString()))) return null;
        var tints = AvatarTints(row);
        if (tints.TryGetValue(target,out var old) &&
            (old == null || old.Item != item.ItemId || old.Period != item.Period || old.Started != item.PurchasedAt))
            return null;
        int color = AvatarDyes.Color(material.ItemId,item.ItemId,old?.Color ?? 0,row.Job);
        if (color < 0 || !ConsumeCraft(bag,source,material.ItemId,1)) return null;
        if (material.Count == 1 && !ClearBagPosition(root,row,source,false)) return null;
        if (color == 0) tints.Remove(target);
        else tints[target] = new(item.ItemId,item.Period,item.PurchasedAt,(ushort)color);
        var next = WriteReceivedItems(row,root.ToJsonString(),bag);
        if (next == null) return null;
        var saved = CommitCharacterState(row,WriteTints(next,tints));
        return saved == null ? null : new(saved,material.ItemId,material.Count-1,(ushort)color);
    }
}

internal static class AvatarTintRows
{
    // All three CN100 layouts carry the same optional four-byte color data,
    // preceded by its length. Keep the original rows for undyed items.
    private static byte[] AddColor(byte[] bytes,int at,ushort color)
    {
        if (color is 0 or > 47 || at < 0 || at+4 > bytes.Length ||
            BinaryPrimitives.ReadUInt32LittleEndian(bytes.AsSpan(at)) != 0) return bytes;
        var result = new byte[bytes.Length+4];
        bytes.AsSpan(0,at).CopyTo(result);
        BinaryPrimitives.WriteUInt32LittleEndian(result.AsSpan(at),4);
        BinaryPrimitives.WriteUInt16LittleEndian(result.AsSpan(at+4),color);
        bytes.AsSpan(at+4).CopyTo(result.AsSpan(at+8));
        return result;
    }

    // NOTI13/14 list 1: 3-byte prefix, 153-byte item, socket blob, dye
    // blob and the trailing field. Our original socket length is zero.
    internal static byte[] Bag(byte[] bytes,Dictionary<int,CharStore.AvatarTint> tints)
    {
        if (tints.Count == 0 || bytes.Length != 168 || bytes[0] != 1 ||
            !tints.TryGetValue(BitConverter.ToUInt16(bytes,3),out var tint) ||
            tint == null || BitConverter.ToUInt32(bytes,5) != tint.Item ||
            BitConverter.ToUInt32(bytes,156) != 0) return bytes;
        return AddColor(bytes,160,tint.Color);
    }

    // Apply after normal pet/aura and stat-row processing so their offsets
    // still refer to the unchanged original layout. Process back to front.
    internal static byte[] Scene(byte[] packet,CharRow row)
    {
        var tints = CharStore.AvatarTints(row);
        if (tints.Count == 0 || packet.Length < 511 || packet[0] != 0) return packet;
        int rows = 151 + BitConverter.ToInt32(packet,147) + 6;
        if (rows < 157 || rows+14*25 > packet.Length || packet[rows-1] != 14) return packet;
        for (int part = 7; part >= 0; part--)
        {
            int at = rows+part*25;
            if (packet[at] == part && tints.TryGetValue(CharStore.WornTint+part,out var tint) &&
                tint != null && BitConverter.ToUInt32(packet,at+1) == tint.Item)
                packet = AddColor(packet,at+5,tint.Color);
        }
        return packet;
    }

    internal static byte[] Actor(byte[] packet,CharRow row)
    {
        var tints = CharStore.AvatarTints(row);
        if (tints.Count == 0 || packet.Length < 134 || packet[0] != 1) return packet;
        // Mode1WithEquipment writes the eight dyeable parts first in
        // ascending order. Stop before any non-avatar or companion.
        int n = 0;
        while (n < packet[133] && n < 8 && 134+(n+1)*123 <= packet.Length &&
               packet[134+n*123] <= 7) n++;
        for (int i = n-1; i >= 0; i--)
        {
            int at = 134+i*123;
            if (tints.TryGetValue(CharStore.WornTint+packet[at],out var tint) && tint != null &&
                BitConverter.ToUInt32(packet,at+1) == tint.Item && BitConverter.ToUInt32(packet,at+30) == 0)
                packet = AddColor(packet,at+34,tint.Color);
        }
        return packet;
    }
}

public sealed partial class GameServer
{
    // CN100 C490. Both indexes are supplied by the native dye window.
    private async Task HandleAvatarDyeAsync(Stream stream,GameSession s,byte[] body)
    {
        if (body.Length != 4 || s.Phase != "Town" || !CurrentPlayer(s) || s.Selected is not { } row ||
            _store.DyeAvatar(row,BitConverter.ToUInt16(body,0),BitConverter.ToUInt16(body,2)) is not { } change)
        {
            await SendAsync(stream,s,1,490,Packets.Fail(17),"avatar-dye-rejected490");
            if (CurrentPlayer(s)) await ActivityFeedbackAsync(stream,s,
                "染色未消耗。请选未锁定、可染色的装扮，确认染色剂品级合适且颜色有变化。");
            return;
        }
        ApplyTicketRow(s,change.Row);
        ushort slot = BitConverter.ToUInt16(body,0);
        var ack = new List<byte> { 1 };
        Wire.PutU16(ack,BitConverter.ToUInt16(body,2));
        Wire.PutU32(ack,4);
        Wire.PutU16(ack,change.Color);
        Wire.PutU16(ack,0);
        await SendAsync(stream,s,1,490,ack.ToArray(),"avatar-dye490");
        await SendAsync(stream,s,0,14,Packets.UpdateItem14(slot,change.Remaining > 0 ? change.Material : uint.MaxValue,
            change.Remaining),"avatar-dye-material14");
    }
}
