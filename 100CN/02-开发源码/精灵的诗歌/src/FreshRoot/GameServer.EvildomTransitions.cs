using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
namespace FreshRoot;
public sealed partial class GameServer {
 private static bool EvildomPartyCleared(GameSession s,GameSession[] party)=>
  party.Length>0&&party.Length==s.SpecialRunMembers&&s.Evildom!=null&&s.Evildom.Cleared.Contains(s.DungeonId)&&
  party.All(p=>p.Phase=="Dungeon"&&p.DungeonId==s.DungeonId&&p.SettlementStarted&&ReferenceEquals(p.Evildom,s.Evildom));
 private async Task<bool> FinishEvildomRewardsAsync(GameSession[] party) =>
  await SettleEvildomRewardsAsync(party) == null;
 // SpecialMembers supplies the same ordered roster as the dungeon's eight player slots.
 // Return the first blocked member's index. A successful settlement has no blocked slot.
 private async Task<byte?> SettleEvildomRewardsAsync(GameSession[] party){
  for(int index=0;index<party.Length;index++){
   var p=party[index];
   if(p.TransportFailed)continue;
   if(!p.SettlementPublished)await SpecialDispatchAsync(p,"evildom-transition",46,Array.Empty<byte>());
   if(p.TransportFailed)continue;
   if (CharStore.UsesSavedRaidCard(p) && !p.SettlementPublished) return (byte)index;
   if (!p.FreeCardClaimed) {
    p.CardLayoutReady=true;
    bool claimed=false;
    await SpecialConnectionStepAsync(p,async()=>{claimed=await ClaimFreeCardAsync(p.Stream,p,"evildom-transition");});
    if(p.TransportFailed)continue;
    if (!claimed) {
     // A full tab may delay the delivery, never erase or re-roll the card.
     // The normal town transfer is safe only after the exact card was saved.
     if (CharStore.UsesSavedRaidCard(p) && CurrentPlayer(p) &&
         CharStore.RaidCardSaved(p.Selected,p.DungeonEnteredAt)) continue;
     return (byte)index;
    }
    await SpecialConnectionStepAsync(p,()=>SendCardOwnersAsync(p.Stream,p));
    _log.Write($"DIAG evildom-transition-71 char={p.Selected.Id} slot={CardMemberSlot(p)} card={p.FreeCardIndex} item={p.CardEquipment} reason=evildom-transition-71");
   }
  }return null;
 }
 // All callers hold the party gate; use internal dispatch to avoid routing the same action twice.
 private async Task ReturnEvildomPartyAsync(GameSession[] party,string remote){
  bool complete=party[0].Evildom?.Completed==true;
  foreach(var p in party)await SpecialConnectionStepAsync(p,async()=>{
   p.PreDungeonTown=67;p.PreDungeonArea=2;p.PreDungeonX=468;p.PreDungeonY=208;p.PreDungeonDir=5;
   p.KnownTownActors.Clear();await SpecialDispatchAsync(p,remote,42,Array.Empty<byte>());
   p.DungeonId=0;p.MapId=0;p.AutoCardDue=default;p.PlayerDead=false;p.SettlementStarted=p.SettlementPublished=false;
   await SendSpecialRunningAsync(p.Stream,p);
  });
  if(complete)foreach(var p in party){p.SpecialRunPartyId=0;p.SpecialRunKind=0;p.SpecialRunMembers=0;p.Evildom=null;p.Oculus=null;}
 }
 private async Task<bool> SelectEvildomSectorAsync(Stream stream,GameSession s,string remote,byte[] body){
  await _partyGate.WaitAsync();try{
   var party=SpecialMembers(s);
   bool valid=body.Length==4&&party.Length==s.SpecialRunMembers&&party.Length>0&&party[0]==s&&
    s.Evildom?.CanEnter(BitConverter.ToUInt32(body,0),DateTimeOffset.UtcNow)==true;
   bool cleared=valid&&EvildomPartyCleared(s,party);
   valid=valid&&(party.All(p=>p.Phase=="Town")||cleared);
   if(!valid){await SendAsync(stream,s,1,15,Packets.Fail(20),"evildom-selector-denied15");return true;}
   if(cleared){
    byte? blocked=await SettleEvildomRewardsAsync(party);
    if(blocked.HasValue){
     // C15 error 22 reads the zero-based member slot before showing the failure.
     await SendAsync(stream,s,1,15,new byte[]{0,22,0,blocked.Value},"evildom-selector-reward-full");
     return true;
    }
    await ReturnEvildomPartyAsync(party,remote);
   }
   await SpecialConnectionStepAsync(s,()=>SendAsync(stream,s,1,15,new byte[]{1,1,0},"evildom-selector15"));
   foreach(var p in party)await SpecialConnectionStepAsync(p,async()=>{await SendAsync(p.Stream,p,0,27,new byte[47],"evildom-selector27");await SendSpecialRunningAsync(p.Stream,p);});
   return true;
  }finally{try{await RefreshSpecialConnectionsAsync(s.PartyId);}finally{_partyGate.Release();}}
 }
 private async Task<bool> ChooseEvildomClearAsync(Stream stream,GameSession s,string remote,byte[] body){
  await _partyGate.WaitAsync();try{
   var party=SpecialMembers(s);
   bool shape=body.Length is 2 or 3&&body[0] is 1 or 2&&body[1] is 1 or 2&&(body[0]!=2||body.Length==3&&body[2]==1);
   if(!shape||party.Length==0||party[0]!=s||!EvildomPartyCleared(s,party)){
    await SendAsync(stream,s,1,72,new byte[]{0,20,0,body.Length>1?body[1]:(byte)0},"evildom-choice-denied72");return true;
   }
   if(body[0]==2){await SendAsync(stream,s,1,72,new byte[]{1,2,body[1]},"evildom-choice-preview72");return true;}
   if(!await FinishEvildomRewardsAsync(party)){await SendAsync(stream,s,1,72,new byte[]{0,22,0,body[1]},"evildom-choice-reward-full72");return true;}
   foreach(var p in party)await SpecialConnectionStepAsync(p,()=>SendAsync(p.Stream,p,1,72,new byte[]{1,1,body[1]},"evildom-party-choice72"));
   await ReturnEvildomPartyAsync(party,remote);
   if(body[1]==1&&s.Evildom!=null)foreach(var p in party)await SpecialConnectionStepAsync(p,()=>SendAsync(p.Stream,p,0,27,new byte[47],"evildom-next-selector27"));
   _log.Write($"DIAG evildom-party-choice party={s.PartyId} choice={body[1]} members={party.Length}");return true;
  }finally{try{await RefreshSpecialConnectionsAsync(s.PartyId);}finally{_partyGate.Release();}}
 }
}
