#nullable enable
using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;

namespace FreshRoot;

public sealed partial class GameServer
{
    private async Task PublishGuildPendingAsync(GameSession session)
    {
        if(!CurrentPlayer(session)||session.Selected is not {} row)return;
        await SendToSessionAsync(session,0,308,GuildApplicationPackets.Pending(_store.PendingGuildApplication(row,DateTimeOffset.UtcNow)),"guild-pending308");
    }
    private async Task PublishGuildApplicationsAsync(int owner)
    {
        if(!_online.TryGetValue(owner,out var session)||!CurrentPlayer(session)||session.Selected is not {} row)return;
        if(_store.GuildApplications(row) is {} applications)
            await SendToSessionAsync(session,1,352,GuildApplicationPackets.Applications(applications),"guild-applications352");
    }
    private async Task RefreshGuildViewsAsync(int guild)
    {
        foreach(var session in _online.Values.Where(CurrentPlayer).ToArray()) {
            if(session.Stream!=null&&_store.GuildFor(session.Selected,DateTimeOffset.UtcNow) is {} view&&view.Group.Id==guild)
                await GuildShowAsync(session.Stream,session,view);
        }
    }
    private (byte Group,byte Channel)? GuildPresence(int actor)
    {
        if(!_online.TryGetValue(actor,out var session)||!CurrentPlayer(session)||session.Phase is not ("Town" or "Dungeon"))return null;
        var channel=ChannelOp1For(session);return(channel[7],channel[9]);
    }
    private async Task<bool> TryGuildDirectoryAsync(Stream stream,GameSession sender,ushort opcode,byte[] body)
    {
        if(!GuildApplicationPackets.Command(opcode))return false;
        async Task Reply(byte[] packet)=>await SendAsync(stream,sender,1,opcode,packet,"guild-directory");
        if(!CurrentPlayer(sender)||sender.Selected is not {} row||sender.Phase!="Town") {
            await Reply(Packets.Fail(23));return true;
        }
        var now=DateTimeOffset.UtcNow;
        switch(opcode) {
            case 1445:
                if(GuildApplicationPackets.ReadSearch(body) is not {} filter)break;
                var search=_store.SearchGuilds(filter.Mode,filter.Name,filter.Tags,filter.Page,now);
                await Reply(GuildApplicationPackets.SearchReply(search.Total,filter.Page,search.Rows));return true;
            case 347:case 737:
                if(!GuildApplicationPackets.Name(body,out var name)||_store.FindGuild(name,now) is not {} directory)break;
                await Reply(opcode==737?GuildApplicationPackets.Details(directory):GuildApplicationPackets.Check(directory));return true;
            case 348:
                if(!GuildApplicationPackets.Application(body,out var guildName,out var message))break;
                var applied=_store.SubmitGuildApplication(row,guildName,message,ChannelOp1For(sender)[7],now);
                if(!applied.Ok||applied.Guild==null) {
                    await Reply(Packets.Fail(23));await ActivityFeedbackAsync(stream,sender,applied.Message);return true;
                }
                await Reply(GuildApplicationPackets.Applied(applied.Guild));
                if(applied.Joined) {
                    await GuildLoginAsync(stream,sender);
                    await RefreshGuildViewsAsync(applied.Guild.Group.Id);
                }else await PublishGuildPendingAsync(sender);
                await PublishGuildApplicationsAsync(applied.Guild.Group.Leader);return true;
            case 349:
                if(body.Length<4||!GuildApplicationPackets.Padding(body,4)||
                    !_store.CancelGuildApplication(row,BitConverter.ToInt32(body)))break;
                await Reply(Packets.Ack());await PublishGuildPendingAsync(sender);return true;
            case 352:
                if(body.Length!=0||_store.GuildApplications(row) is not {} applications)break;
                await Reply(GuildApplicationPackets.Applications(applications));return true;
            case 365:
                if(body.Length!=0)break;
                await PublishGuildPendingAsync(sender);return true;
            case 350:case 351:
                bool approve=opcode==350;int width=approve?5:8;
                if(body.Length<width||!GuildApplicationPackets.Padding(body,width))break;
                int actor=BitConverter.ToInt32(body);uint group=approve?body[4]:BitConverter.ToUInt32(body,4);
                if(actor is <=0 or >ushort.MaxValue||group>byte.MaxValue||group!=ChannelOp1For(sender)[7])break;
                var decision=_store.DecideGuildApplication(row,actor,(byte)group,approve,now);
                if(!decision.Ok) {
                    await Reply(approve?[..Packets.Fail(23),..body.AsSpan(0,width)]:Packets.Fail(23));
                    await ActivityFeedbackAsync(stream,sender,decision.Message);return true;
                }
                await Reply([1,..body.AsSpan(0,width)]);
                await PublishGuildApplicationsAsync(row.Id);
                if(_online.TryGetValue(actor,out var member)&&CurrentPlayer(member)&&member.Selected?.AccountId==decision.Target?.AccountId) {
                    if(approve&&member.Stream!=null)await GuildLoginAsync(member.Stream,member);
                    else await PublishGuildPendingAsync(member);
                }
                if(decision.Guild!=null)await RefreshGuildViewsAsync(decision.Guild.Group.Id);
                return true;
        }
        await Reply(Packets.Fail(23));return true;
    }
}
