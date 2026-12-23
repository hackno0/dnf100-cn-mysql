using System;
using System.IO;
using System.Linq;
using System.Collections.Generic;
using System.Threading.Tasks;
namespace FreshRoot;
public sealed partial class GameServer {
 private static bool IsIndependentThrone(GameSession s)=>s.SpecialRunKind==5&&s.Evildom!=null&&s.Evildom.Roles.GetValueOrDefault(s.DungeonId,byte.MaxValue)==4;
 // Called under the command and party gates. The client PVF explicitly permits
 // individual movement here; C45 must never silently move the other members.
 private async Task RouteThroneCommandAsync(GameSession s,GameSession[] party,string remote,ushort op,byte[] body){
  if(op==45){
   if(body.Length<2||s.Phase!="Dungeon"){await SendAsync(s.Stream,s,1,45,Packets.Fail(20),"throne-move-invalid45");return;}
   var target=Packets.RoomAt(s.DungeonId,body[0],body[1]);var layout=SpecialDungeons.Find(s.DungeonId);
   var source=layout.Rooms.SingleOrDefault(r=>r.Id==s.MapId);
   if(target.Index<0||source==null||Math.Abs(source.X-body[0])+Math.Abs(source.Y-body[1])!=1){
    if(target.MapId==s.MapId){await SendAsync(s.Stream,s,1,45,new byte[]{1},"throne-move-replay45");return;}
    await SendAsync(s.Stream,s,1,45,Packets.Fail(20),"throne-move-denied45");return;
   }
   uint old=s.MapId;
   // Independent map movement is not leaving the party. N6 here destroys the
   // existing native peer/actor context and breaks its map-change handshake.
   foreach(var viewer in party.Where(p=>p!=s&&p.DungeonId==s.DungeonId&&p.MapId==old))viewer.ThroneVisibleActors.Remove(s.Selected.Id);
   s.ThroneVisibleActors.Clear();
   await SpecialDispatchAsync(s,remote,45,body);
   foreach(var viewer in party.Where(p=>p!=s&&p.Phase=="Dungeon"&&p.MapId==old))
    await SendPartyHostAsync(viewer,_parties.Members(viewer.PartyId));
   _log.Write($"DIAG throne-independent-move char={s.Selected.Id} party={s.PartyId} source={old} target={s.MapId} members=[{string.Join(",",party.Select(p=>$"{p.Selected.Id}:{p.MapId}"))}]");
   return;
  }
  if(op==39){
   if(s.Phase!="Dungeon"||body.Length<4)return;
   uint map=s.MapId;
   var present=party.Where(p=>p.Phase=="Dungeon"&&p.DungeonId==s.DungeonId&&p.MapId==map&&p.SpecialPeerReadyMap==map).ToArray();
   foreach(var member in present)await SpecialDispatchAsync(member,remote,39,body);
   // Keep the shared room death ledger for members currently elsewhere, without
   // dispatching a death into an unrelated scene or paying another kill reward.
   if(s.KilledByMap.TryGetValue(map,out var dead))foreach(var member in party.Except(present))member.KilledByMap[map]=new HashSet<uint>(dead);
  }
 }
 private async Task SendThroneRoomPeersAsync(GameSession s,GameSession[] party){
  var present=party.Where(p=>p.Phase=="Dungeon"&&p.DungeonId==s.DungeonId&&p.MapId==s.MapId&&p.SpecialPeerReadyMap==s.MapId).ToArray();
  foreach(var viewer in present){
   var peersHere=present.Where(p=>p!=viewer).ToArray();
   bool needInit=!viewer.SpecialPeerActorsInitialized&&peersHere.Length>0;
   // Independent movement clears the scene-local actors. Re-publish each
   // newly present peer even when the party networking is already initialized.
   {
    foreach(var peer in peersHere.Where(p=>!viewer.ThroneVisibleActors.Contains(p.Selected.Id))){
     await SendToSessionAsync(viewer,0,2,DungeonUserInfo637For(peer, peer: true),"throne-room-peer0");
     await SendToSessionAsync(viewer,0,2,DungeonUserInfo549For(peer),"throne-room-peer1");
    }
   }
   // Update loaded states so peers become visible in the native actor registry.
   if(peersHere.Length>0){
    var states=new List<byte>{checked((byte)peersHere.Length)};
    foreach(var peer in peersHere){Wire.PutU16(states,checked((ushort)peer.Selected.Id));states.Add(S100LogBytes.DungeonOp3[3]);}
    await SendToSessionAsync(viewer,0,3,states.ToArray(),"throne-room-peer-loaded3");
   }
   if(needInit){
    await RefreshPartyEndpointsAsync(viewer,includeHosts:false);
    await SendToSessionAsync(viewer,0,9,NativePartyInfo(viewer),"throne-room-members9");
    viewer.LastUdpHostSlot=byte.MaxValue;
    await SendPartyHostAsync(viewer,_parties.Members(viewer.PartyId));
    viewer.SpecialPeerActorsInitialized=true;
   }else{
    if(!viewer.ThroneVisibleActors.SetEquals(peersHere.Select(p=>p.Selected.Id)))
     await RefreshPartyEndpointsAsync(viewer,includeHosts:false);
    await SendPartyHostAsync(viewer,_parties.Members(viewer.PartyId),initializeScene:viewer==s);
   }
   viewer.ThroneVisibleActors.Clear();
   foreach(var peer in peersHere)viewer.ThroneVisibleActors.Add(peer.Selected.Id);
   foreach(var peer in present.Where(p=>p!=viewer&&p.PlayerDead))await SendToSessionAsync(viewer,0,32,PlayerLife32(peer),"throne-room-dead32");
   viewer.SpecialPeerPublishedMap=s.MapId;
  }
  if(Packets.IsBossRoom(s.MapId)&&s.Evildom.Cleared.Contains(s.DungeonId)&&RoomClearedFor(s)&&!s.SettlementStarted){
   s.SettlementStarted=true;await ReviveClearedPartyAsync(s);
   await SendAsync(s.Stream,s,0,31,new byte[1],"throne-late-boss-clear31");
  }
  _log.Write($"DIAG throne-room-presence party={s.PartyId} map={s.MapId} chars=[{string.Join(",",present.Select(p=>p.Selected.Id))}]");
 }
}
