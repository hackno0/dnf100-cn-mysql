using System;using System.IO;using System.Linq;using System.Collections.Generic;using System.Threading.Tasks;
namespace FreshRoot;
public sealed partial class GameServer {
 // One player may lead an ordinary party. Guide and solo stay single-member only.
 public static bool IsSpecialPartySizeAllowed(byte kind,ushort mode,int count){
  if(count is <1 or >4 || kind is not (5 or 6))return false;
  if(mode is 2 or 6)return count==1;
  return kind==6 ? mode is 0 or 3 : mode is 0 or 1;
 }
 private readonly System.Threading.AsyncLocal<GameSession> _specialDispatch=new();
 private async Task StartSpecialDungeonAsync(Stream stream,GameSession s,string remote,ushort op,byte[] body){
  await _partyGate.WaitAsync();try{
  byte kind=SpecialPartyKind(s);
  bool alone=s.PartyId==0;
  ushort selectedMode=alone ? (ushort)(kind==6 && s.Area==4 ? 3 : 6) : s.SpecialPartyMode;
  uint entry=SpecialDungeons.Entry(kind,selectedMode);
  GameSession[] party=alone ? [s] : SpecialMembers(s);
  bool leader=party.Length>0&&party[0]==s;
  bool waiting=party.All(p=>p.Phase=="Town"&&p.Town==s.Town&&p.Area==s.Area)&&(kind==6?s.Town==81&&s.Area==(selectedMode==3?4u:2u):s.Town==67&&s.Area==2);
  bool mode=IsSpecialPartySizeAllowed(kind,selectedMode,party.Length);
  if(body.Length!=0||kind!=(op==1736?6:5)||!leader||entry==0||SpecialDungeons.Find(entry)==null){await SendAsync(stream,s,1,op,Packets.Fail(20),"special-start-invalid");return;}
  if(!alone && party.All(p=>p.SpecialRunPartyId==s.PartyId&&p.SpecialRunKind==kind)){await SendAsync(stream,s,1,op,new byte[]{1},"special-start-replay");return;}
  if(!waiting||!mode){await SendAsync(stream,s,1,op,Packets.Fail(20),"special-start-members-not-ready");return;}
  // All four dungeons specify level 100. Mode 3 also needs quest 6229,
  // checked for each character inside the group payment.
  if(party.Any(p=>p.SpecialRunPartyId!=0 || p.SpecialRunKind!=0 || !CurrentPlayer(p))){
   await SendAsync(stream,s,1,op,Packets.Fail(20),"special-start-active");return;
  }
  if(kind==6&&party.Any(p=>p.Selected==null||p.Selected.Level<100)){await SendAsync(stream,s,1,op,Packets.Fail(20),"special-start-level");_log.Write($"DIAG special-start-level party={s.PartyId} mode={s.SpecialPartyMode} levels=[{string.Join(",",party.Select(p=>p.Selected?.Level))}]");return;}
  var started=DateTimeOffset.UtcNow;
  var eventBefore=party.Select(p=>p.Selected).ToArray();
  var rows=_store.StartSpecialParty(eventBefore,kind,selectedMode,started);
  if(rows==null){await SendAsync(stream,s,1,op,Packets.Fail(22),"special-start-no-entry");_log.Write($"DIAG special-start-no-entry party={s.PartyId} kind={kind} mode={selectedMode} members={party.Length}");return;}
  // Only bind the one-member party after the native entry transaction succeeded.
  if(alone){
   s.SpecialPartyMode=selectedMode;
   s.PartyId=_parties.Join(0,s.Account,(uint)s.Selected.Id).PartyId;
   _parties.SetCapacity(s.PartyId,1);
  }
  var evildom=kind==5?new EvildomRun(s.SpecialPartyMode,started):null;
  var oculus=kind==6?new OculusRun(s.SpecialPartyMode,started):null;
  for(int i=0;i<party.Length;i++){party[i].Evildom=evildom;party[i].EvildomRewards=[];party[i].Oculus=oculus;party[i].OculusMovieDone=false;party[i].OculusNotifyState=-1;party[i].OculusRewards=Array.Empty<(uint,uint)>();ApplyTicketRow(party[i],rows[i]);party[i].SpecialRunPartyId=s.PartyId;party[i].SpecialRunKind=kind;party[i].SpecialRunInitialMembers=party[i].SpecialRunMembers=party.Length;party[i].SpecialPartyMode=s.SpecialPartyMode;}
  int fatigueCost=GmPanelRates.Cost(CharStore.SpecialFatigueCost(kind,s.SpecialPartyMode));
  _log.Write($"DIAG special-start-accepted party={s.PartyId} kind={kind} mode={s.SpecialPartyMode} members={party.Length} fatigue={fatigueCost} coinLimit={oculus?.CoinLimit} expires={(oculus?.ExpiresAt?.ToString("o")??"none")}");
  for(int i=0;i<party.Length;i++){int member=i;await SpecialConnectionStepAsync(party[i],()=>EventFatigueAsync(party[member].Stream,party[member],eventBefore[member],started));}
  await SpecialConnectionStepAsync(s,()=>SendAsync(stream,s,1,op,new byte[]{1},"special-start-accepted"));
  if(alone)await SpecialConnectionStepAsync(s,()=>SendAsync(stream,s,0,9,NativePartyInfo(s),"special-solo-roster9"));
  if(kind==6)
  {
   // Oculus checks the leader's effect 115 when the map is first built.
   // All viewers must receive the party list before the first N1770.
   await SpecialConnectionStepAsync(s,()=>LoadElfRingAsync(s));
   foreach(var p in party) await SpecialConnectionStepAsync(p,()=>PublishTeamBuffsAsync(p.Stream,p,waiting:true));
  }
  foreach(var p in party)await SpecialConnectionStepAsync(p,async()=>{await SendSpecialRunningAsync(p.Stream,p);await SendDungeonCountsAsync(p.Stream,p);await SendToSessionAsync(p,0,9,NativePartyInfo(p,refresh:true),"special-start-counts9");});
  // Evildom begins in the waiting town with its operation map. Only the
  // player's subsequent C16 selection may enter a sector; unsolicited dungeon
  // scene packets here black out the waiting-room background.
  if(kind==6){var select=new byte[25];BitConverter.GetBytes(entry).CopyTo(select,0);select[4]=4; // All four current-PVF Oculus entries designate difficulty4.
   foreach(var p in party)await SpecialConnectionStepAsync(p,async()=>{await SendAsync(p.Stream,p,0,27,new byte[47],"special-start-selector27");await SpecialDispatchAsync(p,remote,16,select);});
  }
  }finally{try{if(s.SpecialRunKind!=0)await RefreshSpecialConnectionsAsync(s.SpecialRunPartyId);}finally{_partyGate.Release();}}
 }
 private GameSession[] SpecialMembers(GameSession s){
  var members=_parties.Members(s.PartyId);var sessions=new List<GameSession>();
  foreach(var m in members){if(!_online.TryGetValue((int)m.Item2,out var p)||!CurrentPlayer(p)||p.Account!=m.Item1||p.PartyId!=s.PartyId||p.GamePort!=s.GamePort||p.Stream==null)return Array.Empty<GameSession>();sessions.Add(p);}return sessions.ToArray();
 }
 private async Task SpecialDispatchAsync(GameSession p,string remote,ushort op,byte[] body){var previous=_specialDispatch.Value;_specialDispatch.Value=p;try{await SpecialConnectionStepAsync(p,()=>DispatchAsync(p.Stream,p,remote,op,body));}finally{_specialDispatch.Value=previous;}}
 private async Task<bool> RouteSpecialPartyAsync(Stream stream,GameSession s,string remote,ushort op,byte[] body){
  if (_specialDispatch.Value!=s && op==39 && s.SpecialRunKind==9 && s.Prey is {SoloPrey:true} sky &&
      await ReturnFromIsysAsync(s,sky,DateTimeOffset.UtcNow)) return true;
  if (_specialDispatch.Value!=s && op==39 && s.SpecialRunKind==8 && await BlockDeathlessOzmaAsync(s,body))
   return true;
  if (_specialDispatch.Value!=s && op is 39 or 1715 && s.SpecialRunKind==10 && s.Sirocco is {SoloDoors:true}) {
   await CheckSiroccoSupportAsync(s,DateTimeOffset.UtcNow);
   if (op==39 && s.Phase=="Town") return true;
  }
  if (_specialDispatch.Value!=s && op==1546 && s.SpecialRunKind==12)
   return await SoloPlanetReportAsync(s,body);
  if (_specialDispatch.Value!=s && op==39 && s.SpecialRunKind is 10 or 12 && WaitForSoloBossScript(s,body)) return true;
  if(_specialDispatch.Value!=s&&s.SpecialRunKind==6&&s.Oculus?.Completed==true&&op is 42 or 72 or 1735)return await FinishOculusPartyAsync(stream,s,remote,op,body);

  if(_specialDispatch.Value!=s&&s.SpecialRunKind==5&&s.SpecialRunPartyId!=0&&s.SpecialRunPartyId==s.PartyId){
   if(op==15)return await SelectEvildomSectorAsync(stream,s,remote,body);
   if(op==72&&s.Evildom?.Cleared.Contains(s.DungeonId)==true)return await ChooseEvildomClearAsync(stream,s,remote,body);
  }

  if(_specialDispatch.Value!=s&&op==1735){
   if(s.SpecialRunPartyId!=0&&s.SpecialRunPartyId==s.PartyId)return await AbandonSpecialPartyAsync(stream,s,remote,body,op);
   await SendAsync(stream,s,1,op,Packets.Fail(20),"special-abandon-inactive1735");return true;
  }
  if(_specialDispatch.Value!=s&&s.SpecialRunPartyId!=0&&s.SpecialRunPartyId==s.PartyId&&op==72&&((s.SpecialRunKind==7&&s.Exile!=null&&s.Exile.IsCleared(s.DungeonId))||(s.SpecialRunKind==11&&s.BlackCrow!=null&&s.SettlementStarted)||(s.SpecialRunKind==10&&s.Sirocco!=null&&s.SettlementStarted)||(s.SpecialRunKind==8&&s.Ozma!=null&&s.SettlementStarted)||(s.SpecialRunKind==9&&s.Prey!=null&&s.SettlementStarted)||(s.SpecialRunKind==12&&s.CosmoFiend!=null&&s.SettlementStarted))){
   if(body.Length>=2&&body[0]==2){await SendAsync(stream,s,1,72,new byte[]{1,2,body[1]},"special-cleared-preview72");return true;}
   // Do not send a success reply until all raid members have saved their stage.
   if (CharStore.UsesSavedRaidCard(s))
    return await RetreatSpecialPartyAsync(stream,s,remote,Array.Empty<byte>(),true,
        body.Length>1?body[1]:(byte)2);
   foreach(var member in SpecialMembers(s))await SpecialConnectionStepAsync(member,()=>SendAsync(member.Stream,member,1,72,new byte[]{1,1,body.Length>1?body[1]:(byte)2},"special-cleared-ack72"));
   return await RetreatSpecialPartyAsync(stream,s,remote,Array.Empty<byte>(),true);
  }
  if(_specialDispatch.Value!=s&&op==72&&s.SpecialRunPartyId!=0&&s.SpecialRunPartyId==s.PartyId&&!s.SettlementPublished)return await RetreatSpecialPartyAsync(stream,s,remote,body);
  if(_specialDispatch.Value!=s&&s.SpecialRunPartyId!=0&&s.SpecialRunPartyId==s.PartyId&&op==42){
   if(s.SpecialRunKind==5&&s.Evildom!=null&&s.Evildom.Cleared.Contains(s.DungeonId))return await RetreatSpecialPartyAsync(stream,s,remote,body,true);
   if(s.SpecialRunKind==7&&s.Exile!=null&&s.Exile.IsCleared(s.DungeonId))return await RetreatSpecialPartyAsync(stream,s,remote,body,true);
   if(s.SpecialRunKind==11&&s.BlackCrow!=null&&s.SettlementStarted)return await RetreatSpecialPartyAsync(stream,s,remote,body,true);
   if(s.SpecialRunKind==10&&s.Sirocco!=null&&s.SettlementStarted)return await RetreatSpecialPartyAsync(stream,s,remote,body,true);
   if(s.SpecialRunKind==8&&s.Ozma!=null&&s.SettlementStarted)return await RetreatSpecialPartyAsync(stream,s,remote,body,true);
   if(s.SpecialRunKind==9&&s.Prey!=null&&s.SettlementStarted)return await RetreatSpecialPartyAsync(stream,s,remote,body,true);
   if(s.SpecialRunKind==12&&s.CosmoFiend!=null&&s.SettlementStarted)return await RetreatSpecialPartyAsync(stream,s,remote,body,true);
   return await AbandonSpecialPartyAsync(stream,s,remote,body);
  }
  // 讨伐限时取整队收到指令的同一刻。已完成的结算重发、回城与放弃仍可处理。
  if (_specialDispatch.Value!=s && s.SpecialRunKind==11 && op is 16 or 39 or 45 &&
      (s.BlackCrow==null || !s.BlackCrow.InTime(DateTimeOffset.UtcNow))) {
   if(op!=39) await SendAsync(stream,s,1,op,Packets.Fail(20),"blackcrow-expired");
   return true;
  }
  // 队长也可以由 op16 直接入场。下面守卫要求已有 run
  // (SpecialRunPartyId!=0), 所以 2 人以上队伍的新入场必须在这里先建 run +
  // 全队扣费, 再放行到守卫后的 fan-out. 单人 (1 人) 不在这里建, 由 case 16 处理.
  if(_specialDispatch.Value!=s&&op==16&&s.SpecialRunPartyId==0&&body.Length>=5&&
     BlackCrowRun.IsBlackCrowDungeon(BitConverter.ToUInt32(body,0))&&
     (SpecialPartyKind(s)==11 || BlackCrowRun.IsDailyDungeon(BitConverter.ToUInt32(body,0)))){
   await _partyGate.WaitAsync();try{var party0=SpecialMembers(s);
    int expected=_parties.Members(s.PartyId).Count;
    uint selected=BitConverter.ToUInt32(body,0);
    if(expected>1)
    {
     bool source=body[4]<=4 && party0.Length==expected && (!BlackCrowRun.IsDailyDungeon(selected) || party0.All(member=>
       member.Phase=="Town" && (StoryEntry.ForSelection(member.Selected,selected)??StoryEntry.Linked(selected)) is {} door &&
       StoryEntry.Check(member,door,expected,body[4])==null));
     if(!source || !await TryStartBlackCrowEntryAsync(stream,s,selected,party0,body[4]))
     {await SendAsync(stream,s,1,op,Packets.Fail(20),"special-party-blackcrow-entry-denied");return true;}
     foreach(var member in party0)await SpecialConnectionStepAsync(member,async()=>{await SendAsync(member.Stream,member,0,27,new byte[47],"special-party-selector27");await SpecialDispatchAsync(member,remote,op,body);});
     return true;
    }
   }finally{try{if(s.SpecialRunKind!=0)await RefreshSpecialConnectionsAsync(s.SpecialRunPartyId);}finally{_partyGate.Release();}}
  }
  if(_specialDispatch.Value==s||s.SpecialRunPartyId==0||s.SpecialRunPartyId!=s.PartyId||op is not (16 or 45 or 39))return false;
  await _partyGate.WaitAsync();try{var party=SpecialMembers(s);if(party.Length==1&&s.SpecialRunMembers==1)return false;if(party.Length!=s.SpecialRunMembers||party.Length<2){if(op!=39)await SendAsync(stream,s,1,op,Packets.Fail(20),"special-party-member-missing");return true;}
   if(IsIndependentThrone(s)&&op is 45 or 39){await RouteThroneCommandAsync(s,party,remote,op,body);return true;}
   bool valid=party.All(p=>p.SpecialRunPartyId==s.PartyId&&p.SpecialRunKind==s.SpecialRunKind);
   if(s.SpecialRunKind==11 && party.Any(p=>!ReferenceEquals(p.BlackCrow,s.BlackCrow) ||
        !CharStore.CrowPaid(p.Selected,s.BlackCrow,open:true))){
    if(op!=39)await SendAsync(stream,s,1,op,Packets.Fail(20),"blackcrow-roster-changed");
    return true;
   }
   if(op==16){
    valid=valid&&party[0]==s&&body.Length>=5&&body[4]<=4&&SpecialDungeons.Allows(s.SpecialRunKind,s.SpecialPartyMode,BitConverter.ToUInt32(body,0))&&(s.SpecialRunKind!=5||s.Evildom?.CanEnter(BitConverter.ToUInt32(body,0),DateTimeOffset.UtcNow)==true)&&(s.SpecialRunKind!=8||s.Ozma?.CanEnter(BitConverter.ToUInt32(body,0),DateTimeOffset.UtcNow)==true)&&(s.SpecialRunKind!=9||s.Prey?.CanEnter(BitConverter.ToUInt32(body,0),DateTimeOffset.UtcNow)==true)&&(s.SpecialRunKind!=10||s.Sirocco?.CanEnter(BitConverter.ToUInt32(body,0),DateTimeOffset.UtcNow)==true)&&(s.SpecialRunKind!=12||s.CosmoFiend?.CanEnter(BitConverter.ToUInt32(body,0),DateTimeOffset.UtcNow)==true)&&(s.SpecialRunKind!=7||s.Exile?.CanEnter(BitConverter.ToUInt32(body,0),DateTimeOffset.UtcNow)==true)&&(s.SpecialRunKind!=11||s.BlackCrow?.CanEnter(BitConverter.ToUInt32(body,0))==true);
    if(valid && s.SpecialRunKind==8 && s.Ozma is {} ozma)
     valid=party.All(p=>OzmaMember(p,ozma) && ozma.MayEnterThrone(BitConverter.ToUInt32(body,0),p.Selected.Id,DateTimeOffset.UtcNow));
    bool cleared=valid&&s.SpecialRunKind==5&&EvildomPartyCleared(s,party);
    valid=valid&&(party.All(p=>p.Phase=="Town")||cleared);
    if(valid&&cleared){if(!await FinishEvildomRewardsAsync(party)){await SendAsync(stream,s,1,op,Packets.Fail(22),"evildom-next-reward-full");return true;}await ReturnEvildomPartyAsync(party,remote);}
   }
   else valid=valid&&party.All(p=>p.Phase=="Dungeon"&&p.DungeonId==s.DungeonId&&p.MapId==s.MapId);
   if(op==45&&valid&&body.Length>=2&&SpecialRoomAt(s,body[0],body[1]).MapId==s.MapId){
    await SendAsync(stream,s,1,45,new byte[]{1},"special-party-follow-replay45");return true;
   }
   if(op==45){valid=valid&&party[0]==s&&body.Length>=2;if(valid){var target=SpecialRoomAt(s,body[0],body[1]);valid=target.Index>=0&&target.MapId!=s.MapId;}}
   if(valid&&op==45&&s.SpecialRunKind==11)valid=party.All(p=>ReferenceEquals(p.BlackCrow,s.BlackCrow)&&CanMoveBlackCrow(p,body[0],body[1]));
   if(valid&&op==45&&s.SpecialRunKind==12)valid=party.All(p=>CanMoveFiendWar(p,body[0],body[1]));
   if(valid&&op==45&&s.SpecialRunKind==9)valid=party.All(p=>CanMovePrey(p,body[0],body[1]));
   if(valid&&op==45&&s.SpecialRunKind==10&&SiroccoRandom.Applies(s.DungeonId))
    valid=party.All(p=>SiroccoRandom.Current(p)?.CanMove(p,body[0],body[1])==true&&RoomClearedFor(p));
   if(valid&&op==45&&s.SpecialRunKind==6&&s.Oculus!=null){var target=SpecialRoomAt(s,body[0],body[1]);valid=party.All(p=>ReferenceEquals(p.Oculus,s.Oculus)&&CanMoveOculus(p,target.MapId));if(valid&&s.Oculus.Floor(target.MapId)>s.Oculus.Floor(s.MapId)){s.Oculus.CurrentFloor=s.Oculus.Floor(target.MapId);foreach(var member in party.Where(p=>p.PlayerDead)){member.PlayerDead=false;foreach(var viewer in party)await SendAsync(viewer.Stream,viewer,0,32,PlayerLife32(member),"oculus-floor-free-revive32");}}}
   // Mode 3 (abyss) 15-minute limit: no entry / no room move once expired (official: over time = fail).
   if(valid&&(op is 16 or 45)&&s.SpecialRunKind==6&&(s.Oculus?.Expired(DateTimeOffset.UtcNow)==true||s.Oculus?.Completed==true)){valid=false;_log.Write($"DIAG oculus-time-expired party={s.PartyId} op={op} dungeon={s.DungeonId} map={s.MapId}");}
   // DIAG fix-evildom-room-sync: non-leader follow. A member who walks through
   // the door after the leader already moved gets Fail(20) (leader-only), and the
   // client may move locally anyway, desyncing MapId and leaving the party in
   // different rooms / invisible to each other. If the leader is already in the
   // target room, let this member follow them there instead of denying.
   if(op==45&&!valid&&body.Length>=2&&party.Length>0&&party[0]!=s&&party[0].Phase=="Dungeon"&&party[0].DungeonId==s.DungeonId){var followTarget=SpecialRoomAt(s,body[0],body[1]);if(followTarget.Index>=0&&followTarget.MapId!=s.MapId&&followTarget.MapId==party[0].MapId){_log.Write($"DIAG special-party-follow45 char={s.Selected?.Id} from={s.MapId} target={followTarget.MapId} leader={party[0].Selected?.Id}");await SpecialDispatchAsync(s,remote,op,body);return true;}}
   if(!valid){if(op==45&&s.Oculus!=null&&body.Length>=2){var target=SpecialRoomAt(s,body[0],body[1]);s.Oculus.Cells.TryGetValue(s.MapId,out var cell);_log.Write($"DIAG oculus-move-denied char={s.Selected?.Id} source={s.MapId} target={target.MapId} grid={body[0]},{body[1]} kind={cell?.Kind} roomCleared={RoomClearedFor(s)} soryunCleared={s.Oculus.Cells.Values.Any(c=>c.Kind==4&&c.Cleared)} partyMaps={string.Join(",",party.Select(p=>p.MapId))}");}if(op!=39)await SendAsync(stream,s,1,op,Packets.Fail(20),"special-party-transition-denied");return true;}
   if(op==16)foreach(var p in party)await SpecialConnectionStepAsync(p,()=>SendAsync(p.Stream,p,0,27,new byte[47],"special-party-selector27"));
   foreach(var p in party)await SpecialDispatchAsync(p,remote,op,body);
   return true;
  }finally{try{await RefreshSpecialConnectionsAsync(s.SpecialRunPartyId);}finally{_partyGate.Release();}}
 }
 private static void LeaveClassicRaidMap(GameSession p){
  if(p.Selected==null)return;
  if(p.SpecialRunKind==9)p.Prey?.Leave((uint)p.Selected.Id);
  if(p.SpecialRunKind==12) {
   p.CosmoFiend?.Leave((uint)p.Selected.Id);
   p.CosmoFiend?.EndPlanetVisit();
  }
  if(p.SpecialRunKind==10)p.Sirocco?.EndSoloVisit();
  if(p.SpecialRunKind==8)p.Ozma?.EndSoloVisit();
 }
 private async Task<bool> RetreatSpecialPartyAsync(Stream stream,GameSession s,string remote,byte[] body,bool clearedReturn=false,byte? raidChoice=null){
  await _partyGate.WaitAsync();try{
   var party=SpecialMembers(s);
   bool shape=clearedReturn?body.Length==0&&party.Length>0&&party[0]==s:body.Length==3&&body[0] is 1 or 2&&body[1]==2&&body[2]==1;
   bool active=party.Length>0&&party.Length==s.SpecialRunMembers&&party.All(p=>p.SpecialRunPartyId==s.PartyId&&p.SpecialRunKind==s.SpecialRunKind&&(!p.SettlementStarted||clearedReturn));
   bool parked=active&&party.All(p=>p.Phase=="Town");
   bool ready=active&&party.All(p=>p.Phase=="Dungeon"&&p.DungeonId==s.DungeonId);
   if(!shape||(!parked&&!ready)){await SendAsync(stream,s,1,72,new byte[]{0,20,0,2},"special-retreat-denied72");return true;}
   if(!clearedReturn)await SpecialConnectionStepAsync(s,()=>SendAsync(stream,s,1,72,new byte[]{1,body[0],2},"special-retreat-ack72"));
   if((!clearedReturn&&body[0]==2)||parked)return true;
   if(clearedReturn&&s.SpecialRunKind==5){
    if(!await FinishEvildomRewardsAsync(party)){await SendAsync(stream,s,1,42,Packets.Fail(22),"evildom-return-reward-full42");return true;}
    await ReturnEvildomPartyAsync(party,remote);return true;
   }
   if(clearedReturn){
    if (!await FinishEvildomRewardsAsync(party)) {
     if (raidChoice is byte choice)
      await SendAsync(stream,s,1,72,new byte[]{0,22,0,choice},"raid-save-pending72");
     else await SendAsync(stream,s,1,42,Packets.Fail(22),"special-return-reward-full42");
     return true;
    }
    if (raidChoice is byte selected)
     foreach (var member in party)
      await SpecialConnectionStepAsync(member,()=>SendAsync(member.Stream,member,1,72,new byte[]{1,1,selected},"raid-cleared-ack72"));
   }
   bool clearRun=clearedReturn&&((s.SpecialRunKind==5&&s.Evildom?.Completed==true)||(s.SpecialRunKind==8&&s.Ozma?.Finished==true)||(s.SpecialRunKind==9&&s.Prey?.Finished==true)||(s.SpecialRunKind==10&&s.Sirocco?.Finished==true)||(s.SpecialRunKind==12&&s.CosmoFiend?.Finished==true)||(s.SpecialRunKind==7&&s.Exile?.Phase==ExileRun.PhaseCompleted)||(s.SpecialRunKind==11&&s.BlackCrow!=null));
   var auction=clearRun && party.Length==1 ? CollectLots(s) : null;
   if(!clearRun&&s.SpecialRunKind==11&&s.BlackCrow!=null&&s.MapId!=0){
    s.BlackCrow.LastMapId=s.MapId;
    foreach(var kv in s.KilledByMap)s.BlackCrow.SavedKills[kv.Key]=new HashSet<uint>(kv.Value);
   }
   foreach(var p in party)await SpecialConnectionStepAsync(p,async()=>{
    if(!clearedReturn && p.SpecialRunKind==10 && p.Sirocco is {SoloDoors:true} doors)
     await StopSiroccoSignalsAsync(p,doors,DateTimeOffset.UtcNow);
    if(p.SpecialRunKind==8 && p.Ozma is {SoloNormal:true} soloOzma && SoloRaidMember(p,soloOzma.Admission))
     await ClearSoloKhazanViewAsync(p);
    LeaveClassicRaidMap(p);
    if(p.SpecialRunKind==9 && p.Prey is {} bird){
     await PublishFlightAsync(p,force:true);
     if(bird.Failed)clearRun=true;
    }
    // Ozma (kind 8) / Prey (kind 9) / Sirocco Raid (kind 10) / Cosmo Fiend War (kind 12) keep the pre-entry town saved at op16.
    if(p.SpecialRunKind is not (8 or 9 or 10 or 12) &&
       !(p.SpecialRunKind==11 && BlackCrowRun.IsDailyDungeon(p.DungeonId))){p.PreDungeonTown=p.SpecialRunKind==6?81u:p.SpecialRunKind==7?93u:p.SpecialRunKind==11?85u:67u;p.PreDungeonArea=p.SpecialRunKind==6&&p.SpecialPartyMode==3?4u:p.SpecialRunKind==7?2u:p.SpecialRunKind==11?2u:2u;
    p.PreDungeonX=p.SpecialRunKind==6?530:p.SpecialRunKind==7?700:p.SpecialRunKind==11?500:468;p.PreDungeonY=p.SpecialRunKind==6?230:p.SpecialRunKind==7?260:p.SpecialRunKind==11?220:208;p.PreDungeonDir=5;}
    p.KnownTownActors.Clear();
    await SpecialDispatchAsync(p,remote,42,Array.Empty<byte>());
    if(p.SpecialRunKind==11&&p.PartyId!=0)await SendToSessionAsync(p,0,9,NativePartyInfo(p,refresh:true),"blackcrow-return-party9");
    p.DungeonId=0;p.MapId=0;p.AutoCardDue=default;p.PlayerDead=false;p.SettlementStarted=p.SettlementPublished=false;if(p.SpecialRunKind==7&&p.Exile!=null){p.Exile.ActiveDungeon=0;p.Exile.ActiveBattle=Guid.Empty;}
    if(!clearRun && p.SpecialRunKind==8)await CampSanityAsync(p,arriving:true);
    if(!clearRun)await SendSpecialRunningAsync(p.Stream,p);
    await SendDungeonCountsAsync(p.Stream,p);
   });
   if(clearRun)foreach(var p in party){bool wasBc=p.SpecialRunKind==11;p.SpecialRunPartyId=0;p.SpecialRunKind=0;p.SpecialRunMembers=0;p.Evildom=null;p.Oculus=null;p.Ozma=null;p.Prey=null;p.Sirocco=null;p.CosmoFiend=null;p.Exile=null;p.BlackCrow=null;if(wasBc)await SpecialConnectionStepAsync(p,()=>SendAsync(p.Stream,p,0,2002,BuildBlackCrowState2002(5,2),"blackcrow-state2002-clear"));}
   if(auction!=null)await OpenAuctionAsync(s,auction);
   _log.Write($"DIAG special-retreat waiting-room party={s.PartyId} members={party.Length} clearRun={clearRun}");return true;
  }finally{try{await RefreshSpecialConnectionsAsync(s.PartyId);}finally{_partyGate.Release();}}
 }
 private async Task<bool> AbandonSpecialPartyAsync(Stream stream,GameSession s,string remote,byte[] body,ushort request=42){
  await _partyGate.WaitAsync();try{
   var party=SpecialMembers(s);
   if(body.Length!=0||party.Length==0||(request==1735&&party[0]!=s)||party.Length!=s.SpecialRunMembers||party.Any(p=>p.SpecialRunPartyId!=s.PartyId||p.SettlementStarted)){await SendAsync(stream,s,1,request,Packets.Fail(20),"special-abandon-denied");return true;}
   CharRow[] rows;
   if(s.SpecialRunKind is 8 or 9 or 10 or 12){rows=party.Select(p=>p.Selected).ToArray();_log.Write($"DIAG special-abandon-raid-no-refund kind={s.SpecialRunKind} party={s.PartyId} members={party.Length}");}
   else if(s.SpecialRunKind==7){rows=_store.RefundExileParty(party.Select(p=>p.Selected).ToArray(),DateTimeOffset.UtcNow);
   if(rows==null){await SendAsync(stream,s,1,request,Packets.Fail(20),"special-abandon-save-failed");return true;}}
   else if(s.SpecialRunKind==11){rows=_store.RefundBlackCrowParty(party.Select(p=>p.Selected).ToArray(),DateTimeOffset.UtcNow);
   if(rows==null){await SendAsync(stream,s,1,request,Packets.Fail(20),"special-abandon-save-failed");return true;}}
   else{rows=_store.RefundSpecialParty(party.Select(p=>p.Selected).ToArray(),s.SpecialRunKind,DateTimeOffset.UtcNow);
   if(rows==null){await SendAsync(stream,s,1,request,Packets.Fail(20),"special-abandon-save-failed");return true;}}
   if(request==1735)await SpecialConnectionStepAsync(s,()=>SendAsync(stream,s,1,request,new byte[]{1},"special-abandon-ack1735"));
   foreach(var p in party)await SpecialConnectionStepAsync(p,async()=>{
    if(p.SpecialRunKind==6){var reset=new byte[15];BitConverter.GetBytes(4u).CopyTo(reset,0);await SendAsync(p.Stream,p,0,1771,reset,"special-abandon-reset1771");}
    else if(p.SpecialRunKind==7){if(p.Exile!=null){p.Exile.Fail();await SendAsync(p.Stream,p,0,1948,p.Exile.ProgressPacket(DateTimeOffset.UtcNow),"special-abandon-reset1948");}}
    else if(p.SpecialRunKind==11){await SendAsync(p.Stream,p,0,2002,BuildBlackCrowState2002(0),"special-abandon-reset2002");}
    else if(p.SpecialRunKind is 8 or 9 or 10 or 12){/* Ozma / Prey / Sirocco / Cosmo Fiend War: no running-state reset packet; the op42 town return clears it. */}
    else {var reset=new byte[10];reset[1]=(byte)p.SpecialPartyMode;await SendAsync(p.Stream,p,0,1659,reset,"special-abandon-reset1659");}
   });
   for(int i=0;i<party.Length;i++){
    var p=party[i];bool daily=p.SpecialRunKind==11 && p.BlackCrow!=null && BlackCrowRun.IsDailyDungeon(p.BlackCrow.EntryDungeon);
    LeaveClassicRaidMap(p);ApplyTicketRow(p,rows[i]);
    if(!daily){SetChannelEntryTown(p);p.PreDungeonTown=p.Town;p.PreDungeonArea=p.Area;p.PreDungeonX=p.X;p.PreDungeonY=p.Y;p.PreDungeonDir=p.Dir;}
    p.SpecialRunPartyId=0;p.SpecialRunKind=0;p.SpecialRunMembers=0;p.Evildom=null;p.Oculus=null;p.Ozma=null;p.Prey=null;p.Sirocco=null;p.CosmoFiend=null;p.Exile=null;p.BlackCrow=null;p.ChannelEntryAreaPending=true;
   }
   foreach(var p in party)await SpecialConnectionStepAsync(p,async()=>{await SpecialDispatchAsync(p,remote,42,body);p.DungeonId=0;p.MapId=0;p.AutoCardDue=default;p.PlayerDead=false;await SendDungeonCountsAsync(p.Stream,p);});
   // C1735 放弃的是战局，招募中的攻坚队仍可刷新、重新查票或主动退出。
   if(s.Anton is {} raid && IsModernRaidChannel(s) && raid.State==AntonState.Fighting &&
      RaidSessions(s).All(m=>m.SpecialRunKind==0))
   {
    raid.State=AntonState.Recruiting;raid.Phase=0;raid.Version++;
    foreach(var member in RaidSessions(s))await SpecialConnectionStepAsync(member,()=>AntonProjectAsync(member.Stream,member,create:true));
   }
   _log.Write($"DIAG special-abandon refunded party={s.PartyId} members={party.Length}");return true;
  }finally{try{await RefreshSpecialConnectionsAsync(s.PartyId);}finally{_partyGate.Release();}}
 }
 private async Task SendSpecialDungeonPeersAsync(GameSession s){
  bool ordinary=s.OrdinaryRun is {} ordinaryRun && ordinaryRun.Party==s.PartyId && ordinaryRun.Members.Contains(s);
  if(s.PartyId==0 || !ordinary && s.SpecialRunPartyId!=s.PartyId)return;
  if(s.SpecialRunKind==5)await SendSpecialRunningAsync(s.Stream,s);
  await _partyGate.WaitAsync();try{
  s.SpecialPeerReadyMap=s.MapId;
  var party=SpecialMembers(s);
  if(party.Length<2 || !ordinary && party.Length!=s.SpecialRunMembers){_log.Write($"DIAG special-peer-skip party={s.PartyId} map={s.MapId} members={party.Length}/{s.SpecialRunMembers}");return;}
  if(IsIndependentThrone(s)){await SendThroneRoomPeersAsync(s,party);return;}
  // DIAG fix-evildom-room-sync: the old gate also required every member's
  // SpecialPeerReadyMap==MapId, which is only set when that member's own op37
  // arrives. If one member's op37 is delayed/lost, peers were never published
  // and the party stayed invisible to each other in the same room. The room
  // data (op29) is already sent to every member by the op45 dispatch before
  // any op37, so publishing on shared DungeonId+MapId is safe.
  if(party.Any(p=>p.DungeonId!=s.DungeonId||p.MapId!=s.MapId)){_log.Write($"DIAG special-peer-desync party={s.PartyId} map={s.MapId} members=[{string.Join(",",party.Select(p=>$"{p.Selected?.Id}:{p.DungeonId}/{p.MapId}/ready={p.SpecialPeerReadyMap}"))}]");return;}
  // Track load completion per viewer. Every map resets readiness; a new
  // dungeon entry additionally resets the actor initialization lifetime.
  var pending=party.Where(p=>p.SpecialPeerReadyMap==s.MapId&&p.SpecialPeerPublishedMap!=s.MapId).ToArray();
  if(pending.Length==0)return;
  // Only the throne exhibits this transition regression. Keep the existing
  // publication behavior in the four smaller sectors and other content.
  // Preserve initialized party actors across room transitions (op45 -> op37) in all
  // special dungeons: replaying N2/N9 on every room both destroys peer actors in Room 2+
  // (e.g. Evildom Spiral Throne 5420 map 500112) and spams "已与玩家组成队伍" every room.
  bool preserveActors=true;
  var initialize=pending.Where(p=>!preserveActors||!p.SpecialPeerActorsInitialized).ToArray();
  bool firstPublish=pending.Length==party.Length;
  if(firstPublish){
  // One bounded audit per completed party map, beside the actual publication.
  foreach(var peer in party){var detail=DungeonUserInfo549For(peer);var gear=CharStore.GetEquipment(peer.Selected);int slot=_parties.Members(peer.PartyId).FindIndex(m=>m.Item2==(uint)peer.Selected.Id);
   _log.Write($"DIAG combat-actor party={peer.PartyId} map={peer.MapId} char={peer.Selected.Id} peer={peer.Peer} slot={slot} hostSlot={HostSlotFor(peer,_parties.Members(peer.PartyId))} job={peer.Selected.Job} grow={CharStore.GetGrowType(peer.Selected)} level={peer.Selected.Level} weapon={gear.FirstOrDefault(e=>e.EquipSlot==11).ItemId} stats92={Convert.ToHexString(detail.AsSpan(40,92))} detailSha256={Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(detail))}");
  }
  }
  // Initial actor data includes both summary and equipment/skills/stats.
  foreach(var viewer in initialize)foreach(var peer in party.Where(p=>p!=viewer)){
   await SendToSessionAsync(viewer,0,2,DungeonUserInfo637For(peer, peer: true),"special-dungeon-peer0");
   await SendToSessionAsync(viewer,0,2,DungeonUserInfo549For(peer),"special-dungeon-peer1");
  }
  // N2 supplies actor data; N3 commits its loaded state in the native actor
  // registry (3094FF0). The ordinary C37 path only commits the local player.
  // A late loader must also become ready in viewers already published earlier.
  foreach(var viewer in party.Where(p=>p.SpecialPeerReadyMap==s.MapId)){
   var ready=party.Where(p=>p.SpecialPeerReadyMap==s.MapId && p!=viewer).ToArray();
   if(ready.Length==0)continue;
   var states=new List<byte>{checked((byte)ready.Length)};
   foreach(var peer in ready){Wire.PutU16(states,checked((ushort)peer.Selected.Id));states.Add(S100LogBytes.DungeonOp3[3]);}
   await SendToSessionAsync(viewer,0,3,states.ToArray(),"special-dungeon-peer-loaded3");
  }
  // N2 can recreate actors. Prime their endpoints before N9 caches connections,
  // then restore the host after membership, exactly as on town actor restoration.
  // N29 transitions the existing party actors between rooms. Replaying full
  // N2/N9 initialization after every C37 replaces those actors and reconnects
  // the party after the client has already installed its new scene.
  if(initialize.Length>0){
   await RefreshPartyEndpointsAsync(s,includeHosts:false);
   foreach(var viewer in initialize)await SendToSessionAsync(viewer,0,9,NativePartyInfo(viewer),"special-dungeon-members9");
   foreach(var viewer in initialize){viewer.LastUdpHostSlot=byte.MaxValue;await SendPartyHostAsync(viewer,_parties.Members(viewer.PartyId));viewer.SpecialPeerActorsInitialized=true;}
  }else{
   foreach(var viewer in pending)await SendPartyHostAsync(viewer,_parties.Members(viewer.PartyId),initializeScene:true);
  }
  foreach(var viewer in pending)viewer.SpecialPeerPublishedMap=s.MapId;
  // N2 creates alive actors by default. N32(alive) plays a resurrection effect; replay only persistent deaths.
  foreach(var member in party.Where(p=>p.PlayerDead))foreach(var viewer in pending)await SendToSessionAsync(viewer,0,32,PlayerLife32(member),"special-map-life32");
  if(firstPublish)_log.Write($"DIAG special-party-attributes party={s.PartyId} dungeon={s.DungeonId} map={s.MapId} members={party.Length}");
  else _log.Write($"DIAG special-peer-ready party={s.PartyId} map={s.MapId} initialize={initialize.Length} preserveActors={preserveActors} chars=[{string.Join(",",pending.Select(p=>p.Selected?.Id))}]");
 }finally{_partyGate.Release();}
 }

