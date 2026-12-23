#nullable enable
using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;

namespace FreshRoot;

internal sealed record TownBeast(int Owner,byte Type,byte Action,long NextAction);

public sealed partial class GameServer
{
    // N2 mode 0: two 1-byte channel fields precede the 140-byte summary.
    // The client reads the signed action/type from offsets 131/132 in that
    // summary. Type 0 is a real animal, only -1 marks an absent set.
    private static void WriteBeastSummary(byte[] packet,GameSession s,bool dungeon)
    {
        var kind=UniqueBeasts.Worn(s.Selected);
        var live=s.Beast;
        packet[136]=kind.HasValue ? (byte)1 : (byte)0;
        packet[137]=kind?.Number ?? byte.MaxValue;
        if (!dungeon && kind.HasValue && live!=null && s.Selected?.Id==live.Owner &&
            live.Type==kind.Value.Number && live.Action is 2 or 3) packet[136]=live.Action;
    }

    private async Task NotifyBeastPeersAsync(GameSession s)
    {
        if (s.Phase!="Town" || s.Selected is not {} row || !CurrentPlayer(s)) return;
        foreach (var other in _online.Values.Where(p=>p!=s && SharesTown(s,p) &&
            p.KnownTownActors.ContainsKey(row.Id) && CurrentPlayer(p)).ToArray())
        {
            if (!SharesTown(s,other) || s.Selected?.Id!=row.Id) continue;
            await SendTownPeerInfoAsync(other,s);
        }
    }

    private async Task HandleBeastAsync(Stream stream,GameSession s,byte[] body)
    {
        int requested=body.Length==20 ? BitConverter.ToInt32(body,16) : -1;
        if (requested is <1 or >3 || !CurrentPlayer(s) || s.Selected is not {} row ||
            s.Phase!="Town" || s.PlayerDead)
        {
            await SendAsync(stream,s,1,1786,Packets.Fail(19),"beast-invalid-1786");
            return;
        }
        var kind=UniqueBeasts.Worn(row);
        var live=s.Beast;
        long now=Environment.TickCount64;
        if (kind==null)
        {
            s.Beast=null;
            await SendAsync(stream,s,1,1786,Packets.Fail(19),"beast-incomplete-1786");
            await SendAsync(stream,s,0,2,UserInfo637For(s,2),"beast-no-set-2");
            if (live!=null) await NotifyBeastPeersAsync(s);
            return;
        }
        if (live!=null && live.Owner==row.Id && live.Type==kind.Value.Number)
        {
            if (live.Action==requested)
            {
                await SendAsync(stream,s,1,1786,new byte[]{1},"beast-same-1786");
                await SendAsync(stream,s,0,2,UserInfo637For(s,2),"beast-current-2");
                return;
            }
            if (now<live.NextAction)
            {
                await SendAsync(stream,s,1,1786,Packets.Fail(19),"beast-delay-1786");
                return;
            }
        }
        s.Beast=new(row.Id,kind.Value.Number,(byte)requested,now+kind.Value.DelayMs);
        await SendAsync(stream,s,1,1786,new byte[]{1},"beast-ok-1786");
        await SendAsync(stream,s,0,2,UserInfo637For(s,2),$"beast-state-2 type={kind.Value.Number} action={requested}");
        await SendAsync(stream,s,0,2,TownUserInfo549For(s),"beast-detail-2");
        await NotifyBeastPeersAsync(s);
    }

    private static void DiscardChangedBeast(GameSession s)
    {
        if (s.Beast is {} live && (s.Selected?.Id!=live.Owner ||
            UniqueBeasts.Worn(s.Selected)?.Number!=live.Type)) s.Beast=null;
    }
}
