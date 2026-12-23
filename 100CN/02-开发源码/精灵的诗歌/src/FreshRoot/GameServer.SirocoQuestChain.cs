using System;using System.IO;using System.Linq;using System.Threading.Tasks;using System.Collections.Generic;
namespace FreshRoot;
public sealed partial class GameServer {
 // CN100 N29: 030453C9 reads a map and actors only in modes 1/2.
 // Mode 0 reuses the loaded cell. After byte 13 only the two shared fields
 // remain (03045AA2, 03045B6B). No new map script, actor or drop list.
 private static byte[] RoomVisitPacket(GameSession s, byte[] packet)
 {
    s.PendingRoom = null;
    if (s.SpecialRunKind != 0 || s.DungeonId == 7115 || s.Expedition != null ||
        s.Land != null || s.Grave != null || s.SoulRush != null || s.ForestRun != null ||
        packet.Length < 23 || packet[13] != 1 ||
        BitConverter.ToUInt32(packet, 14) != s.MapId || s.MapId == 0)
        return packet;
    // 极昼 213 → 214 → 215。53501 退回已加载的 53480 时保留退层标志，
    // 复用原格以保留 scene_53501，避免重新执行开场 213 和清零动作。
    // N29 +2 负责层切换，+13 独立控制是否重建房间。未完成首载仍发全量。
    bool whiteNightReturn = packet[2] == 2 && packet[0] == 2 && packet[1] == 2 &&
        s.DungeonId == 24 && s.MapId == 53480 && s.ActiveDungeonRoute is { Quest:3204, Dungeon:24 };
    if (packet[2] != 0 && !whiteNightReturn) return packet;
    var cell = (packet[0], packet[1]);
    if (!s.LoadedRooms.TryGetValue(cell, out uint loaded) || loaded != s.MapId)
    {
        s.PendingRoom = (packet[0], packet[1], s.MapId);
        return packet;
    }
    byte[] revisit = new byte[16];
    Array.Copy(packet, revisit, 13);
    revisit[15] = byte.MaxValue;
    return revisit;
 }

 internal static bool StoryRoomCleared(GameSession s, uint map) {
  if(StoryBoss.Defeated(s,map))return true;
  // The raid and 8666 share two rooms. The loaded map uses room-local
  // actor ids (402..406 and 402), not the episode file's 408..413.
  if (s.SpecialRunKind == 0 && s.DungeonId == 5346 && map is 59928 or 59929 &&
      s.ActiveDungeonRoute?.Quest == 8666) {
   var actors = Packets.BaseRoomMonsters(map);
   return actors.Length == Packets.RoomMonsterCount(map) && actors.Length != 0 &&
          s.KilledByMap.TryGetValue(map, out var dead) && actors.All(a => dead.Contains(a.Item1));
  }
  int count=Packets.RoomMonsterCount(map);
  return count==0 || (s.KilledByMap.TryGetValue(map,out var kills)
      && Packets.ClearedEnemyCount(map,kills)>=count);
 }

 private static bool CanCompleteStoryMap(GameSession s,SirocoQuestChain.Layout layout) {
  // [condition under clear] sub type 11 counts every enemy room in this run.
  if(!StoryFullClear.Finished(s,layout.Quest))return false;
  // 3852: the escort must survive the trip through the furnace.
  if(layout.Quest==3851 && s.KilledByMap.TryGetValue(70451,out var dead))
   return !Packets.BaseRoomMonsters(70451).Any(m=>m.Item2==56501 && m.Item4==5 && dead.Contains(m.Item1));
  return true;
 }

