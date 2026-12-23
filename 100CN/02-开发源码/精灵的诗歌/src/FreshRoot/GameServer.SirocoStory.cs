using System;
using System.IO;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
namespace FreshRoot;
public sealed partial class GameServer {
 private async Task<bool> HandleSirocoStoryDeathAsync(Stream stream,GameSession s,byte[] body){
  if(s.DungeonId!=SirocoStory.Dungeon||s.MapId!=SirocoStory.Map)return false;
  // All other placements are team0 friends. They never grant combat loot/EXP
  // and must not gate the cinematic's dummy DESTROY terminal.
  if(s.Phase!="Dungeon"||s.Selected==null||s.Account!=s.Selected.AccountId||!s.AcceptedQuests.Contains(SirocoStory.Quest)||!SirocoStory.TerminalReport(body)){
   _log.Write($"DIAG siroco-story-report-ignored char={s.Selected?.Id} bytes={body.Length}");return true;
  }
  if(s.Op31Sent||s.KilledByMap.TryGetValue(s.MapId,out var previous)&&previous.Contains(SirocoStory.Terminal))return true;
  var updated=_store.SetSirocoStoryReady(s.Selected,true);if(updated==null)return true;ApplyTicketRow(s,updated);
  if(!s.KilledByMap.TryGetValue(s.MapId,out var killed))s.KilledByMap[s.MapId]=killed=new HashSet<uint>();killed.Add(SirocoStory.Terminal);
  s.RoomKills.Add(SirocoStory.Terminal);s.Op31Sent=true;s.SettlementStarted=true;
  var death=new List<byte>();Wire.PutU16(death,SirocoStory.Terminal);Wire.PutU32(death,0);death.Add(255);Wire.PutU16(death,0);
  await SendAsync(stream,s,0,38,death.ToArray(),"siroco-story-terminal38");
  await SendAsync(stream,s,0,561,Packets.ActiveQuestList(QuestCatalog.EffectiveAccepted(s.Selected,s.AcceptedQuests),s.Selected),"siroco-story-ready561");
  await SendAsync(stream,s,0,115,new byte[]{1,1,(byte)(SirocoStory.Terminal&255),(byte)(SirocoStory.Terminal>>8)},"siroco-story-confirm115");
  await SendAsync(stream,s,0,31,new byte[1],"siroco-story-clear31");
  _log.Write($"DIAG siroco-story-terminal char={s.Selected.Id} quest=12301 map={s.MapId} no-combat-rewards");return true;
 }
 private async Task FinishSirocoStoryQuestAsync(Stream stream,GameSession s){
  var row=s.Selected!=null&&s.Account==s.Selected.AccountId?_store.FinishSirocoStoryQuest(s.Selected):null;
  if(row==null){await SendAsync(stream,s,1,34,Packets.Fail(7),"siroco-story-finish-rejected34");return;}
  var before=s.Selected;
  ApplyTicketRow(s,row);
  await SendQuestInventoryChangesAsync(stream,s,before,row);
  var ack=new List<byte>{1};Wire.PutU16(ack,(ushort)SirocoStory.Quest);ack.Add(0);Wire.PutU32(ack,0);ack.AddRange(new byte[3]);
  await SendAsync(stream,s,1,34,ack.ToArray(),"siroco-story-finish34");
  await SendQuestSnapshotAsync(stream, s, row, Packets.ActiveQuestList(s.AcceptedQuests,row),
      "siroco-story-active561", "siroco-story-completed342");
  await SendAsync(stream,s,0,21,Packets.QuestList(row.Level,QuestCatalog.Available(row, Activities)),"siroco-story-next21");
 }
}
