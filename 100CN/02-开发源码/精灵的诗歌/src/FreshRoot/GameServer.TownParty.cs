using System.IO;
using System.Threading.Tasks;
namespace FreshRoot;
public sealed partial class GameServer
{
    private static bool SameActiveParty(GameSession a,GameSession b)=>a.PartyId!=0&&a.PartyId==b.PartyId&&a.GamePort==b.GamePort;
    private async Task SendTownPeerInfoAsync(GameSession viewer,GameSession peer)
    {
        await SendToSessionAsync(viewer,0,2,UserInfo637For(peer,2,peer:true),$"town-peer-info0 char={peer.Selected.Id} to={viewer.Selected.Id}");
        await SendToSessionAsync(viewer,0,2,TownUserInfo549For(peer),$"town-peer-info1 char={peer.Selected.Id} to={viewer.Selected.Id}");
        viewer.KnownTownActors.TryAdd(peer.Selected.Id,0);
    }
    // C36 changes the scene only. Initial login/inventory/party creation must
    // not be replayed here: full N9 reinitializes already connected members.
    private async Task SendTownAreaAsync(Stream stream,GameSession session)
    {
        if (!session.BackpackInitSent)
        {
            await TownBurstAsync(stream,session);
            return;
        }
        await SendAsync(stream,session,0,23,Packets.UserArea((uint)session.Selected.Id,session.Town,session.Area,session.X,session.Y,session.Dir),"town-transition23");
        await SendAsync(stream,session,0,24,Packets.AreaUsersSelf(session.Town,session.Area,(uint)session.Selected.Id,session.X,session.Y,session.Dir),"town-transition24");
        session.Phase="Town";
    }
}
