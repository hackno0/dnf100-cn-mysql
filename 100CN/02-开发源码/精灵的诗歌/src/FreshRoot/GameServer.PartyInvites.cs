using System;
using System.Collections.Generic;
using System.Linq;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
namespace FreshRoot;
public sealed partial class GameServer
{
    private sealed record Invitation(GameSession From,GameSession To,DateTime Expires,bool Application,uint PartyId);
    private readonly Dictionary<int,Invitation> _invitations=new();
    private readonly SemaphoreSlim _partyGate=new(1,1);
    private bool CurrentPlayer(GameSession s)=>!s.TransportFailed&&s.Authed&&s.Selected!=null&&s.Account==s.Selected.AccountId&&_online.TryGetValue(s.Selected.Id,out var live)&&live==s;
    // C10 context varies in native requests (captured 12, 13 and 18).
    // Context/fatigue are presentation data; membership is authorized from live sessions.
    public static bool IsPartyInvitePayload(byte[] body) => body.Length == 13 && body[2] == 0
        && BitConverter.ToUInt32(body,9) == 0;
    private async Task HandlePartyInviteAsync(GameSession from,byte[] body)
    {
        Task Deny()=>RefusePlayerMenuAsync(from.Stream,from,body);
        await _partyGate.WaitAsync();try{
        if(!IsPartyInvitePayload(body)||!CurrentPlayer(from)||!_online.TryGetValue(BitConverter.ToUInt16(body,0),out var to)||
            !CurrentPlayer(to)||from==to||from.Account==to.Account||!SharesTown(from,to)){await Deny();return;}
        bool application=from.PartyId==0&&to.PartyId!=0;
        if(application)
        {
            var head=_parties.Members(to.PartyId).FirstOrDefault();
            if(!_online.TryGetValue((int)head.Item2,out var leader)||!CurrentPlayer(leader)||
               leader.PartyId!=to.PartyId||!SharesTown(from,leader)){await Deny();return;}
            to=leader;
        }
        else if(to.PartyId!=0){await Deny();return;}
        if(BladeSongRestricted(from)||BladeSongRestricted(to))
        {
            await Deny();
            await ActivityFeedbackAsync(from.Stream,from,"当前活动角色尚未解除组队限制。");
            return;
        }
        var owner=application?to:from;
        if(owner.PartyId!=0&&(owner.SpecialRunPartyId==owner.PartyId||
            _parties.Members(owner.PartyId).FirstOrDefault().Item2!=(uint)owner.Selected.Id||
            _parties.Members(owner.PartyId).Count>=_parties.Capacity(owner.PartyId))){await Deny();return;}
        foreach(var id in _invitations.Where(x=>x.Value.Expires<=DateTime.UtcNow).Select(x=>x.Key).ToArray())_invitations.Remove(id);
        if(_invitations.TryGetValue(to.Selected.Id,out var old)&&old.From!=from){await Deny();return;}
        _invitations[to.Selected.Id]=new(from,to,DateTime.UtcNow.AddSeconds(60),application,owner.PartyId);
        if(!to.KnownTownActors.ContainsKey(from.Selected.Id))await SendTownPeerInfoAsync(to,from);
        var packet=new List<byte>();Wire.PutU16(packet,(ushort)from.Selected.Id);packet.Add(0);Wire.PutU32(packet,0);Wire.PutU16(packet,(ushort)Math.Clamp(CharStore.GetFatigue(from.Selected),0,ushort.MaxValue));Wire.PutU16(packet,100);Wire.PutU16(packet,(ushort)from.Selected.Level);Wire.PutU32(packet,0);
        _log.Write($"DIAG party-request from={from.Selected.Id} to={to.Selected.Id} application={application} party={owner.PartyId} context={BitConverter.ToUInt32(body,3)}");
        await SendToSessionAsync(to,0,7,packet.ToArray(),$"party-invite7 from={from.Selected.Id}");
        await SendAsync(from.Stream,from,1,10,Packets.Ack(),"party-invite-sent10");
        }finally{_partyGate.Release();}
    }
    private async Task HandlePartyReplyAsync(Stream stream,GameSession to,byte[] body)
    {
        if(body.Length>=3 && body[2]==10){await HandleRaidReplyAsync(stream,to,body);return;}
        byte kind=body.Length>=3 ? body[2] : (byte)0;
        Task Deny()=>SendAsync(stream,to,1,11,[..Packets.Fail(21),kind],"party-expired11");
        await _partyGate.WaitAsync();try{
        if(body.Length is not (7 or 9)||kind!=0||BitConverter.ToUInt32(body,3)>255||
            !CurrentPlayer(to)||!_invitations.TryGetValue(to.Selected.Id,out var invite)||invite.To!=to||
            invite.From.Selected?.Id!=BitConverter.ToUInt16(body,0)){await Deny();return;}
        _invitations.Remove(to.Selected.Id);
        var from=invite.From;
        if(invite.Expires<=DateTime.UtcNow||!CurrentPlayer(from)||!SharesTown(from,to)){await Deny();return;}
        // 04617F21 的普通邀请拒绝支路送 0 + U16(133)，不能按 7 字节同意处理。
        uint choice=InvitationDecision(body);
        if(choice!=0)
        {
            await SendAsync(stream,to,1,11,Packets.Ack(body[0],body[1],0),"party-declined11");
            var response=new List<byte>();
            Wire.PutU16(response,(ushort)to.Selected.Id);response.Add(0);Wire.PutU32(response,choice);
            await SendToSessionAsync(from,0,8,response.ToArray(),"party-declined8");
            return;
        }
        if(BladeSongRestricted(from)||BladeSongRestricted(to))
        {
            await Deny();
            await ActivityFeedbackAsync(stream,to,"当前活动角色尚未解除组队限制。");
            return;
        }
        var leader=invite.Application?to:from;var applicant=invite.Application?from:to;
        if(applicant.PartyId!=0||leader.PartyId!=invite.PartyId||leader.Account==applicant.Account||
            leader.PartyId!=0&&(leader.SpecialRunPartyId==leader.PartyId||
            _parties.Members(leader.PartyId).FirstOrDefault().Item2!=(uint)leader.Selected.Id||
            _parties.Members(leader.PartyId).Count>=_parties.Capacity(leader.PartyId))){await Deny();return;}
        var formed=_parties.Join(leader.PartyId,leader.Account,(uint)leader.Selected.Id);leader.PartyId=formed.PartyId;var joined=_parties.Join(leader.PartyId,applicant.Account,(uint)applicant.Selected.Id);applicant.PartyId=joined.PartyId;applicant.SpecialPartyMode=leader.SpecialPartyMode;
        var ack=new List<byte>{1};Wire.PutU16(ack,(ushort)from.Selected.Id);ack.Add(0);await SendAsync(stream,to,1,11,ack.ToArray(),"party-accept11");
        // Membership changes may introduce a character from another area.
        // Cache only new member identities before N9; do not reset known peers.
        foreach(var member in joined.Members)if(_online.TryGetValue((int)member.Item2,out var viewer))
            foreach(var peerMember in joined.Members)if(peerMember.Item2!=member.Item2&&_online.TryGetValue((int)peerMember.Item2,out var peer)&&!viewer.KnownTownActors.ContainsKey(peer.Selected.Id))
                await SendTownPeerInfoAsync(viewer,peer);
        // N11 installs actor+44. Native43432FC copies that value into the
        // connection at N9 initialization; a later N11 cannot repair its cached
        // zero destination. Prime endpoints before membership starts networking.
        await RefreshPartyEndpointsAsync(to, includeHosts:false);
        foreach(var member in joined.Members)if(_online.TryGetValue((int)member.Item2,out var s))await SendToSessionAsync(s,0,9,NativePartyInfo(s),"party-members9");
        foreach(var member in joined.Members)if(_online.TryGetValue((int)member.Item2,out var s))await SendPartyHostAsync(s,joined.Members);
        await SyncRecruitingRaidPartyAsync(leader);
        }finally{_partyGate.Release();}
    }
    private static uint InvitationDecision(byte[] body)
    {
        if(body.Length==7)return BitConverter.ToUInt32(body,3);
        ushort reason=BitConverter.ToUInt16(body,7);
        return reason==0 ? 1u : reason;
    }

