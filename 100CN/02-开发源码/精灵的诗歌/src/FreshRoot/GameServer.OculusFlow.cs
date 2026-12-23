using System;using System.IO;using System.Linq;using System.Collections.Generic;using System.Threading.Tasks;
namespace FreshRoot;
public static partial class Packets {
 public static (ushort,uint,byte,byte,byte,byte)[] BaseRoomMonsters(uint map)=>StartMapRooms.TryGetValue(map,out var room)?room.Item3:Array.Empty<(ushort,uint,byte,byte,byte,byte)>();
}
public sealed partial class GameServer {
 // 292105625 appears in both PvF tables. Its placements stay the same, the basis level changes.
 private static (ushort,uint,byte,byte,byte,byte)[] FiendSharedRoom(GameSession s,uint map) =>
  s.SpecialRunKind==12 && map==292105625 && CosmoFiendWarRun.IsRaidMap(s.DungeonId)
   ? Packets.BaseRoomMonsters(map).Select(m=>(m.Item1,m.Item2,(byte)130,m.Item4,m.Item5,m.Item6)).ToArray() : null;
 private (ushort,uint,byte,byte,byte,byte)[] RoomMonstersFor(GameSession s)
 {
  if (s.Expedition is {} expedition && expedition.Matches(s)) return expedition.Placements(s.MapId);
  if (s.Grave is {} grave && grave.Matches(s)) return grave.Actors;
  if (s.Land is {} land && land.Matches(s)) return land.Actors;
  if (RubyFloor03.Find(s) is {} ruby && ruby.Actors.TryGetValue(s.MapId,out var actors)) return actors;
  if (s.MiangRun!=null && s.MiangRun.RoomMonsters.TryGetValue(s.Room,out var mm)) return mm;
  if (s.SpecialRunKind==6 && s.Oculus!=null) return s.Oculus.Monsters(s.MapId);
  return CrowVisitActors(s) ?? FiendSharedRoom(s,s.MapId) ?? SiroccoRandom.Current(s)?.Guards(s.MapId)
      ?? Packets.BaseRoomMonsters(s.MapId);
 }
 private bool TryGetRoomMonsterFor(GameSession s,ushort actor,out uint code,out byte level,out byte special){
  foreach(var m in RoomMonstersFor(s))if(m.Item1==actor){code=m.Item2;level=m.Item3;special=m.Item5;return true;}code=0;level=special=0;return false;
 }
 private bool RoomClearedFor(GameSession s){
  s.KilledByMap.TryGetValue(s.MapId,out var dead);
  var crow=s.SpecialRunKind==11 && s.BlackCrow?.EntryDungeon==s.DungeonId ? s.BlackCrow : null;
  return RoomMonstersFor(s).Where(m=>m.Item5!=1 && !Packets.IsExtendedFriend(s.MapId,m.Item1) &&
      crow?.IsRescueTrigger(m.Item2)!=true).All(m=>dead?.Contains(m.Item1)==true);
 }
 private byte[] StartMapFor(GameSession s,uint map,HashSet<uint>? dead,byte wisdomType=0)
 {
  if (s.Expedition is {} expedition && expedition.Matches(s) && map==s.MapId) return expedition.Map(s);
  if (s.Grave is {} grave && map==s.MapId && grave.Matches(s)) return grave.Map();
  if (s.Land is {} land && map==s.MapId && land.Matches(s)) return land.Map(s);
  if (s.SpecialRunKind==6) s.Oculus?.PrepareRoom(map);
  if (dead==null) s.KilledByMap.TryGetValue(map,out dead);
  if (RubyFloor03.Find(s) is {} ruby && ruby.Actors.ContainsKey(map)) return ruby.Map(map,dead);
  var custom=s.MiangRun!=null && s.MiangRun.RoomMonsters.TryGetValue(s.Room,out var mm)
      ? mm : s.SpecialRunKind==6 && s.Oculus!=null ? s.Oculus.Monsters(map) :
        s.SpecialRunKind==11 ? Packets.BaseRoomMonsters(map) : FiendSharedRoom(s,map);
  var random=SiroccoRandom.Current(s);
  if (random?.Boss.Id==map) custom=random.Guards(map);
  var pkt=Packets.StartMap(map,523124044u,dead,wisdomType,custom,visitor:CrowVisitFor(s,map,dead),
      raidBossPlacement:random?.Boss.Id==map ? random.Anchor : null);
  if (s.MiangRun!=null)
  {
   var r=s.MiangRun.Template.Rooms.FirstOrDefault(rm=>rm.Index==s.Room && (uint)rm.MapId==map);
   if (r!=null && pkt.Length>=2) { pkt[0]=(byte)r.X; pkt[1]=(byte)r.Y; }
  }
  return pkt;
 }
 private bool CanMoveOculus(GameSession s,uint target) =>
  s.SpecialRunKind==6 && s.Phase=="Dungeon" && CurrentPlayer(s) && !s.SettlementStarted &&
  s.Oculus is {} run && run.Rules.Dungeon==s.DungeonId && run.Rules.Mode==s.SpecialPartyMode &&
  CharStore.OculusPaid(s.Selected,run,open:true) && run.CanMove(s.MapId,target,RoomClearedFor(s),DateTimeOffset.UtcNow);
 private async Task RecordOculusDeathAsync(GameSession s,uint actor){
  if(s.SpecialRunKind!=6||s.Oculus==null||!s.Oculus.RecordDeath(s.MapId,actor,DateTimeOffset.UtcNow))return;
  if(RoomClearedFor(s))s.Oculus.ClearedRooms.Add(s.MapId);
  foreach(var member in SpecialMembers(s))await SendSpecialRunningAsync(member.Stream,member);
  _log.Write($"DIAG oculus-kill map={s.MapId} actor={actor} floor={s.Oculus.CurrentFloor} prayer={s.Oculus.Prayer(DateTimeOffset.UtcNow)} coinLimit={s.Oculus.CoinLimit} namedKilled={s.Oculus.NamedDefeatedCount} nativeBaseDamageBonus={s.Oculus.NativeBaseDamageBonusPercent} soryunEncounter={s.Oculus.SoryunEncounterCode}");
 }
 private async Task MaybePublishOculusAsync(GameSession s,DateTimeOffset now){
  if(s.SpecialRunKind!=6||s.Oculus==null||s.Selected==null)return;
  bool owns=!_testCommandContext.Value;if(owns){await _testCommandGate.WaitAsync();_testCommandContext.Value=true;}
  try{var run=s.Oculus;if(run==null)return;
   // Native floor setup (23d1380 -> 23ce410) rebuilds icon records from PVF.
   // Restore the shared event projection after map initialization, once per load.
   foreach(var member in SpecialMembers(s))
   {
    if(!ReferenceEquals(member.Oculus,run) || member.SpecialRunKind!=6 || member.DungeonId!=run.Rules.Dungeon ||
       member.OculusGridReplayDue==default || now<member.OculusGridReplayDue ||
       member.Phase!="Dungeon" || member.MapId!=member.OculusGridReplayMap) continue;
    member.OculusGridReplayDue=default;
    if(!member.SettlementStarted && !run.Completed && !run.Expired(now) &&
       CharStore.OculusPaid(member.Selected,run,open:true))
      await SendAsync(member.Stream,member,0,1770,run.GridPacket(),"oculus-loaded-grid1770");
   }
   int prayer=run.Prayer(now),state=run.Completed?3:run.Expired(now)?4:2;if(run.LastPrayer==prayer&&run.LastState==state)return;run.LastPrayer=prayer;run.LastState=state;
   foreach(var member in SpecialMembers(s))await SendOculusStateAsync(member,now,"oculus-progress1771");
  }finally{if(owns){_testCommandContext.Value=false;_testCommandGate.Release();}}
 }
 // Native state3 plays the completion movie; state5/result1 opens the native reward window (UI112).
 private async Task SendOculusStateAsync(GameSession s,DateTimeOffset now,string tag){
  if(s.Oculus==null)return;var body=s.Oculus.Packet(now);int state=s.Oculus.Completed?(s.OculusMovieDone&&s.SettlementPublished?5:3):s.Oculus.Expired(now)?4:2;
  if(state!=2&&s.OculusNotifyState==state)return;
  BitConverter.GetBytes((uint)state).CopyTo(body,0);s.OculusNotifyState=state;
  await SendAsync(s.Stream,s,0,1771,body,tag);
 }
 private async Task<bool> HandleOculusMovieAsync(Stream stream,GameSession s,string remote,ushort op,byte[] body){
  if(s.SpecialRunKind!=6||s.Oculus?.Completed!=true)return false;
  if(op==46&&!s.OculusMovieDone)return true; // C1645 resumes the settlement. No standalone C46 ACK.
  if(op!=1645)return false;
  if(body.Length!=1||body[0]!=1 || !s.SettlementStarted || !ClearedPaidRaidRoom(s))return true;
  await SendAsync(stream,s,1,1645,new byte[]{1},"oculus-movie-finished1645");
  if(s.OculusMovieDone && s.SettlementPublished)return true;
  s.OculusMovieDone=true;
  if(!s.SettlementPublished) await SpecialDispatchAsync(s,remote,46,Array.Empty<byte>());
  else await PublishOculusFinishAsync(s);
  return true;
 }
 private async Task PublishOculusFinishAsync(GameSession s){
  if(s.SpecialRunKind!=6 || s.Oculus?.Completed!=true || !s.OculusMovieDone ||
     !s.SettlementPublished || s.OculusNotifyState==5)return;
  // Refresh the same party reward list for earlier finishers when another member is ready.
  var members=SpecialMembers(s);var rewards=members.Select((p,i)=>(i,p.OculusRewards)).ToDictionary(x=>x.i,x=>x.OculusRewards);
  foreach(var viewer in members.Where(p=>p!=s && ReferenceEquals(p.Oculus,s.Oculus) && p.SettlementPublished))
   await SendAsync(viewer.Stream,viewer,0,35,Packets.ClearReward(0,0,CardMemberSlot(viewer),viewer.CardRound?.Rewards,rewards),"oculus-party-rewards35");
  await SendOculusStateAsync(s,DateTimeOffset.UtcNow,"oculus-reward-state1771");
 }
 private async Task<bool> FinishOculusPartyAsync(Stream stream,GameSession s,string remote,ushort op,byte[] body){
  byte[] Reject(byte code) => op==72 ? [..Packets.Fail(code),body.Length>1?body[1]:(byte)0] : Packets.Fail(code);
  await _partyGate.WaitAsync();try{
   var party=SpecialMembers(s);bool shape=op==72?body.Length is 2 or 3&&body[0] is 1 or 2&&body[1] is 1 or 2&&(body[0]!=2||body.Length==3&&body[2]==1):body.Length==0;
   if(!shape||party.Length==0||party[0]!=s||party.Length!=s.SpecialRunMembers||
      party.Any(p=>p.SpecialRunKind!=6||!ReferenceEquals(p.Oculus,s.Oculus)||!p.SettlementStarted||
                   !p.OculusMovieDone||!ClearedPaidRaidRoom(p))){
    await SendAsync(stream,s,1,op,Reject(20),"oculus-complete-return-denied");return true;
   }
   if(op==72&&body[0]==2){await SendAsync(stream,s,1,72,new byte[]{1,2,body[1]},"oculus-complete-preview72");return true;}
   if(!await FinishEvildomRewardsAsync(party)){await SendAsync(stream,s,1,op,Reject(22),"oculus-complete-reward-full");return true;}
   if(op==1735)await SpecialConnectionStepAsync(s,()=>SendAsync(stream,s,1,op,new byte[]{1},"oculus-complete-finish1735"));
   foreach(var p in party)await SpecialConnectionStepAsync(p,async()=>{
    if(op==72)await SendAsync(p.Stream,p,1,72,new byte[]{1,1,body[1]},"oculus-complete-return72");
    SetChannelEntryTown(p);p.PreDungeonTown=p.Town;p.PreDungeonArea=p.Area;p.PreDungeonX=p.X;p.PreDungeonY=p.Y;p.PreDungeonDir=p.Dir;
    p.SpecialRunPartyId=0;p.SpecialRunKind=0;p.SpecialRunMembers=0;p.Oculus=null;p.Evildom=null;p.PlayerDead=false;p.ChannelEntryAreaPending=true;
    await SpecialDispatchAsync(p,remote,42,Array.Empty<byte>());p.DungeonId=p.MapId=0;p.AutoCardDue=default;p.SettlementStarted=p.SettlementPublished=false;
    await SendDungeonCountsAsync(p.Stream,p);
   });
   _log.Write($"DIAG oculus-complete-return party={s.PartyId} members={party.Length} quota-preserved");return true;
  }finally{try{await RefreshSpecialConnectionsAsync(s.PartyId);}finally{_partyGate.Release();}}
 }

}