 private async Task RecordStoryRoomAsync(Stream stream,GameSession s,SirocoQuestChain.Layout layout) {
  if (layout==null || s.SettlementStarted || s.Selected==null || s.Selected.AccountId!=s.Account ||
      layout.Dungeon!=s.DungeonId) return;
  if(StoryScene.For(layout.Quest) is {} scene) {
   await FinishStorySceneAsync(stream,s,scene);
   return;
  }
  if(!StoryRoomCleared(s,s.MapId))return;
  if(EpicQuests.IsQuestClear(layout.Quest) || EpicQuests.IsMapStep(layout.Quest)) {
   if(!CanCompleteStoryMap(s,layout))return;
   var before=s.Selected;
   var result=_store.FinishMapStep(before,s.MapId,layout.Quest);
   if(result==null)return;
   ApplyTicketRow(s,result.Row);
   await SendQuestInventoryChangesAsync(stream,s,before,result.Row);
   if(layout.Quest!=3692 || !await FinishStoryEventAsync(stream,s,3693)){
    await SendAsync(stream,s,0,342,QuestCatalog.Completed(result.Row),"sub-clear-snapshot342",compressed:true);
    await SendAsync(stream,s,0,21,Packets.QuestList(result.Row.Level,QuestCatalog.Available(result.Row, Activities)),"sub-clear-next21");
   }
  } else {
   if(layout.Target==0 || layout.Target!=s.MapId || !s.AcceptedQuests.Contains(layout.Quest)
       || !CanCompleteStoryMap(s,layout) || CharStore.WisdomReady(s.Selected,layout.Quest))return;
   var ready=_store.SetWisdomReady(s.Selected,layout.Quest,true);
   if(ready==null)return;
   ApplyTicketRow(s,ready);
  }
  await SendAsync(stream,s,0,561,Packets.ActiveQuestList(QuestCatalog.EffectiveAccepted(s.Selected,s.AcceptedQuests),s.Selected),"story-room561");
 }

 // CN100 reach-the-range steps on the normal level 1-100 story path.
 // Retry only a real six-byte C33, never a synthetic trigger for a walker.
 private static bool StoryWalkStep(uint id) => id is
  3156 or 3160 or 3162 or 3185 or 3218 or 3223 or 3224 or 3256 or 3278 or 3281 or 3332 or
  3672 or 3673 or 3677 or 3759 or 3832 or 3845 or 3860 or 3977 or 4828 or 4829 or
  6015 or 6022 or 6028 or 6039 or 6043 or 6301 or 6349 or 6359 or 6362 or
  12112 or 12121 or 12142 or 12151 or 12302 or 12312 or 12314 or 12350 or 12354 or
  12363 or 12364 or 12383 or 12385 or 12388 or 12392 or 12395 or 12399;

 private bool CanRetryStoryWalk(GameSession s,uint id) =>
  s.Phase=="Town" && CurrentPlayer(s) && s.Selected is {} row && s.AcceptedQuests.Contains(id) &&
  CharStore.GetAcceptedQuests(row).Contains(id) && !CharStore.GetCompletedQuests(row).Contains(id) &&
  QuestCatalog.CharacterEligible(row,id) && QuestCatalog.RequirementsMet(row,id) &&
  !CharStore.WisdomReady(row,id);

 private async Task RetryStoryWalkAsync(Stream stream,GameSession s){
  if(s.PendingStoryWalk is not {} pending)return;
  if(Environment.TickCount64-pending.Tick>2000 || s.Selected?.Id!=pending.Owner ||
     s.Town!=pending.Town || s.Area!=pending.Area || !CanRetryStoryWalk(s,pending.Quest)){
   s.PendingStoryWalk=null;
   return;
  }
  // A late C35/C623 must actually put this character in the PVF destination.
  if(!SirocoQuestChain.RangeReached(s,pending.Quest))return;
  s.PendingStoryWalk=null;
  var saved=_store.SetWisdomReady(s.Selected,pending.Quest,true);
  if(saved==null){
   await ActivityFeedbackAsync(stream,s,"主线 · 到达记录未能保存，请重新走入任务地点。");
   return;
  }
  ApplyTicketRow(s,saved);
  await SendAsync(stream,s,0,561,Packets.ActiveQuestList(
   QuestCatalog.EffectiveAccepted(saved,s.AcceptedQuests),saved),"story-walk-saved561");
  await ActivityTextAsync(stream,s,"主线 · 已到达任务地点，请按任务栏指引继续。");
 }

