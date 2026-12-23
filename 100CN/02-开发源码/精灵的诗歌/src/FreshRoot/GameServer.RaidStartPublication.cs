#nullable enable
using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;

namespace FreshRoot;

public sealed partial class GameServer
{
    // Called under the party gate before the first map can charge tickets.
    // First payment requires the full original live roster. Publishing a
    // partial start would strand its healthy members with an unpayable run.
    private async Task PublishUnpaidRaidStartAsync(GameSession leader,GameSession[] members,
        RaidAdmission admission,ushort ackOp,Func<GameSession,Task> publish)
    {
        await SpecialConnectionStepAsync(leader,()=>SendAsync(leader.Stream!,leader,1,ackOp,Packets.Ack(),"raid-start-confirm"));
        foreach(var member in members)await SpecialConnectionStepAsync(member,()=>publish(member));
        if(ackOp==658 && leader.Anton is {} raid)
        {
            raid.State=AntonState.Fighting;
            raid.Phase=RaidPhase(leader);
            foreach(var member in members)await SpecialConnectionStepAsync(member,async ()=>
            {
                await SendToSessionAsync(member,0,578,AntonPackets.Modify(raid,leader.Selected!,2),"raid-start-object578");
                await SendToSessionAsync(member,0,574,AntonPackets.State(raid),"raid-start-state574");
            });
        }
        if(members.All(p=>CurrentPlayer(p)&&p.Stream!=null))return;
        if(admission.Paid!=0)throw new InvalidOperationException("Cannot cancel a paid raid as an unpublished start.");

        var raids=members.Select(p=>p.Anton).Where(r=>r!=null).Distinct().ToArray();
        var parties=members.Select(p=>p.PartyId).Where(id=>id!=0).Distinct().ToArray();
        // Clear the whole unpaid run before corrective output. A second
        // receiver failure must not leave an active copy on another player.
        foreach(var p in members)
        {
            p.SpecialRunKind=0;p.SpecialRunPartyId=0;
            p.SpecialRunMembers=p.SpecialRunInitialMembers=0;p.SpecialPartyMode=0;
            p.Ozma=null;p.Sirocco=null;p.Prey=null;p.CosmoFiend=null!;
            p.OzmaRewards=p.SiroccoRewards=p.PreyRewards=p.CosmoFiendRewards=[];
            p.RaidTitles=null!;p.Anton=null!;p.RaidWaiting=false;
        }
        foreach(int key in _raidInvites.Where(entry=>raids.Contains(entry.Value.Raid)).Select(entry=>entry.Key).ToArray())_raidInvites.Remove(key);
        foreach(uint party in parties)await RefreshSpecialConnectionsAsync(party);
        foreach(var member in members.Where(CurrentPlayer))await SpecialConnectionStepAsync(member,async ()=>
        {
            await SendToSessionAsync(member,0,574,[(byte)AntonState.Recruiting,0],"raid-start-cancelled574");
            foreach(var old in raids)await SendToSessionAsync(member,0,578,AntonPackets.ModifyRemove(old!.Id),"raid-start-cancelled578");
            await SendToSessionAsync(member,0,577,AntonPackets.Directory(ChannelRaidsFor(member)),"raid-start-cancelled577");
            await ActivityFeedbackAsync(member.Stream!,member,"开团时有成员断开，本次尚未扣门票或次数。已取消本次开局，请重新组建攻坚队。");
        });
        _log.Write($"raid-start-cancelled-unpaid op={ackOp} members={members.Length} connected={members.Count(CurrentPlayer)}");
    }
}
