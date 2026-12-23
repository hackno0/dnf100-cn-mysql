using System;
using System.Linq;
using System.Text.Json.Nodes;
namespace FreshRoot;
public sealed partial class CharStore {
 public (CharRow Row,long Remaining) CommitCompletionTicket(CharRow expected,int slot,long ticket,uint[] quests,int slotBit,byte? grow) {
  if(expected==null || slot<3 || quests==null || quests.Length==0 || LockedInBag(expected,slot) ||
     !CompletionTickets.Active.TryGetValue(ticket,out var rule) || expected.Level<rule.Level ||
     slotBit!=rule.SlotBit || !AllowedBagPosition(expected,ticket,slot)) return(null,0);
  // The store also serves the adventure shop. Recheck the exact native route
  // here so a different handler cannot spend a ticket on the wrong objective.
  if(rule.Stage==0) {
   if(grow.HasValue || !quests.SequenceEqual(rule.Quests))return(null,0);
  } else {
   byte current=GetGrowType(expected);
   var profile=AwakeningProfiles.Get(expected.Job,current&15,rule.Stage);
   if(profile==null || expected.Level<profile.MinLevel || (current>>4)+1!=rule.Stage ||
      grow!=((current&15)|(rule.Stage<<4)) ||
      !quests.SequenceEqual(AwakeningProfiles.TicketRoute(expected,profile)))return(null,0);
  }
  var inv=GetInventory(expected);
  int index=inv.FindIndex(i=>i.Slot==slot && i.ItemId==ticket && i.Count>0);
  if(index<0 || inv.Count(i=>i.Slot==slot)!=1) return(null,0);
  if(AdventureRules.Product(ticket) is {} product &&
     (inv[index].Count!=1 || !AdventureItemUsable(expected,slot,product)))return(null,0);
  var completed=GetCompletedQuests(expected);
  if(completed.Contains(quests[^1]) || (GetEquipSlotStat(expected)&slotBit)!=0)return(null,0);
  var root=JsonNode.Parse(expected.StateJson)!.AsObject();
  long remaining=inv[index].Count-1;
  if(remaining>0) inv[index]=(slot,ticket,remaining);
  else {
   inv.RemoveAt(index);
   if(!ClearBagPosition(root,expected,slot,false))return(null,0);
  }
  if(grow.HasValue){
   byte old=GetGrowType(expected);
   if((old&15)!=(grow.Value&15) || (old>>4)+1!=(grow.Value>>4))return(null,0);
   GrantGrowthSkills(root,expected.Job,old,expected.Level,grow.Value,expected.Level);
   root["grow_type"]=grow.Value;
  }
  var complete=completed.Concat(quests).Distinct().ToList();
  var accepted=GetAcceptedQuests(expected).Except(complete).ToList();
  string state=WithCompletedQuests(WithAcceptedQuests(WithInventory(root.ToJsonString(),inv),accepted),complete);
  if(slotBit!=0)state=WithEquipSlotStat(state,GetEquipSlotStat(expected)|slotBit);
  if(MonthlyCashItem(ticket) && !MonthlyMachineCurrent(expected))return(null,0);
  // Different native item actions share this one consumption. Login
  // reconciliation has a separate path and must not count a second use.
  int newlyCompleted=complete.Except(completed).Count();
  return(CommitWithPassFact(expected,13,newlyCompleted,()=>CommitCharacterState(expected,state)),remaining);
 }
 public CharRow ReconcileCompletionTickets(CharRow expected) {
  // The grow stage alone does not prove that alternate story paths were played.
  // Both ticket use and a normal hand-in already store the actual quest IDs.
  var complete=GetCompletedQuests(expected);
  var slots=GetEquipSlotStat(expected);
  foreach(var chain in AwakeningProfiles.SlotChains)if(complete.Contains(chain[1])){
   slots |= QuestCatalog.EquipSlotBit(chain[1]);
  }
  var accepted=GetAcceptedQuests(expected).Except(complete).ToList();
  var skills=GetSkills(expected);SkillBranches.Grant(skills,GetGrowType(expected),expected.Level,expected.Job);
  string state=WithSkillsAndSpSpent(WithCompletedQuests(WithAcceptedQuests(expected.StateJson,accepted),complete),skills,GetSpSpent(expected));
  if(slots!=GetEquipSlotStat(expected))state=WithEquipSlotStat(state,slots);
  return state==expected.StateJson?expected:CommitCharacterState(expected,state);
 }
}
