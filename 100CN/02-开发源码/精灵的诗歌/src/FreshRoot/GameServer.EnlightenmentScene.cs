using System;
using System.IO;
using System.Collections.Generic;
using System.Threading.Tasks;
namespace FreshRoot;
public static class EnlightenmentScene {
 public const uint Dungeon=100000175,Map=100000443;
 public static uint Destination(CharRow row,uint requested)=>requested is 100000325 or Dungeon&&CharStore.EnlightenmentEligible(row)?Dungeon:requested;
 public static bool IsCurrent(GameSession s)=>s.DungeonId==Dungeon&&s.MapId==Map;
}
public sealed partial class GameServer {
 private async Task<bool> HandleEnlightenmentSceneDeathAsync(Stream stream,GameSession s,byte[] body){
  if(!EnlightenmentScene.IsCurrent(s))return false;
  if(s.Phase!="Dungeon"||s.Selected==null||s.Account!=s.Selected.AccountId||!SirocoStory.TerminalReport(body)||!CharStore.EnlightenmentEligible(s.Selected))return true;
  if(s.Op31Sent)return true;
  var row=_store.MeetEnlightenmentNpc(s.Selected);if(row==null)return true;ApplyTicketRow(s,row);
  if(!s.KilledByMap.TryGetValue(s.MapId,out var killed))s.KilledByMap[s.MapId]=killed=new HashSet<uint>();killed.Add(402);
  s.RoomKills.Add(402);s.Op31Sent=true;s.SettlementStarted=true;
  var death=new List<byte>();Wire.PutU16(death,402);Wire.PutU32(death,0);death.Add(255);Wire.PutU16(death,0);
  await SendAsync(stream,s,0,38,death.ToArray(),"scroll-scene-terminal38");
  await SendAsync(stream,s,0,561,Packets.ActiveQuestList(QuestCatalog.EffectiveAccepted(row,s.AcceptedQuests),row),"scroll-scene-ready561");
  await SendAsync(stream,s,0,115,new byte[]{1,1,146,1},"scroll-scene-confirm115");
  await SendAsync(stream,s,0,31,new byte[1],"scroll-scene-clear31");
  _log.Write($"DIAG scroll-scene-ready char={row.Id} map={s.MapId} quest=12313 cinematic=13803");return true;
 }
}