 private async Task HandleSirocoRangeAsync(Stream stream,GameSession s,uint quest,byte[] body){
  bool valid=CurrentPlayer(s) && body.Length==6 && body[0]==33 && body[1]==0 &&
      BitConverter.ToUInt16(body,2)==quest && body[4]==0 && body[5]==0;
  bool reached=valid && SirocoQuestChain.RangeReached(s,quest);
  if(valid && StoryWalkStep(quest)){
   if(reached && s.PendingStoryWalk?.Quest==quest)s.PendingStoryWalk=null;
   else if(!reached && CanRetryStoryWalk(s,quest))
    s.PendingStoryWalk=(s.Selected.Id,quest,s.Town,s.Area,Environment.TickCount64);
  }
  var row=reached ? _store.SetWisdomReady(s.Selected,quest,true) : null;
  if(row==null){await SendAsync(stream,s,1,33,Packets.Fail(7),"siroco-range-rejected33");return;}
  ApplyTicketRow(s,row);var ack=new List<byte>{1};Wire.PutU16(ack,(ushort)quest);Wire.PutU32(ack,0);
  await SendAsync(stream,s,1,33,ack.ToArray(),"siroco-range33");
  await SendAsync(stream,s,0,561,Packets.ActiveQuestList(QuestCatalog.EffectiveAccepted(row,s.AcceptedQuests),row),"siroco-range561");
 }
 private async Task<bool> HandleSirocoChainMoveAsync(Stream stream,GameSession s,byte[] body){
  var layout=s.ActiveDungeonRoute;if(layout==null||layout.Dungeon!=s.DungeonId)return false;
  if(!CurrentPlayer(s)||s.Phase!="Dungeon"||body.Length is not (64 or 100)||body[10]>1)return true;
  if(StoryScene.For(layout.Quest) is {Terminal:>0} &&
      (s.SettlementStarted||s.SettlementPublished||s.PlayerDead))return true;
  byte x=body[0],y=body[1],transition=0;SirocoQuestChain.Room target;
  if(body[10]==1){
   var here=SirocoQuestChain.CurrentRoom(layout,s);
   if(here==null||here.X!=x||here.Y!=y)return true;
   target=SirocoQuestChain.NextLayer(layout,here);
   if(target==null)return true;
   transition=(byte)(target.Layer?1:2);
  }
  else target=layout.Rooms.FirstOrDefault(r=>r.X==x&&r.Y==y&&!r.Layer);
  if(target==null || (target.Id==s.MapId &&
     !SirocoQuestChain.SameMapWarp(layout,SirocoQuestChain.CurrentRoom(layout,s),target)))return true;
  if(s.DungeonId==GatheringRun.Dungeon && s.Gathering?.CanMove(s,target)!=true){
    await SendAsync(stream,s,1,45,Packets.Fail(20),"gathering-room-denied45");return true;
  }
  if(AeternaStory.Linked(s.DungeonId)!=null && s.Expedition?.CanMove(s,target)!=true){
   await SendAsync(stream,s,1,45,Packets.Fail(20),"ilrustrea-room-denied45");return true;
  }
  if(NeoDimensionCN.Dungeon(s.DungeonId) && (!NeoUnlocked(s) || s.Neo?.CanMove(s,target)!=true)){
   await SendAsync(stream,s,1,45,Packets.Fail(20),"neo-room-denied45");return true;
  }
  if(AbaddonCN.Is(s.DungeonId) && (s.Abaddon?.CanMove(s,target)!=true ||
     (s.Abaddon is {Source.Deep:false} pit && pit.Depth>pit.Persisted && !await FinishAbaddonAsync(stream,s,false)))){
    await SendAsync(stream,s,1,45,Packets.Fail(20),"abaddon-room-denied45");return true;
  }
  if(DarkDimensionCN.Selectable(s.DungeonId) &&
     (s.DarkRun is not {} dark || !DarkActive(s,dark) || !dark.CanMove(s,target))){
    await SendAsync(stream,s,1,45,Packets.Fail(20),"dark-room-denied45");return true;
  }
  if(layout.Quest==0 && PalaceAndMines.Is(s.DungeonId) && !PalaceAndMines.CanMove(s,layout,target)){
    await SendAsync(stream,s,1,45,Packets.Fail(20),"palace-or-mine-room-denied45");return true;
  }
  if(Ekern.Is(s.DungeonId) && (s.EkernEntry==Guid.Empty || !Ekern.CanMove(s,layout,target))){
    await SendAsync(stream,s,1,45,Packets.Fail(20),"ekern-room-denied45");return true;
  }
  if(DazzlementCN.Handles(s.DungeonId) && s.Dazzle?.CanMove(s,target)!=true){
    await SendAsync(stream,s,1,45,Packets.Fail(20),"dazzlement-room45");return true;
  }
  if(Circulation.Is(s.DungeonId) && !Circulation.CanMove(s,layout,target)){
    await SendAsync(stream,s,1,45,Packets.Fail(20),"circulation-room-denied45");return true;
  }
  if(Sanctuary.Handles(s.DungeonId) && !await MoveSanctuaryAsync(stream,s,target)){
    await SendAsync(stream,s,1,45,Packets.Fail(20),"sanctuary-room-denied45");return true;
  }
  if(KurunCN.Is(s.DungeonId) && !KurunCN.CanMove(s,layout,target)){
    await SendAsync(stream,s,1,45,Packets.Fail(20),"kurun-room-denied45");return true;
  }
  if(StormLane.Is(s.DungeonId) && !StormLane.CanMove(s,layout,target)){
    await SendAsync(stream,s,1,45,Packets.Fail(20),"storm-room-denied45");return true;
  }
  var ruby03=RubyFloor03.Find(s);
  if(RubyFloor03.Managed(s.DungeonId) && ruby03?.CanMove(s,target)!=true){
   await SendAsync(stream,s,1,45,Packets.Fail(20),"ruby-room-denied45");return true;
  }
  if(!StoryRouteDoors.CanMove(s,layout,target)){
    await SendAsync(stream,s,1,45,Packets.Fail(20),"story-room-door-denied45");return true;
  }
  // 76131 is an empty scene room. 13099 is a must-be-destroyed object.
  // A repeat visit uses the persisted step, even when the per-run count is empty.
  if(TobyRoom(s) && !CharStore.GetCompletedQuests(s.Selected).Contains(3157u)){
    await SendAsync(stream,s,1,45,Packets.Fail(20),"toby-scene-pending45");
    await ActivityFeedbackAsync(stream,s,"请等托比的剧情结束，任务目标更新后再过门。");
    return true;
  }
  if(layout is {Quest:3627,Dungeon:516} && s.MapId==91734 && target.Id==91737 &&
     s.AcceptedQuests.Contains(3682u) && !CharStore.GetCompletedQuests(s.Selected).Contains(3682u)){
    await SendAsync(stream,s,1,45,Packets.Fail(20),"fairy-scene-pending45");
    await ActivityFeedbackAsync(stream,s,"请等精灵少女的剧情结束，任务目标更新后再过门。");
    return true;
  }
  if(!StoryFullClear.CanMove(s,target.Id)){
    await SendAsync(stream,s,1,45,Packets.Fail(20),"story-full-clear-denied45");return true;
  }
  if(s.DungeonId==CharStore.HopeDungeon){
    var changed=s.Hope?.Advance(_store,s,target,DateTimeOffset.UtcNow);
    if(changed==null){
      await SendAsync(stream,s,1,45,Packets.Fail(20),"hope-room-denied45");return true;
    }
    if(changed!=s.Selected){
      ApplyTicketRow(s,changed);
      await SendAsync(stream,s,0,36,FatiguePacketFor(s),"hope-fatigue36");
    }
  }
  if(s.DungeonId==CharStore.RevelationDungeon && !Revelation.CanMove(s,target)){
    await SendAsync(stream,s,1,45,Packets.Fail(20),"revelation-room-denied45");return true;
  }
  if(WatcherDungeons.Handles(s.DungeonId) && (WatcherGuestPending(s) || !WatcherDungeons.CanMove(s,target))){
    await SendAsync(stream,s,1,45,Packets.Fail(20),"watcher-room-denied45");return true;
  }
  s.MapId=target.Id;s.Room=Array.IndexOf(layout.Rooms,target);s.RoomKills.Clear();s.Phase="DungeonSelect";s.KilledByMap.TryGetValue(target.Id,out var killed);
  var packet=s.Expedition is {} expedition ? expedition.Map(s) : ruby03!=null ? ruby03.Map(target.Id,killed) : WatcherDungeons.Handles(s.DungeonId) ? WatcherRoomWithGuest(s,target.Id,killed) :
    layout.Quest==0 && transition==0 && s.DungeonId is (100000180u or 100000181u)
      ? await AssembleKnightVisitorAsync(s,target.Id,killed,()=>Packets.StartMap(target.Id,523124044u,killed))
      : Packets.StartMap(target.Id,523124044u,killed);
  if(layout.Dungeon==GatheringRun.Dungeon || layout.Quest!=0 || DarkDimensionCN.Selectable(layout.Dungeon) || StormLane.Is(layout.Dungeon) || PalaceAndMines.Is(layout.Dungeon)){packet[0]=target.X;packet[1]=target.Y;}
  packet[2]=transition;
  await SendAsync(stream,s,1,45,new byte[]{1},"siroco-chain-move45");await SendAsync(stream,s,0,29,RoomVisitPacket(s,packet),"siroco-chain-map29");return true;
 }
}