 private async Task<bool> ValidateSpecialSelectionAsync(Stream stream,GameSession s,byte[] body){
  uint id=BitConverter.ToUInt32(body,0);
  if (s.SpecialRunKind is 8 or 9 or 10 or 12 && (body.Length<5 || body[4]>4 || ActiveAdmission(s)?.Allows(id)!=true))
  {
   await SendAsync(stream,s,1,16,Packets.Fail(20),"raid-selection-mode16");
   return false;
  }
  // Sirocco conquest / Exile / Black Crow: their dedicated op16 gates do the real checks
  // (party size/level/counts/unlock chain/fatigue); this validator only needs to not deny.
  if(SiroccoChallengeDungeons.IsChallengeDungeon(id)||ExileRun.IsExileDungeon(id)||BlackCrowRun.IsBlackCrowDungeon(id)||CosmoFiendWarRun.IsNormalSpaceMap(id))return true;
  var layout=SpecialDungeons.Find(id);
  if(layout==null)return true;
  byte kind=SpecialPartyKind(s);var members=_parties.Members(s.PartyId);
  // During a run the run's kind is authoritative: SpecialPartyKind is
  // channel-derived and does not know Ozma (kind 8, channel 109) yet, so
  // it would return 0 and deny the selection. Kinds 5/6/7 are unaffected
  // (their run kind is set from the channel kind at start).
  if(s.SpecialRunKind!=0)kind=s.SpecialRunKind;
  bool valid=CurrentPlayer(s)&&s.PartyId!=0&&s.SpecialRunPartyId==s.PartyId&&s.SpecialRunKind==kind&&members.Any(m=>m.Item2==(uint)s.Selected.Id)&&SpecialDungeons.Allows(kind,s.SpecialPartyMode,id)&&(kind!=5||s.Evildom?.CanEnter(id,DateTimeOffset.UtcNow)==true&&CharStore.EvildomPaid(s.Selected,s.Evildom))&&(kind!=8||s.Ozma?.CanEnter(id,DateTimeOffset.UtcNow)==true)&&(kind!=9||s.Prey?.CanEnter(id,DateTimeOffset.UtcNow)==true)&&(kind!=10||s.Sirocco?.CanEnter(id,DateTimeOffset.UtcNow)==true)&&(kind!=12||s.CosmoFiend?.CanEnter(id,DateTimeOffset.UtcNow)==true);
  if(valid && kind==8 && s.Ozma is {} ozma)
   valid=OzmaMember(s,ozma) && ozma.MayEnterThrone(id,s.Selected.Id,DateTimeOffset.UtcNow);
  if (valid && s.SpecialRunKind is 8 or 9 or 10 or 12)
   valid=await PaySelectedRaidAsync(s,id);
  if(!valid){await SendAsync(stream,s,1,16,Packets.Fail(20),"special-selection-denied16");return false;}
  return true;
 }
 private async Task SendSpecialRunningAsync(Stream stream,GameSession s){
  if(s.SpecialRunKind==6){
   // Native Oculus NONEGRID: U32 state/U32 result/U8 prayer/U8 total coins/
   // U8 used coins/U32 result value (15 bytes).
   if(s.Oculus!=null){await SendAsync(stream,s,0,1770,s.Oculus.GridPacket(),"oculus-grid1770");await SendOculusStateAsync(s,DateTimeOffset.UtcNow,"oculus-running1771");}
  }else if(s.SpecialRunKind==8){
  // 本版计时 N583，和创建、重返、通关时使用同一格式。
  if(s.Ozma!=null)await SendAsync(stream,s,0,583,s.Ozma.TimerPacket(DateTimeOffset.UtcNow),"ozma-running583");
  }else if(s.SpecialRunKind==9){
  // Prey raid timer: same noti 597 shape (60-minute total limit).
  if(s.Prey!=null)await SendAsync(stream,s,0,583,s.Prey.TimerPacket(DateTimeOffset.UtcNow),"prey-running583");
  }else if(s.SpecialRunKind==10){
  // 本版 583 读取 U8 + 3 个 U32，597 开头读的是列表长度。回营沿用开团计时。
  if(s.Sirocco!=null)await SendAsync(stream,s,0,583,s.Sirocco.TimerPacket(DateTimeOffset.UtcNow),"sirocco-running583");
  }else if(s.SpecialRunKind==12){
  // Cosmo Fiend War timer: noti 597 (60-minute total limit).
  if(s.CosmoFiend!=null)await SendAsync(stream,s,0,583,s.CosmoFiend.TimerPacket(DateTimeOffset.UtcNow),"cosmofiend-running583");
  }else if(s.SpecialRunKind==7){
  // Exile campaign progress: noti 1948 (49-byte state packet).
  await SendExileProgressAsync(stream,s);
  }else if(s.SpecialRunKind==11){
  if(s.BlackCrow!=null)await SendAsync(stream,s,0,2002,BuildBlackCrowState2002(s.BlackCrow,2),"blackcrow-running2002");
  }else{
   // Native 012775A0: U8 phase/U8 result/U32 seconds/U32 count,
   // followed by count*(U32 dungeon,U8 reserved,U8 role,U8 status).
   if(s.Evildom!=null)await SendAsync(stream,s,0,1659,s.Evildom.Packet(DateTimeOffset.UtcNow),"evildom-running1659");
  }
 }
 private static byte[] PlayerLife32(GameSession s)=>new byte[]{(byte)s.Selected.Id,(byte)(s.Selected.Id>>8),s.PlayerDead?(byte)0:(byte)1,0};
 private async Task PublishPlayerLifeAsync(GameSession s){
  var peers=s.MiangRun!=null && s.PartyId!=0
    ? SpecialMembers(s).Where(p=>MiangRunState.SameCell(s,p)).Append(s).Distinct().ToArray()
    : s.SpecialRunPartyId!=0&&s.SpecialRunPartyId==s.PartyId || s.OrdinaryRun!=null?SpecialMembers(s):new[]{s};
  foreach(var viewer in peers.Where(p=>p==s||p.DungeonId==s.DungeonId&&p.MapId==s.MapId))await SendToSessionAsync(viewer,0,32,PlayerLife32(s),"party-player-life32");
 }
 private async Task MarkEvildomClearAsync(GameSession s){
  if(s.SpecialRunKind!=5 || s.Evildom is not { } run || !CurrentPlayer(s) ||
     !CharStore.EvildomPaid(s.Selected,run) || !EvildomRun.Defeated(s))return;
  bool first=!run.Cleared.Contains(s.DungeonId);
  if(first){
   if(!run.CanEnter(s.DungeonId,DateTimeOffset.UtcNow))return;
   run.Cleared.Add(s.DungeonId);
  }
  // A party shares the operation, but every character has a separate receipt.
  if(EvildomRun.Final(s.DungeonId))ReserveCompletedStage(s);
  if(!first)return;
  foreach(var member in SpecialMembers(s))await SendSpecialRunningAsync(member.Stream,member);
  _log.Write($"DIAG evildom-clear party={s.PartyId} dungeon={s.DungeonId} role={s.Evildom.Roles[s.DungeonId]} damageBuff={s.Evildom.DamageBuffPercent}");
 }

}
