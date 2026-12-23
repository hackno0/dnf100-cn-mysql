#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;

namespace FreshRoot;

public sealed partial class GameServer
{
    private sealed record GuildInvitation(GameSession From,GameSession To,int FromActor,int ToActor,int Guild,long Deadline);
    private readonly object _guildInvitationGate=new();
    private readonly Dictionary<int,GuildInvitation> _guildInvitations=new();
    private void ClearGuildInvitations(GameSession session)
    {
        lock(_guildInvitationGate)
            foreach(var id in _guildInvitations.Where(p=>p.Value.From==session||p.Value.To==session).Select(p=>p.Key).ToArray())_guildInvitations.Remove(id);
    }
    private async Task HandleGuildInviteAsync(Stream stream,GameSession from,byte[] body)
    {
        async Task Reject(byte error=3)=>await SendAsync(stream,from,1,151,Packets.Fail(error),"guild-invite-rejected");
        if(!CurrentPlayer(from)||from.Selected is not {} origin||from.Phase!="Town"||body.Length<5) {await Reject();return;}
        int at=1;
        if(!NativeSocialText.Read(body,ref at,30,out var name)||string.IsNullOrWhiteSpace(name)||!GuildApplicationPackets.Padding(body,at)||
            body[0]!=ChannelOp1For(from)[7]) {await Reject();return;}
        var targets=_online.Values.Where(s=>CurrentPlayer(s)&&s.Selected?.Name==name).Take(2).ToArray();
        if(targets.Length!=1) {await Reject();return;}
        var target=targets[0];
        if(target.Selected is not {} recipient||target==from||recipient.AccountId==origin.AccountId||target.Phase!="Town"||target.GamePort!=from.GamePort) {await Reject();return;}
        if(_store.GuildFor(origin,DateTimeOffset.UtcNow) is not {} guild||guild.Group.Leader!=origin.Id) {await Reject(36);return;}
        if(_store.GuildFor(recipient,DateTimeOffset.UtcNow)!=null) {await Reject(39);return;}
        if(guild.Members.Length>=GuildCN.MemberLimit) {await Reject(38);return;}
        long now=Environment.TickCount64;bool reserved;
        lock(_guildInvitationGate) {
            foreach(var id in _guildInvitations.Where(p=>p.Value.Deadline<=now).Select(p=>p.Key).ToArray())_guildInvitations.Remove(id);
            reserved=!_guildInvitations.Values.Any(p=>p.From==from||p.To==from||p.From==target||p.To==target);
            if(reserved)_guildInvitations[recipient.Id]=new(from,target,origin.Id,recipient.Id,guild.Group.Id,now+15000);
        }
        if(!reserved) {await Reject(103);return;}
        await SendAsync(stream,from,1,151,Packets.Ack(),"guild-invite151");
        await SendToSessionAsync(target,0,147,GuildApplicationPackets.Invitation(guild,origin.Name),"guild-invite147");
    }
    private async Task HandleGuildInviteAnswerAsync(Stream stream,GameSession target,byte[] body)
    {
        if(!CurrentPlayer(target)||target.Selected is not {} recipient||body.Length!=1||body[0]>1) {
            await SendAsync(stream,target,1,152,Packets.Fail(103),"guild-answer-invalid");return;
        }
        GuildInvitation? invite;
        lock(_guildInvitationGate)_guildInvitations.Remove(recipient.Id,out invite);
        bool current=invite!=null&&invite.To==target&&invite.ToActor==recipient.Id&&invite.From.Selected?.Id==invite.FromActor&&
            CurrentPlayer(invite.From)&&invite.Deadline>Environment.TickCount64&&target.Phase=="Town"&&invite.From.Phase=="Town"&&
            target.GamePort==invite.From.GamePort;
        bool accept=body[0]==1;
        GuildApplicationReply? joined=current&&accept?_store.JoinGuildInvitation(invite!.From.Selected!,recipient,invite.Guild,DateTimeOffset.UtcNow):null;
        if(accept)await SendAsync(stream,target,1,152,joined?.Ok==true?Packets.Ack():Packets.Fail(103),"guild-answer152");
        if(invite!=null&&CurrentPlayer(invite.From)&&invite.From.Selected?.Id==invite.FromActor)
            await SendToSessionAsync(invite.From,0,148,GuildApplicationPackets.InvitationResult(joined?.Ok==true,recipient.Name),"guild-answer148");
        if(joined?.Ok==true&&joined.Guild!=null) {
            await GuildLoginAsync(stream,target);await RefreshGuildViewsAsync(joined.Guild.Group.Id);
            await PublishGuildApplicationsAsync(joined.Guild.Group.Leader);
        }
    }
}
