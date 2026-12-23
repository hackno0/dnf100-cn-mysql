using System;
using System.Linq;
using System.Text.Json.Nodes;
namespace FreshRoot;
public sealed partial class CharStore {
 public const uint EnlightenmentQuest=12313;
 public const long EnlightenmentItem=10313702;
 public static bool EnlightenmentEligible(CharRow row)=>row!=null&&row.Level>=100&&(GetGrowType(row)>>4)==2&&QuestCatalog.CharacterEligible(row,EnlightenmentQuest)&&GetCompletedQuests(row).Contains(12301u)&&QuestCatalog.RequirementsMet(row,EnlightenmentQuest)&&GetAcceptedQuests(row).Contains(EnlightenmentQuest)&&!GetCompletedQuests(row).Contains(EnlightenmentQuest);
 public static bool EnlightenmentReady(CharRow row){try{return JsonNode.Parse(row.StateJson)?["npc_quest_ready"]?["12313"]?.GetValue<bool>()==true;}catch{return false;}}
 public CharRow MeetEnlightenmentNpc(CharRow expected){
  if(!EnlightenmentEligible(expected))return null;if(EnlightenmentReady(expected))return expected;
  var root=JsonNode.Parse(expected.StateJson).AsObject();var flags=root["npc_quest_ready"] as JsonObject??new JsonObject();flags["12313"]=true;root["npc_quest_ready"]=flags;
  return CommitCharacterState(expected,root.ToJsonString());
 }
 public (CharRow Row,int Slot) FinishEnlightenmentScroll(CharRow expected){
  if(!EnlightenmentEligible(expected)||!EnlightenmentReady(expected))return(null,-1);
  var inventory=GetInventory(expected);
  var before=JsonNode.Parse(expected.StateJson)!.AsObject();
  var used=inventory.Select(x=>x.Slot).ToHashSet();
  int end=208+GetExpansionExtraSlots(expected);
  for(int at=177;at<=end;++at)if(LockedForCraft(before,at))used.Add(at);
  int slot=FirstFreeSlot(used,177,end);
  if(slot<0)return(null,-1);
  // PVF stackable type quest0, stack limit1: a reward is its own quest-bag row.
  inventory.Add((slot,EnlightenmentItem,1));var completed=GetCompletedQuests(expected).Concat(new uint[]{EnlightenmentQuest,6413}).Distinct().ToList();
  var active=GetAcceptedQuests(expected).Except(completed).ToList();
  var received=WriteReceivedItems(expected,expected.StateJson,inventory);
  if(received==null)return(null,-1);
  string state=WithCompletedQuests(WithAcceptedQuests(received,active),completed);
  var root=JsonNode.Parse(state)!.AsObject();
  (root["npc_quest_ready"] as JsonObject)?.Remove("12313");
  root["sp_spent"]=AwakeningSp.Reprice(expected);
  return(CommitAwakeningHandIn(expected,EnlightenmentQuest,root),slot);
 }
}
