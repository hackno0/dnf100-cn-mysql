using System;
using System.Linq;
using System.Collections.Generic;
using System.Text.Json.Nodes;
namespace FreshRoot;
public static class AwakeningDialogue {
 public static bool Handles(uint quest)=>quest is >=6420 and <=6423;
 public static bool Ready(CharRow row,uint quest){try{return JsonNode.Parse(row.StateJson)?["npc_quest_ready"]?[quest.ToString()]?.GetValue<bool>()==true;}catch{return false;}}
 internal static int ScrollSlot(CharRow row){
  if(row==null)return -1;
  var inv=CharStore.GetInventory(row);
  // Old builds could place a scroll above the unlocked limit. Let an
  // existing scroll be handed in, but never deduct from a locked stack.
  return inv.Where(i=>i.ItemId==CharStore.EnlightenmentItem && i.Count>0 && i.Slot is >=177 and <=232 &&
   !CharStore.LockedInBag(row,i.Slot) && inv.Count(v=>v.Slot==i.Slot)==1).Select(i=>i.Slot).DefaultIfEmpty(-1).First();
 }
 public static bool HasScroll(CharRow row)=>ScrollSlot(row)>=0;
 public static uint Remaining(CharRow row,uint quest)=>quest==6420?(HasScroll(row)?0u:1u)|(Ready(row,quest)?0u:512u):Ready(row,quest)?0u:1u;
 public static bool Eligible(CharRow row,uint quest)=>Handles(quest)&&row!=null&&row.Level>=100&&(CharStore.GetGrowType(row)>>4)==2&&QuestCatalog.CharacterEligible(row,quest)&&CharStore.GetAcceptedQuests(row).Contains(quest)&&!CharStore.GetCompletedQuests(row).Contains(quest)&&QuestCatalog.RequirementsMet(row,quest);
}
public sealed partial class CharStore {
 public CharRow MeetAwakeningRoy(CharRow expected,uint quest){
  if(quest==6422||!AwakeningDialogue.Eligible(expected,quest)||quest==6420&&!AwakeningDialogue.HasScroll(expected))return null;
  if(AwakeningDialogue.Ready(expected,quest))return expected;
  var root=JsonNode.Parse(expected.StateJson).AsObject();var flags=root["npc_quest_ready"] as JsonObject??new JsonObject();flags[quest.ToString()]=true;root["npc_quest_ready"]=flags;return CommitCharacterState(expected,root.ToJsonString());
 }
 public CharRow MarkAwakeningTrialComplete(CharRow expected){
  if(!AwakeningDialogue.Eligible(expected,6422))return null;if(AwakeningDialogue.Ready(expected,6422))return expected;
  var root=JsonNode.Parse(expected.StateJson).AsObject();var flags=root["npc_quest_ready"] as JsonObject??new JsonObject();flags["6422"]=true;root["npc_quest_ready"]=flags;return CommitCharacterState(expected,root.ToJsonString());
 }
 // 12313 places its scroll and 6420 consumes it in the caller. Keep the
 // specialized skill/scroll logic but use the same CN100 wallet and capped
 // quest EXP transaction as an ordinary hand-in. Never pay the cascade 6413.
 private CharRow CommitAwakeningHandIn(CharRow before,uint quest,JsonObject root){
  var plan=QuestRewards.Resolve(before,quest,ushort.MaxValue);
  if(plan is not {} reward)return null;
  int gold=GetGold(before);
  if(reward.Gold>int.MaxValue-gold)return null;
  if(reward.Gold!=0)root["gold"]=gold+(int)reward.Gold;
  uint xp=GrowthContractExp(before,reward.Exp,quest:true);
  string state=root.ToJsonString();
  return CommitWithPassFact(before,13,1,()=>CommitQuestAndAdventure(before,state,before.Level,xp,quest,0));
 }
 public (CharRow Row,int Slot,long Remaining) FinishAwakeningRoy(CharRow expected,uint quest){
  if(!AwakeningDialogue.Eligible(expected,quest)||AwakeningDialogue.Remaining(expected,quest)!=0)return(null,-1,0);
  var inventory=GetInventory(expected);int slot=-1;long remaining=0;
  if(quest==6420){
   slot=AwakeningDialogue.ScrollSlot(expected);
   int index=inventory.FindIndex(i=>i.Slot==slot && i.ItemId==EnlightenmentItem && i.Count>0);
   if(index<0)return(null,-1,0);
   remaining=inventory[index].Count-1;
   if(remaining>0)inventory[index]=(slot,EnlightenmentItem,remaining);
   else inventory.RemoveAt(index);
  }
  var done=GetCompletedQuests(expected).Append(quest).Distinct().ToList();
  var active=GetAcceptedQuests(expected).Except(done).ToList();
  string state=WithCompletedQuests(WithAcceptedQuests(WithInventory(expected.StateJson,inventory),active),done);
  var root=JsonNode.Parse(state)!.AsObject();
  if(slot>=0 && remaining==0 && !ClearBagPosition(root,expected,slot,false))return(null,-1,0);
  (root["npc_quest_ready"] as JsonObject)?.Remove(quest.ToString());
  if(quest==6423)ApplyThirdAwakening(expected,root);
  return(CommitAwakeningHandIn(expected,quest,root),slot,remaining);
 }
 // 普通交付和明确勾选觉醒的 GM 预览、提交共用职业阶段与技能处理。
 // 卷轴消耗、任务奖励和进度提交留在各自入口。
 private static void ApplyThirdAwakening(CharRow expected,JsonObject root){
   byte oldGrow=GetGrowType(expected);
   if(expected.Level<100 || (oldGrow>>4)!=2)
    throw new InvalidOperationException("需先达到 100 级并完成二次觉醒。");
   var floors=StartingSkills(expected.Job,oldGrow,expected.Level);
   var skills=GetSkills(expected);
   bool discount=AwakeningSp.Enabled(expected);
   long refund=0;
   foreach(int id in AwakeningRetiredSkills.For(expected.Job))if(skills.Remove(id,out var old)){
    var def=SkillBranches.Get(expected.Job,id,oldGrow);
    if(def!=null&&!def.UsesTp)
     for(int rank=floors.GetValueOrDefault(id).Level+1;rank<=old.Level;rank++)
      refund+=AwakeningSp.Cost(discount,expected.Job,id,def,rank);
   }
   WriteSkills(root,skills,GetSpSpent(expected)-refund);
   byte grow=(byte)((oldGrow&15)|48);
   GrantGrowthSkills(root,expected.Job,oldGrow,expected.Level,grow,expected.Level);
   root["grow_type"]=grow;
 }
}
