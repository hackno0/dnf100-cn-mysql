using System;
using System.IO;
using System.Linq;
using System.Collections.Generic;
using System.Threading.Tasks;
namespace FreshRoot;
public sealed partial class GameServer {
 private static void ApplyTicketRow(GameSession s,CharRow row) {
  s.Selected=row;int index=s.Roster.FindIndex(c=>c.Id==row.Id);if(index>=0)s.Roster[index]=row;
  s.AcceptedQuests.Clear();s.AcceptedQuests.AddRange(CharStore.GetAcceptedQuests(row));
 }
 private async Task SendQuestCharacterStateAsync(Stream stream, GameSession s) {
  // Mode1 does not contain the career/awakening byte: Mode0 must precede it.
  await SendAsync(stream,s,0,2,UserInfo637For(s,2),"ticket-state-summary2");
  await SendAsync(stream,s,0,2,TownUserInfo549For(s),"ticket-state-details2");
  foreach(var wt in CharStore.GetWornTalismans(s.Selected))
   await SendAsync(stream,s,0,14,TalismanWorn14(wt),"ticket-talisman-worn14");
  await SendAsync(stream,s,0,19,SkillPacketFor(s),"ticket-state-skills19");
 }
 private void AppendAwakeningState(List<byte> ack, GameSession s, int stage) =>
  AppendSkillReward(ack, s, 2, (byte)stage);
 private void AppendSkillReward(List<byte> ack, GameSession s, byte kind, byte state) {
  var skills=SkillList(s);
  ack.Add(0);ack.Add(kind);ack.Add(state);
  for(int preset=0;preset<2;preset++){
   ack.Add(checked((byte)skills.Count));
   foreach(var skill in skills.OrderBy(x=>x.Skill)){
    ack.Add((byte)skill.Slot);Wire.PutU16(ack,(ushort)skill.Skill);ack.Add((byte)skill.Level);
   }
  }
 }
 private async Task ProjectCompletionTicketsAsync(Stream stream,GameSession s,IReadOnlyList<uint> completedEvents) {
  await SendQuestCharacterStateAsync(stream,s);
  // Native ACK34 kind2 activates awakening state in the player's skill UI.
  // Mode0 only refreshing the actor and a generic completion ACK are insufficient.
  int stage=CharStore.GetGrowType(s.Selected)>>4;
  var awakening=AwakeningProfiles.Get(s.Selected.Job,CharStore.GetGrowType(s.Selected)&15,stage);
  uint terminal=AwakeningProfiles.CompletedTerminal(s.Selected,awakening);
  if(terminal!=0&&stage is >=1 and <=2) {
   var ack=new List<byte>{1};Wire.PutU16(ack,(ushort)terminal);ack.Add(0);Wire.PutU32(ack,0);
   AppendAwakeningState(ack, s, stage);
   await SendAsync(stream,s,1,34,ack.ToArray(),"ticket-awakening-skill-state34");
  }
  foreach(uint quest in completedEvents.Distinct().Where(q=>q!=terminal && CharStore.GetCompletedQuests(s.Selected).Contains(q))) {
   var ack=new List<byte>{1};Wire.PutU16(ack,(ushort)quest);ack.Add(0);Wire.PutU32(ack,0);ack.AddRange(new byte[3]);
   await SendAsync(stream,s,1,34,ack.ToArray(),"ticket-state-quest-clear34");
  }
  await SendQuestSnapshotAsync(stream, s, s.Selected, Packets.ActiveQuestList(QuestCatalog.EffectiveAccepted(s.Selected,s.AcceptedQuests),s.Selected),
      "ticket-state-active561", "ticket-state-completed342");
  await SendAsync(stream,s,0,21,Packets.QuestList(s.Selected.Level,QuestCatalog.Available(s.Selected, Activities)),"ticket-state-available21");
  s.TicketProjectionCharacter=s.Selected.Id;
 }
 private async Task ReconcileTicketProjectionAsync(Stream stream,GameSession s,ushort op) {
  if(op is not (1715 or 485 or 29 or 31) || s.Phase!="Town" || s.Selected==null || s.Account!=s.Selected.AccountId || s.TicketProjectionCharacter==s.Selected.Id)return;
  var before=_store.FindCharacter(s.Selected.Id);if(before==null)return;
  var complete=CharStore.GetCompletedQuests(before);
  var events=AwakeningProfiles.SlotChains.Where(c=>complete.Contains(c[1])).SelectMany(c=>c).ToArray();
  if((CharStore.GetGrowType(before)>>4)==0&&events.Length==0){s.TicketProjectionCharacter=before.Id;return;}
  var updated=_store.ReconcileCompletionTickets(before);if(updated==null)return;
  ApplyTicketRow(s,updated);await ProjectCompletionTicketsAsync(stream,s,events);
 }
}
