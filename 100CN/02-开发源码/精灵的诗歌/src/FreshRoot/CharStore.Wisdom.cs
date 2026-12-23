using System.Linq;
using System.Text.Json.Nodes;
namespace FreshRoot;
public sealed partial class CharStore {
 public static bool WisdomQuest(uint quest)=>quest is 12122 or 12174 or 12176 or 12177 or 6226 or 6227 or 6228 or 8720 or 12196 or 12171 or 12384||SirocoQuestChain.Handles(quest)||EpicQuests.IsSimpleTrigger(quest)||SoulTournament.IsStep(quest);
 public static bool WisdomReady(CharRow row,uint quest)=>row!=null&&WisdomQuest(quest)&&JsonNode.Parse(row.StateJson)?["wisdom_map_ready"]?[quest.ToString()]?.GetValue<bool>()==true;
 public CharRow SetWisdomReady(CharRow expected,uint quest,bool ready) {
  if(expected==null||!WisdomQuest(quest))return null;
  if(ready && (!GetAcceptedQuests(expected).Contains(quest) || GetCompletedQuests(expected).Contains(quest)))return null;
  var root=JsonNode.Parse(expected.StateJson).AsObject();
  if(root["wisdom_map_ready"] is not JsonObject)root["wisdom_map_ready"]=new JsonObject();
  root["wisdom_map_ready"][quest.ToString()]=ready;
  return CommitCharacterState(expected,root.ToJsonString());
 }
}
