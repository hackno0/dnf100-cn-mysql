#nullable enable
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace FreshRoot;
public sealed partial class CharStore
{
    public static byte[] GetWatchedCutscenes(CharRow row)
    {
        using var doc=JsonDocument.Parse(row.StateJson);
        return doc.RootElement.TryGetProperty("watched_cutscenes",out var value)
            ?value.EnumerateArray().Select(v=>v.GetByte()).Distinct().Order().ToArray():Array.Empty<byte>();
    }
    public static byte[] EntryCutsceneFlags(CharRow row)
    {
        // Recorded C143 flags are not login story-restoration keys.
        // Keep history separate; never invent tutorial/story progress from level.
        return GetWatchedCutscenes(row);
    }
    public CharRow MarkCutsceneSeen(CharRow expected,byte key)
    {
        var seen=GetWatchedCutscenes(expected);if(seen.Contains(key))return expected;
        var state=JsonNode.Parse(expected.StateJson)!.AsObject();state["watched_cutscenes"]=JsonSerializer.SerializeToNode(seen.Append(key).Order().Select(k=>(int)k).ToArray());
        return CommitCharacterState(expected,state.ToJsonString());
    }
    // C143 flag 38 and the tutorial potion are one receipt. If inventory
    // placement fails, do not consume the one opportunity to receive it.
    internal (CharRow? Row, int Slot, long Count, bool New) ReceiveTutorialPotion(CharRow row)
    {
        var seen = GetWatchedCutscenes(row);
        if (seen.Contains((byte)38) || IsTutorialFinished(row)) return (row,-1,0,false);
        var inventory = GetInventory(row);
        var root = JsonNode.Parse(row.StateJson)!.AsObject();
        // PVF tutorial_8474.stk, stack limit 1000. Respect locked slots and
        // leave room for a new stack if the first one is already full.
        var available = inventory.Where(i => i.ItemId == 8474 && i.Count is > 0 and < 1000 &&
            AllowedBagPosition(row,8474,i.Slot) && !LockedForCraft(root,i.Slot)).ToArray();
        int slot;
        long count;
        if (available.Length != 0)
        {
            var stack = available[0];
            slot = stack.Slot;
            count = stack.Count + 1;
            inventory[inventory.IndexOf(stack)] = (slot,8474,count);
        }
        else
        {
            var used = inventory.Select(i=>i.Slot).ToHashSet();
            int last = 96 + GetExpansionExtraSlots(row);
            for (int i=3;i<=last;i++) if (LockedForCraft(root,i)) used.Add(i);
            slot = FirstFreeSlot(used,3,8);
            if (slot < 0) slot = FirstFreeSlot(used,65,last);
            if (slot < 0) return (null,-1,0,false);
            count = 1;
            inventory.Add((slot,8474,count));
        }
        root["watched_cutscenes"] = JsonSerializer.SerializeToNode(seen.Append((byte)38).Order().Select(i=>(int)i).ToArray());
        string? next = WriteReceivedItems(row,root.ToJsonString(),inventory);
        return (next == null ? null : CommitCharacterState(row,next),slot,count,available.Length==0);
    }
    public byte[] GetAccountTutorialFlags(string accountId)
    {
        lock (_gate)
        {
            if (accountId.Length == 0) return Array.Empty<byte>();
            if (_file.AccountTutorialFlags.TryGetValue(accountId, out var flags))
                return flags.Where(f => f < 16).Distinct().Order().ToArray();
            return Array.Empty<byte>();
        }
    }
    public bool SetAccountFlag(string accountId, byte flag)
    {
        if (accountId.Length == 0 || flag >= 16) return false;
        lock (_gate)
        {
            var existing = _file.AccountTutorialFlags.GetValueOrDefault(accountId);
            if (existing?.Contains(flag) == true) return false;
            var flags = existing == null ? new List<byte>() : new List<byte>(existing);
            flags.Add(flag);
            flags.Sort();
            var next = _file.Stage();
            next.AccountTutorialFlags = new(_file.AccountTutorialFlags) { [accountId] = flags };
            SaveFile(next);
            return true;
        }
    }
    public static byte[] AccountTutorialFlagsPacket(byte[] flags)
    {
        var list = flags.Where(f => f < 16).Distinct().Order().ToArray();
        var body = new byte[1 + list.Length];
        body[0] = (byte)list.Length;
        Array.Copy(list, 0, body, 1, list.Length);
        return body;
    }
}


