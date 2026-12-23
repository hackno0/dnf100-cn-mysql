using System;using System.IO;using System.Threading.Tasks;
namespace FreshRoot;
public sealed partial class GameServer {
 private const uint MiangPrologue = 400000186u, MiangPrologueBoss = 400000708u, MiangPrologueScene = 400000709u;

 // PVF [greed] AAAAJMA / BFFFGDE. The surface maps in DungeonRooms are
 // already in door order. (4,1) and (5,1) are adjacent but have no direct
 // door. The only way between them is through (4,0) and (5,0).
 private static bool CanMoveMiangStory(GameSession s, uint target, int index, byte transition)
 {
     if (transition == 2) return s.MapId == MiangPrologueBoss && target == MiangPrologueScene;
     if (s.SettlementStarted || !StoryRoomCleared(s, s.MapId)) return false;
     if (transition == 1) return s.MapId == MiangPrologueScene && target == MiangPrologueBoss;
     var route = Packets.DungeonRooms(MiangPrologue);
     int from = Array.IndexOf(route, s.MapId);
     return from >= 0 && index >= 0 && index < route.Length && route[index] == target &&
         Math.Abs(from - index) == 1;
 }

 // CN100 seven scenario mazes, each a single path in DungeonRooms order.
 // 100000618 turns south between rooms 273 and 274. The alternate layer
 // of a scene occupies the same tile. Its cinematic transition is separate.
 private static bool CanMoveEpisodeSurface(GameSession s, uint target)
 {
     if (s.SpecialRunKind != 0 ||
         s.DungeonId is not (100000163 or 100000164 or 100000165 or
             100000195 or 100000196 or 100000197 or 100000618)) return true;
     if (s.SettlementStarted) return false;
     uint surface = s.MapId switch
     {
         100000488 => 100000487u, // 13405
         100000656 => 100000485u, // 13615
         _ => s.MapId
     };
     var route = Packets.DungeonRooms(s.DungeonId);
     int current = Array.IndexOf(route,surface), next = Array.IndexOf(route,target);
     if (current < 0 || next < 0 || Math.Abs(current-next) != 1) return false;
     // 14049 involves a dummy, and the two layer transitions are controlled
     // by native cinematics. Do not wait for an unrelated dummy death here.
     if (s.MapId is 100000304 or 100000485 or 100000656) return true;
     return StoryRoomCleared(s,s.MapId);
 }

 private async Task<bool> HandleExtendedQuestMoveAsync(Stream stream,GameSession s,byte[] body){
  if(s.DungeonId is not (100000196u or 100000163u or 100000164u or 100000165u or MiangPrologue))return false;
  if(s.Phase!="Dungeon"||s.Selected==null||s.Account!=s.Selected.AccountId||body.Length is not (64 or 100)||body[10]>1)return true;
  byte x=body[0],y=body[1],transition=0;uint target;int index;
  if(body[10]==1){
   if(s.DungeonId==100000196u){if(x!=1||y!=0)return true;if(s.MapId==100000487u){target=100000488u;transition=1;}else if(s.MapId==100000488u){target=100000487u;transition=2;}else return true;index=1;}else{
   if(s.DungeonId!=MiangPrologue||x!=6||y!=1)return true;
   if(s.MapId==MiangPrologueScene){target=MiangPrologueBoss;transition=1;}else if(s.MapId==MiangPrologueBoss){target=MiangPrologueScene;transition=2;}else return true;index=8;}
  }else{(target,index)=Packets.RoomAt(s.DungeonId,x,y);if(index<0||target==s.MapId)return true;}
  if (transition == 0 && !CanMoveEpisodeSurface(s,target))
  {
      await SendAsync(stream,s,1,45,Packets.Fail(20),"episode-door45");
      return true;
  }
  if (s.DungeonId == MiangPrologue && !CanMoveMiangStory(s, target, index, transition))
  {
      await SendAsync(stream,s,1,45,Packets.Fail(20),"miang-story-door45");
      return true;
  }
  s.MapId=target;s.Room=index;s.RoomKills.Clear();s.Phase="DungeonSelect";s.KilledByMap.TryGetValue(target,out var killed);
  var packet=Packets.StartMap(target,523124044u,killed);packet[2]=transition;
  await SendAsync(stream,s,1,45,new byte[]{1},"extended-move45");await SendAsync(stream,s,0,29,RoomVisitPacket(s,packet),"extended-map29");
  _log.Write($"DIAG extended-room char={s.Selected.Id} dungeon={s.DungeonId} map={target} transition={transition}");return true;
 }
}
