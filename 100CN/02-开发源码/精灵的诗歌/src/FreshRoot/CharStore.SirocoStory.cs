using System;
using System.Linq;
using System.Text.Json.Nodes;
namespace FreshRoot;
public sealed partial class CharStore {
 public static bool SirocoStoryReady(CharRow row){try{return JsonNode.Parse(row.StateJson)?["story_map_ready"]?["12301"]?.GetValue<bool>()==true;}catch{return false;}}
 public CharRow SetSirocoStoryReady(CharRow expected,bool value){
  if(expected==null||!GetAcceptedQuests(expected).Contains(SirocoStory.Quest)||GetCompletedQuests(expected).Contains(SirocoStory.Quest))return null;
  var root=JsonNode.Parse(expected.StateJson).AsObject();var flags=root["story_map_ready"] as JsonObject??new JsonObject();flags["12301"]=value;root["story_map_ready"]=flags;
  return CommitCharacterState(expected,root.ToJsonString());
 }
 // Reaching the terminal is a scene action with no combat loot. Hand-in
 // still uses the same level-100 quest table as the following 12302/12314.
 public CharRow FinishSirocoStoryQuest(CharRow expected)
 {
  if(expected==null || !SirocoStoryReady(expected))return null;
  return FinishRegularQuest(expected,SirocoStory.Quest,ushort.MaxValue,handIn:true)?.Row;
 }
}
