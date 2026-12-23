using System;using System.Linq;using System.Collections.Generic;using System.Text.Json.Nodes;
namespace FreshRoot;
public sealed partial class CharStore {
 // PVF quest6404 [reward int data]: 490014161 x2. The old NPC completion path never awarded it.
 private static bool PlanGuideReward(CharRow row,uint quest,List<(int Slot,long ItemId,long Count)> inventory,List<(int Slot,long Item,long Count)> updates){
  if(quest!=6404)return true;
  if(JsonNode.Parse(row.StateJson)?["quest_reward_receipts"]?["6404"]?.GetValue<bool>()==true)return true;
  int index=inventory.FindIndex(i=>i.ItemId==490014161);int slot;long count;
  if(index>=0){var old=inventory[index];slot=old.Slot;count=checked(old.Count+2);inventory[index]=(slot,old.ItemId,count);}
  else{var range=CategoryRange(490014161);var used=inventory.Select(i=>i.Slot).ToHashSet();slot=range.Start==65?FirstFreeSlot(used,3,8):-1;if(slot<0)slot=FirstFreeSlot(used,range.Start,range.End);if(slot<0)return false;count=2;inventory.Add((slot,490014161,count));}
  updates.Add((slot,490014161,count));return true;
 }
 private static void MarkGuideReward(JsonObject state,uint quest){if(quest!=6404)return;var receipts=state["quest_reward_receipts"] as JsonObject??new JsonObject();receipts["6404"]=true;state["quest_reward_receipts"]=receipts;}
 public CharRow RepairMissingGuideReward(CharRow expected){
  if(expected==null||!GetCompletedQuests(expected).Contains(6404u)||JsonNode.Parse(expected.StateJson)?["quest_reward_receipts"]?["6404"]?.GetValue<bool>()==true)return expected;
  var inv=GetInventory(expected);var updates=new List<(int Slot,long Item,long Count)>();if(!PlanGuideReward(expected,6404,inv,updates)){_log.Write($"DIAG guide-reward-repair-pending char={expected.Id} quest=6404 full");return expected;}
  var state=JsonNode.Parse(WithInventory(expected.StateJson,inv))!.AsObject();MarkGuideReward(state,6404);var saved=CommitCharacterState(expected,state.ToJsonString());if(saved!=null)_log.Write($"DIAG guide-reward-repaired char={expected.Id} quest=6404 item=490014161 count=2");return saved??expected;
 }
}