    private async Task HandlePartyCreateAsync(Stream stream,GameSession s,byte[] body)
    {
        // DIAG blade-song-party: 限制中的活动角色不能建队（含特殊频道建队路径）。
        if(BladeSongRestricted(s)){_log.Write($"DIAG blade-song-party-rejected create char={s.Selected.Id}");await SendAsync(stream,s,1,12,Packets.Fail(20),"blade-song-party-create-rejected");return;}
        if(await HandleOculusCreateAsync(stream,s,body))return;
        // Native preset ordinary party; never reinterpret an untrusted U32 as a join permission.
        await _partyGate.WaitAsync();try{
        bool valid=CurrentPlayer(s)&&s.Phase=="Town"&&s.PartyId==0&&body.Length==15&&body[0]<=1&&body[1]==1&&body[2]==4;
        if(valid)for(int i=3;i<14;i++)if(body[i]!=0)valid=false;
        if(!valid||body[14]>7){await SendAsync(stream,s,1,12,Packets.Fail(20),"party-create-rejected");return;}
        s.PartyId=_parties.Join(0,s.Account,(uint)s.Selected.Id).PartyId;_parties.SetCapacity(s.PartyId,body[2]);_log.Write($"DIAG party-capacity char={s.Selected?.Id} party={s.PartyId} capacity={body[2]}");
        await SendAsync(stream,s,1,12,new byte[]{1},"party-created12");await SendAsync(stream,s,0,9,NativePartyInfo(s),"party-created9");
        }finally{_partyGate.Release();}
    }
    private async Task HandlePartyLeaveAsync(Stream stream,GameSession s,byte[] body)
    {
        if(body.Length!=4||!CurrentPlayer(s))
        {
            await SendAsync(stream,s,1,13,Packets.Fail(20),"party-leave-rejected13");
            return;
        }
        // C13 always removes the authenticated sender only; never use its raw word as a target UID.
        _log.Write($"DIAG party-self-leave char={s.Selected.Id} raw={BitConverter.ToUInt32(body,0)} party={s.PartyId}");
        await _partyGate.WaitAsync();
        try
        {
            uint oldParty=s.PartyId;
            // 02A649E6 先退团，02A64A61 紧接着退队。前一步若已清队，不能再发编号 0 的移除通知。
            if (oldParty==0)
            {
                await SendAsync(stream,s,1,13,Packets.Ack(),"party-already-left13");
                return;
            }
            // 若退团被拒，第二个命令不能拆掉结算仍需的攻坚小队。
            if (s.SpecialRunKind is 8 or 9 or 10 or 12 ||
                IsModernRaidChannel(s) && s.Anton?.State==AntonState.Fighting)
            {
                await SendAsync(stream,s,1,13,Packets.Fail(20),"raid-still-active13");
                return;
            }
            var remaining=_parties.Leave(oldParty,s.Account);
            s.PartyId=0;
            await SendAsync(stream,s,1,13,Packets.Ack(),"party-leave13");
            await SendAsync(stream,s,0,9,NativePartyRemoval(s,oldParty),"party-removed9");
            foreach(var m in remaining)
                if(_online.TryGetValue((int)m.Item2,out var member))
                    await SendToSessionAsync(member,0,9,NativePartyInfo(member),"party-remaining9");
        }
        finally{_partyGate.Release();}
    }
    private async Task ClearPartyOnDisconnectAsync(GameSession s)
    {
        await _partyGate.WaitAsync();try{SaveWeeklyRetry(s);foreach(var key in _invitations.Where(x=>x.Value.From==s||x.Value.To==s).Select(x=>x.Key).ToArray())_invitations.Remove(key);uint previous=s.PartyId;var left=_parties.Leave(previous,s.Account??"");s.PartyId=0;await RefreshSpecialConnectionsAsync(previous);foreach(var m in left)if(_online.TryGetValue((int)m.Item2,out var member))await SendToSessionAsync(member,0,9,NativePartyInfo(member),"party-disconnect9");}finally{_partyGate.Release();}
    }
    private byte[] NativePartyRemoval(GameSession s,uint partyId)
    {var channel=ChannelOp1For(s);var b=new List<byte>();Wire.PutU16(b,1);Wire.PutU16(b,9999);Wire.PutU16(b,(ushort)partyId);b.Add(channel[7]);b.Add(channel[9]);b.Add(0);b.Add(3);b.Add(0);return b.ToArray();}
    private byte[] NativePartyInfo(GameSession s, bool refresh = false)
    {
        var channel=ChannelOp1For(s);var b=new List<byte>();Wire.PutU16(b,1);Wire.PutU16(b,s.PartyId==0?(ushort)9999:(ushort)s.PartyId);Wire.PutU16(b,(ushort)s.PartyId);b.Add(channel[7]);b.Add(channel[9]);b.Add(0);b.Add(s.PartyId==0?(byte)3:refresh?(byte)1:(byte)0);b.Add(0);
        if(s.PartyId==0)return b.ToArray();
        // This client reads wire[14] as party+5C (capacity / free-slot check).
        // wire[13] and the roster-tail repeat hold the minimum member count.
        byte capacity=(byte)Math.Clamp(_parties.Capacity(s.PartyId),1,4);
        var members=_parties.Members(s.PartyId);
        byte kind=SpecialPartyKind(s);
        // Black Purgatory (kind 11) start dialog (DNF.exe 0x0087A43D) hard-requires
        // currentMembers >= party+0x5C (wire[14]). Keep wire[14]=capacity in area 1
        // so leaders can recruit up to 4 members, and shrink wire[14] to members.Count
        // in area 2 (歌兰蒂斯 start room) when the actual roster is ready.
        byte clientMax=(kind==11&&s.Town==85&&s.Area==2&&s.SpecialPartyMode==0&&members.Count is >=1 and <=4)?(byte)members.Count:capacity;
        byte minimum=(byte)(kind is not (0 or 5 or 6 or 7 or 11) && s.SpecialPartyMode is not (2 or 5 or 6)
            ? Math.Min(2,(int)capacity) : 1);
        // Same-channel native3068570: detail0/titleStyle1, no title string.
        b.Add(0);b.Add(1);b.Add(minimum);b.Add(clientMax);Wire.PutU32(b,0);b.Add(0);Wire.PutU16(b,0);b.Add(0);b.Add(0);Wire.PutU16(b,0);b.AddRange(new byte[4]);Wire.PutU32(b,0);b.AddRange(new byte[5]);
        int rosterStart=-1;
        if(!refresh){
            b.Add((byte)members.Count);int slot=0;
            foreach(var m in members){b.Add((byte)slot++);Wire.PutU16(b,(ushort)m.Item2);b.AddRange(new byte[6]);Wire.PutU32(b,0);}
            // Current-client roster tail (11B): 0, minimum,
            // leaderSlot=0, Z(5), kind@+8, mode@+9..10. The old tail (U32(0)+0) sat where S100 puts
            // U32(count)+fatigue rows, so the client read no fatigue and no Fiend War counts.
            rosterStart=b.Count;
            b.Add(0);b.Add(minimum);b.AddRange(new byte[9]);
        }
        // Fatigue rows: U32(count) then U16(used)+U16(max) per member (used = limit - remaining).
        // ContentKind: 5 = Fiend War (U32 daily + U32 weekly per member), 14 = Exile (U16/U16/U32/U32).
        var now=DateTimeOffset.UtcNow;
        var statuses=new List<(ushort Used,ushort Max,int Daily,int Weekly)>();
        foreach(var m in members){
            CharRow row=null;
            if(_online.TryGetValue((int)m.Item2,out var ms)&&ms.Selected!=null)row=ms.Selected;
            else row=_store.FindCharacter((int)m.Item2);
            int limit=156,remaining=156,daily=0,weekly=0;
            if(row!=null){
                limit=Math.Clamp(CharStore.GetFatigueLimit(row),1,ushort.MaxValue);
                remaining=Math.Clamp(CharStore.GetFatigue(row),0,limit);
                var c=CharStore.GetDungeonCounts(row,now);
                if(kind==5){daily=c.FiendDaily;weekly=c.FiendWeekly;}
                else if(kind==7 && !GmPanelRates.UnlimitedEntries){daily=c.ExileDaily;weekly=c.ExileWeekly;}
            }
            statuses.Add(((ushort)(limit-remaining),(ushort)limit,daily,weekly));
        }
        Wire.PutU32(b,(uint)members.Count);
        foreach(var st in statuses){Wire.PutU16(b,st.Used);Wire.PutU16(b,st.Max);}
        byte contentKind=kind==5?(byte)5:kind==7?(byte)14:(byte)0;
        b.Add(contentKind);
        if(kind==5){
            Wire.PutU32(b,(uint)members.Count);
            foreach(var st in statuses){Wire.PutU16(b,st.Used);Wire.PutU16(b,st.Max);Wire.PutU32(b,(uint)Math.Max(0,st.Daily));Wire.PutU32(b,(uint)Math.Max(0,st.Weekly));}
        }else if(kind==7){
            Wire.PutU32(b,(uint)members.Count);
            foreach(var st in statuses){Wire.PutU16(b,st.Used);Wire.PutU16(b,st.Max);Wire.PutU32(b,(uint)Math.Max(0,st.Daily));Wire.PutU32(b,(uint)Math.Max(0,st.Weekly));}
        }
        var packet=b.ToArray();
        // Client 0x03A8C3E0 checks word [party+0x92] in {5=Evildom, 6=Oculus, 7=Exile, 8=BlackCrow}.
        // FreshRoot uses internal SpecialPartyKind=11 for BlackCrow, so map 11 -> 8 on the wire.
        byte wireKind=kind==11?(byte)8:kind;
        if(wireKind!=0){packet[23]=wireKind;BitConverter.GetBytes(s.SpecialPartyMode).CopyTo(packet,24);if(rosterStart>=0){packet[rosterStart+8]=wireKind;BitConverter.GetBytes(s.SpecialPartyMode).CopyTo(packet,rosterStart+9);}}
        _log.Write($"DIAG party-op9 char={s.Selected?.Id} party={s.PartyId} refresh={(refresh?1:0)} capacity={capacity} clientMaxMembers={packet[14]} minMembers={minimum} members={members.Count} kind={kind} wireKind={wireKind} contentKind={contentKind}");
        return packet;
    }
}
