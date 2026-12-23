using System.Text.Json.Nodes;
namespace FreshRoot;
public sealed partial class CharStore {
 public static bool GhostHuntReady(CharRow row) {
  try { return JsonNode.Parse(row.StateJson)?["quest_hunt_ready"]?["5154"]?.GetValue<bool>() == true; } catch { return false; }
 }
 public CharRow MarkGhostHunt(string account,int id,bool readyValue=true) => MutateState(account,id,st=>{
  var root=JsonNode.Parse(st).AsObject();var ready=root["quest_hunt_ready"] as JsonObject ?? new JsonObject();
  ready["5154"]=readyValue;root["quest_hunt_ready"]=ready;return root.ToJsonString();
 });
}
