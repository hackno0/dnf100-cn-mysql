using System;
using System.IO;
using System.Collections.Generic;
using System.Threading.Tasks;
namespace FreshRoot;
public sealed partial class GameServer {
 private async Task HandleEnlightenmentNpcAsync(Stream stream,GameSession s,byte[] body){
  bool request=body.Length is 6 or 7&&body[0]==33&&body[1]==0&&BitConverter.ToUInt16(body,2)==CharStore.EnlightenmentQuest&&body[^1]==0&&(body.Length==6?body[4]<=1:body[4]==0&&body[5]<=1);
  // NPC 100000263 belongs to the memory scene. Its original terminal
  // records the ready receipt; a later town dialogue may only retry it.
  var updated=request&&CurrentPlayer(s)&&CharStore.EnlightenmentReady(s.Selected)&&
      (s.Phase=="Town"||s.Phase=="Dungeon"&&EnlightenmentScene.IsCurrent(s))?_store.MeetEnlightenmentNpc(s.Selected):null;
  if(updated==null){await SendAsync(stream,s,1,33,Packets.Fail(7),"scroll-npc33-rejected");return;}
  ApplyTicketRow(s,updated);var ack=new List<byte>{1};Wire.PutU16(ack,(ushort)CharStore.EnlightenmentQuest);Wire.PutU32(ack,0);
  await SendAsync(stream,s,1,33,ack.ToArray(),"scroll-npc33");
  await SendAsync(stream,s,0,561,Packets.ActiveQuestList(QuestCatalog.EffectiveAccepted(updated,s.AcceptedQuests),updated),"scroll-npc-ready561");
 }
 private async Task FinishEnlightenmentScrollAsync(Stream stream,GameSession s,byte[] body){
  // Native completion: opcode/id, selection, multiplier, tail (five U16).
  bool request=body.Length==10&&BitConverter.ToUInt16(body,0)==34&&BitConverter.ToUInt16(body,2)==CharStore.EnlightenmentQuest&&(BitConverter.ToUInt16(body,4) is 0 or ushort.MaxValue)&&BitConverter.ToUInt16(body,6)<=1&&(BitConverter.ToUInt16(body,8) is 0 or ushort.MaxValue);
  var result=request&&(s.Phase=="Town"||s.Phase=="Dungeon"&&EnlightenmentScene.IsCurrent(s)&&CharStore.EnlightenmentReady(s.Selected))&&s.Selected!=null&&s.Account==s.Selected.AccountId?_store.FinishEnlightenmentScroll(s.Selected):(Row:(CharRow)null,Slot:-1);
  if(result.Row==null){await SendAsync(stream,s,1,34,Packets.Fail(7),"scroll-finish34-rejected");return;}
  ApplyTicketRow(s,result.Row);
  await SendAsync(stream,s,0,14,Packets.UpdateItem14(result.Slot,CharStore.EnlightenmentItem,1),"scroll-reward14");
  foreach(ushort quest in new ushort[]{12313,6413}){var ack=new List<byte>{1};Wire.PutU16(ack,quest);ack.Add(0);Wire.PutU32(ack,0);ack.AddRange(new byte[3]);await SendAsync(stream,s,1,34,ack.ToArray(),"scroll-finish34");}
  await SendLevelUpSkillsAsync(stream,s);
  await SendQuestSnapshotAsync(stream, s, result.Row, Packets.ActiveQuestList(QuestCatalog.EffectiveAccepted(result.Row,s.AcceptedQuests),result.Row),
      "scroll-active561", "scroll-completed342");
  await SendAsync(stream,s,0,21,Packets.QuestList(result.Row.Level,QuestCatalog.Available(result.Row, Activities)),"scroll-next21");
  _log.Write($"DIAG enlightenment-scroll char={result.Row.Id} quest=12313 reward=10313702 slot={result.Slot} cascade=6413");
 }
}
