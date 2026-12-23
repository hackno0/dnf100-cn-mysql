using System;
using System.Linq;
using System.Collections.Generic;
using System.Text.Json;
using System.Text.Json.Nodes;
namespace FreshRoot;
public static class NpcQuests {
 public sealed record Definition(uint Id,string Type,int[] Data);
 private static readonly Lazy<Dictionary<uint,Definition>> Catalog=new(()=>{
  var a=typeof(NpcQuests).Assembly;using var f=a.GetManifestResourceStream(a.GetManifestResourceNames().Single(n=>n.EndsWith("npc-quests.json")));
  var table=JsonSerializer.Deserialize<Definition[]>(f).ToDictionary(q=>q.Id);
  foreach(uint id in NeoDimensionCN.Quests)
   table.TryAdd(id,new(id,"`[meet npc]`",[id==8891 ? 400001346 : 400001345]));
  return table;
 });
 public static bool Handles(uint id)=>Catalog.Value.ContainsKey(id);
 // Both meet formats end in a destination NPC, after any item/count pairs.
 internal static int Destination(uint id) =>
  Catalog.Value.TryGetValue(id,out var q) && q.Data is { Length: > 0 } ? q.Data[^1] : -1;
 // A stale active branch must neither issue another reinforcement token
 // nor consume the one obtained for the actual alliance.
 private static bool StoryRoute(CharRow row,uint id) => id switch {
  3923 or 3924 or 3925 => row!=null && row.Level>=86 && QuestCatalog.RequirementsMet(row,id),
  4844 or 4845 or 4846 or 4852 or 4853 or 4854 =>
    row!=null && row.Level>=89 && QuestCatalog.RequirementsMet(row,id),
  12143 => row!=null && row.Level>=97 && QuestCatalog.RequirementsMet(row,id),
  _ => true
 };
 public static bool Eligible(CharRow row,uint id){
  if(row==null||!Handles(id)||!QuestCatalog.CharacterEligible(row,id)||!FactionQuests.CanProgress(row,id)||!StoryRoute(row,id))return false;
  var active=CharStore.GetAcceptedQuests(row);
  var done=CharStore.GetCompletedQuests(row);
  return active.Contains(id)&&!done.Contains(id)&&EpicQuests.CanUseStep(id,active,done);
 }
 public static uint Remaining(CharRow row,uint id){
  if(!FactionQuests.CanProgress(row,id)||!StoryRoute(row,id))return 1;
  // A saved dialogue cannot stand in for Arthur's actual quest chain.
  if(id is 8672 or 8925 or 8935 && (row==null || row.Level<95 || !QuestCatalog.RequirementsMet(row,id)))return 1;
  var q=Catalog.Value[id];int count=(q.Data.Length-1)/2;uint mask=0;
  long missing=0;for(int i=0;i<count;i++)missing+=Math.Max(0,q.Data[i*2+1]-QuestCollectionDrops.Held(row,q.Data[i*2]));mask=(uint)Math.Min(511,missing);
  if(!AwakeningDialogue.Ready(row,id))mask|=1u<<(count==0?0:9);
  return mask;
 }
 public static int[] Items(uint id)=>Catalog.Value[id].Data.SkipLast(1).ToArray();
}
public sealed partial class CharStore {
 public CharRow MeetQuestNpc(CharRow row,uint id){
  if(!NpcQuests.Eligible(row,id))return null;
  if(AwakeningDialogue.Ready(row,id))return row;
  var root=JsonNode.Parse(row.StateJson).AsObject();
  if(root["npc_quest_ready"] is not JsonObject)root["npc_quest_ready"]=new JsonObject();
  root["npc_quest_ready"][id.ToString()]=true;
  return CommitCharacterState(row,root.ToJsonString());
 }
 public CharRow ResetQuestNpc(CharRow row,uint id){
  var root=JsonNode.Parse(row.StateJson).AsObject();(root["npc_quest_ready"] as JsonObject)?.Remove(id.ToString());return CommitCharacterState(row,root.ToJsonString());
 }
}
