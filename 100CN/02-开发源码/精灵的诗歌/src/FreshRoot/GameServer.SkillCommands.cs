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
    private const string CommandKey = "skill_commands";

    // 03A71410 validates the wire sequence before rebuilding the input actions.
    private static bool LegalCommand(ReadOnlySpan<byte> keys)
    {
        if (keys.Length is <1 or >5 || (keys.Length==1 && keys[0] is 5 or 6) ||
            keys[^1] is not (4 or 5 or 6 or 8)) return false;
        foreach (byte key in keys[..^1])
            if (key==7 || key>12) return false;
        return true;
    }

    internal static Dictionary<int,byte[]> SkillCommands(CharRow row)
    {
        if (!row.StateJson.Contains("\""+CommandKey+"\"",StringComparison.Ordinal)) return new();
        using var doc=JsonDocument.Parse(row.StateJson);
        if (!doc.RootElement.TryGetProperty(CommandKey,out var entries)) return new();
        return entries.Deserialize<Dictionary<int,byte[]>>() ?? new();
    }

    internal CharRow? SaveSkillCommands(CharRow row,ReadOnlySpan<byte> body)
    {
        // 03A70290 submits the entire map, including zero-length reset rows.
        if (body.IsEmpty) return null;
        int count=body[0];
        body=body[1..];
        var learned=GetSkills(row);
        var seen=new HashSet<int>();
        var changed=new SortedDictionary<int,byte[]>();
        for (int i=0;i<count;i++)
        {
            if (body.Length<3) return null;
            int id=BinaryPrimitives.ReadUInt16LittleEndian(body), length=body[2];
            body=body[3..];
            if (id==0 || !seen.Add(id) || length>body.Length) return null;
            if (length==0) continue;
            // A refunded or changed skill can still reside in the client map.
            // Only known class skills may be saved. N19 only emits learned ones.
            if (!LegalCommand(body[..length]) ||
                (!learned.ContainsKey(id) && SkillBranches.Get(row.Job,id,GetGrowType(row))==null)) return null;
            changed.Add(id,body[..length].ToArray());
            body=body[length..];
        }
        if (!body.IsEmpty) return null;
        var previous=SkillCommands(row);
        if (previous.Count==changed.Count &&
            changed.All(kv=>previous.TryGetValue(kv.Key,out var keys) && kv.Value.AsSpan().SequenceEqual(keys)))
            return row;
        var root=JsonNode.Parse(row.StateJson)!.AsObject();
        if (changed.Count==0) root.Remove(CommandKey);
        else root[CommandKey]=JsonSerializer.SerializeToNode(changed);
        return CommitCharacterState(row,root.ToJsonString());
    }
}

public sealed partial class GameServer
{
    private byte[] SkillPacketFor(GameSession s)
    {
        var row=s.Selected;
        return Packets.BuildSkillInfo(AvailableSp(s,row?.Level??1),SkillList(s),
            row==null ? 0 : CharStore.AvailableTp(row), row==null ? null : CharStore.SkillCommands(row));
    }

    private async Task HandleSkillCommandsAsync(Stream stream,GameSession s,byte[] body)
    {
        var before=s.Selected;
        var updated=before!=null && CurrentPlayer(s) && s.Phase is ("Town" or "Dungeon")
            ? _store.SaveSkillCommands(before,body) : null;
        if (updated!=null && updated!=before) ApplyTicketRow(s,updated);
        // 03028228 clears the editor wait state. On success the native client
        // applies the full map itself. Do not refresh the skill tree mid-edit.
        await SendAsync(stream,s,1,331,updated==null ? Packets.Fail(250) : Packets.Ack(),
            updated==null ? "skill-command-rejected331" : "skill-command-saved331");
    }
}
