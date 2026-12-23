#nullable enable
using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;

namespace FreshRoot;

public sealed partial class GameServer
{
    // Admission is already committed for the whole roster. A lost sender or
    // recipient cannot interrupt the remaining members' scene publication.
    private async Task SpecialConnectionStepAsync(GameSession player,Func<Task> operation)
    {
        if(player.TransportFailed || player.Stream==null)return;
        var previousOwner=_nativeCommandSession.Value;_nativeCommandSession.Value=player;
        try{await operation();}
        catch(Exception error)when(error is IOException or ObjectDisposedException && player.TransportFailed)
        {_log.Write($"special-peer-output-retired char={player.Selected?.Id} type={error.GetType().Name}");}
        finally{_nativeCommandSession.Value=previousOwner;}
    }

    // Call only while holding the party gate, after admission or a real leave.
    // Invitations still reject an active run; this only shrinks its paid roster.
    private async Task RefreshSpecialConnectionsAsync(uint partyId)
    {
        if(partyId==0)return;
        var before=_parties.Members(partyId);
        if(before.Count==1 && _online.TryGetValue((int)before[0].Item2,out var solo) && solo.SpecialRunStartedMembers==1)
            return; // The normal read-loop close must retain the solo retry receipt.
        bool changed=false;
        foreach(var member in before)
        {
            if(_online.TryGetValue((int)member.Item2,out var player) && CurrentPlayer(player) &&
                player.Account==member.Item1 && player.PartyId==partyId && player.Stream!=null)continue;
            _parties.Leave(partyId,member.Item1);changed=true;
            if(player!=null && player.PartyId==partyId)player.PartyId=0;
        }
        var remaining=_parties.Members(partyId);
        var connected=remaining.Select(member=>_online.TryGetValue((int)member.Item2,out var player)?player:null)
            .Where(player=>player!=null && player.PartyId==partyId && CurrentPlayer(player)).ToArray();
        var live=connected.Where(player=>player!.SpecialRunPartyId==partyId && player.SpecialRunKind!=0).ToArray();
        foreach(var player in live)
        {
            int count=live.Count(other=>other!.SpecialRunKind==player!.SpecialRunKind);
            if(player!.SpecialRunMembers!=count){player.SpecialRunMembers=count;changed=true;}
        }
        if(!changed)return;
        foreach(var player in connected)
        {
            await SendToSessionAsync(player!,0,9,NativePartyInfo(player!,refresh:true),"special-connected-roster9");
            await SpecialConnectionStepAsync(player!,()=>SendPartyHostAsync(player!,remaining));
        }
        _log.Write($"special-connected-roster party={partyId} paidMembers={live.FirstOrDefault()?.SpecialRunStartedMembers} remaining={remaining.Count}");
    }
}
