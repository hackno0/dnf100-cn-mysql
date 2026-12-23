#nullable enable
using System;
using System.IO;
using System.Threading.Tasks;

namespace FreshRoot;

public sealed partial class GameServer
{
    // The two unexpanded 637-byte templates share the five bytes immediately after
    // the expert job. The actor name, avatar and pet projections can move these bytes.
    private static void WriteExpeditionDisguise(byte[] template,GameSession s)
    {
        if(template.Length!=637 || s.ExpeditionView is not {} view || view.Character!=s.Selected?.Id) return;
        var current=view.CurrentDisguise;
        int monster=current!=null && current.Active(Environment.TickCount64) ? current.Monster : 0;
        template[582]=(byte)(monster==0 ? 0 : 2);
        BitConverter.GetBytes(monster).CopyTo(template,583);
    }

    private async Task SelectExpeditionDisguiseAsync(Stream stream,GameSession s,byte[] body)
    {
        if(body.Length!=9 || body[0]!=2 || !CurrentPlayer(s) || !ExpeditionChannel(s) ||
            s.Selected is not {} row || s.ExpeditionView is not {} view || view.Character!=row.Id ||
            view.PendingDisguise is not {} waiting) return;
        int monster=BitConverter.ToInt32(body,1),item=BitConverter.ToInt32(body,5);
        if(waiting.Pick(item,monster,Environment.TickCount64) is not {} current) return;
        view.PendingDisguise=null;
        view.CurrentDisguise=current;
        await PublishExpeditionDisguiseAsync(stream,s);
    }

    private async Task ClearExpeditionDisguiseAsync(Stream stream,GameSession s,AeternaCN.Disguise? expired=null)
    {
        if(s.ExpeditionView is not {} view || view.Character!=s.Selected?.Id) return;
        if(expired!=null && !ReferenceEquals(view.CurrentDisguise,expired)) return;
        if(expired==null) view.PendingDisguise=null;
        if(view.CurrentDisguise==null) return;
        view.CurrentDisguise=null;
        await PublishExpeditionDisguiseAsync(stream,s);
    }

    private async Task PublishExpeditionDisguiseAsync(Stream stream,GameSession s)
    {
        if(!CurrentPlayer(s) || s.Selected is not {} row || s.Phase is not ("Town" or "Dungeon")) return;
        bool dungeon=s.Phase=="Dungeon";
        byte[] Scene(bool peer) => dungeon ? DungeonUserInfo637For(s,peer) : UserInfo637For(s,2,peer);
        await SendAsync(stream,s,0,2,Scene(false),"ilrustrea-disguise2");
        foreach(var viewer in _online.Values)
        {
            if(!CurrentPlayer(s) || s.Selected?.Id!=row.Id || (dungeon ? s.Phase!="Dungeon" : s.Phase!="Town")) return;
            if(viewer!=s && CurrentPlayer(viewer) && SeesScenePlayer(s,viewer,row.Id))
                await SendToSessionAsync(viewer,0,2,Scene(true),"ilrustrea-disguise-peer2");
        }
    }
}
