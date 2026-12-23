#nullable enable
using System;
using System.Buffers.Binary;
using System.IO;
using System.Linq;
using System.Threading.Tasks;

namespace FreshRoot;

public sealed partial class GameServer
{
    // CN100 single-actor mode 0, before name/pet/aura expansion. After the
    // signed emotion index come 3 flags, a dword, 6 flags, a dword and a byte.
    // The action byte immediately after emotion is 0xff in the original template.
    private static void WriteSceneMood(byte[] template,CharRow? row)
    {
        const int expert=151+4+6+14*25+66;
        const int mood=expert+5+1+4+4+2+4+8+1+4+1+2+1+2+1;
        if (template.Length!=mood+2+18 || template[mood+2]!=byte.MaxValue) return;
        BinaryPrimitives.WriteUInt16LittleEndian(template.AsSpan(mood,2),CharStore.BasicMood(row));
    }

    private async Task HandleMoodSelectionAsync(Stream stream, GameSession s, byte[] body)
    {
        if (body.Length != 2 || s.Phase != "Town" || s.Selected is not { } selected || !CurrentPlayer(s))
            return;

        ushort id = BinaryPrimitives.ReadUInt16LittleEndian(body);
        if (!CharStore.IsBasicMood(id))
        {
            _log.Write($"DIAG mood-selection op=254 char={selected.Id} id={id} skipped=unverified-entitlement");
            return;
        }

        var updated = _store.SaveBasicMood(selected, id);
        if (updated == null)
        {
            _log.Write($"DIAG mood-selection op=254 char={selected.Id} id={id} skipped=state-not-committed");
            return;
        }
        ApplyTicketRow(s, updated);

        // Confirm even a repeated selection. Type 0/254 is dungeon-specific.
        var reply = new byte[] { 1, body[0], body[1] };
        await SendAsync(stream, s, 1, 254, reply, $"mood-selection char={selected.Id} id={id}");
        // The panel and actor both consume mode 0. Do not re-enter the map
        // or replace its actors via an area update on a cosmetic change.
        await SendAsync(stream,s,0,2,UserInfo637For(s,2),$"mood-scene char={selected.Id} id={id}");
        await SendAsync(stream,s,0,2,TownUserInfo549For(s),"mood-appearance");
        foreach (var peer in _online.Values.Where(p=>p!=s && SharesTown(s,p) &&
            p.KnownTownActors.ContainsKey(selected.Id) && CurrentPlayer(p)).ToArray())
        {
            if (s.Selected?.Id!=selected.Id || !CurrentPlayer(s)) break;
            if (peer.Selected!=null && SharesTown(s,peer) && CurrentPlayer(peer))
                await SendTownPeerInfoAsync(peer,s);
        }
    }
}
