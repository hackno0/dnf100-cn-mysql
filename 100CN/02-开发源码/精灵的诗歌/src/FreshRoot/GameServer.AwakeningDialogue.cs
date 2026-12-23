using System;
using System.IO;
using System.Collections.Generic;
using System.Threading.Tasks;
namespace FreshRoot;
public sealed partial class GameServer {
 // Actual C36 trace: enter the dedicated Memory scene at town82/area0.
 // Returning to ordinary Chronos22/4 must not count as meeting episode Roy.
 private static bool AtAwakeningRoy(GameSession s)=>s.Phase=="Town"&&s.Town==82&&s.Area==0&&s.Selected!=null&&s.Account==s.Selected.AccountId;
 // Once the end of the trial has been saved the player can still
 // report it from town after returning or reconnecting.
 private static bool CanReportAwakeningTrial(GameSession s) =>
    (s.Phase=="Town" || (s.Phase=="Dungeon" && s.DungeonId==AwakeningTrial.Dungeon)) &&
    AwakeningDialogue.Eligible(s.Selected,6422) && AwakeningDialogue.Ready(s.Selected,6422);
 private async Task HandleRoyDialogueAsync(Stream stream,GameSession s,uint quest,byte[] body){
  bool valid=body.Length is 6 or 7&&body[^1]==0&&(body.Length==6?body[4]<=1:body[4] is 0 or 16 or 32&&body[5]<=1);
  var row=!valid || !CurrentPlayer(s) ? null :
     quest==6422 ? (CanReportAwakeningTrial(s) ? s.Selected : null) :
     AtAwakeningRoy(s) ? _store.MeetAwakeningRoy(s.Selected,quest) : null;
  if(row==null){await SendAsync(stream,s,1,33,Packets.Fail(7),"roy-dialogue33-rejected");return;}
  ApplyTicketRow(s,row);var ack=new List<byte>{1};Wire.PutU16(ack,(ushort)quest);Wire.PutU32(ack,AwakeningDialogue.Remaining(row,quest));
  await SendAsync(stream,s,1,33,ack.ToArray(),"roy-dialogue33");
  await SendAsync(stream,s,0,561,Packets.ActiveQuestList(QuestCatalog.EffectiveAccepted(row,s.AcceptedQuests),row),"roy-dialogue561");
  _log.Write($"DIAG awakening-roy-dialogue char={row.Id} quest={quest} remaining=0 town={s.Town} area={s.Area}");
 }
 private async Task FinishRoyDialogueAsync(Stream stream,GameSession s,uint quest,byte[] body){
  bool valid=body.Length==10&&BitConverter.ToUInt16(body,0)==34&&BitConverter.ToUInt16(body,2)==quest&&(BitConverter.ToUInt16(body,4) is 0 or ushort.MaxValue)&&BitConverter.ToUInt16(body,6)<=1&&(BitConverter.ToUInt16(body,8) is 0 or ushort.MaxValue);
  bool allowed=valid && CurrentPlayer(s) &&
     (quest==6422 ? CanReportAwakeningTrial(s) : AtAwakeningRoy(s));
  var before=s.Selected;
  var result=allowed ? _store.FinishAwakeningRoy(before,quest) : (Row:(CharRow)null,Slot:-1,Remaining:0L);
  if(result.Row==null){await SendAsync(stream,s,1,34,Packets.Fail(7),"roy-finish34-rejected");return;}
  ApplyTicketRow(s,result.Row);if(result.Slot>=0)await SendAsync(stream,s,0,14,Packets.UpdateItem14(result.Slot,result.Remaining>0?CharStore.EnlightenmentItem:uint.MaxValue,result.Remaining),"roy-scroll-consume14");
  int gold=CharStore.GetGold(result.Row);
  if(gold!=CharStore.GetGold(before))
   await SendAsync(stream,s,0,14,Packets.GoldWallet14((uint)gold),"roy-wallet14");
  var ack=new List<byte>{1};Wire.PutU16(ack,(ushort)quest);ack.Add(0);Wire.PutU32(ack,0);
  if(quest==6423){
   await SendAsync(stream,s,0,2,UserInfo637For(s,2),"third-awakening-summary2");
   await SendAsync(stream,s,0,2,TownUserInfo549For(s),"third-awakening-details2");
   await SendAsync(stream,s,0,19,SkillPacketFor(s),"third-awakening-skills19");
   ack.Add(0);ack.Add(2);ack.Add(3);var skills=SkillList(s);
   for(int preset=0;preset<2;preset++){ack.Add(checked((byte)skills.Count));foreach(var skill in skills){ack.Add((byte)skill.Slot);Wire.PutU16(ack,(ushort)skill.Skill);ack.Add((byte)skill.Level);}}
  }else ack.AddRange(new byte[3]);
  await SendAsync(stream,s,1,34,ack.ToArray(),"roy-finish34");
  await SendQuestSnapshotAsync(stream, s, result.Row, Packets.ActiveQuestList(QuestCatalog.EffectiveAccepted(result.Row,s.AcceptedQuests),result.Row),
      "roy-active561", "roy-completed342");
  await SendAsync(stream,s,0,21,Packets.QuestList(result.Row.Level,QuestCatalog.Available(result.Row, Activities)),"roy-next21");
 }
}
