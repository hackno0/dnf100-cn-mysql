using System;using System.Linq;using System.Text.Json.Nodes;
namespace FreshRoot;
public static class FactionQuests {
 public static bool Handles(uint id)=>id is >=3870 and <=3874;
 public static uint Choice(CharRow row)=>row==null?0u:JsonNode.Parse(row.StateJson)?["faction_choice"]?.GetValue<uint>()??0u;
 public static bool Visible(CharRow row,uint id){
  if(!Handles(id))return true;
  // An already completed alliance takes precedence over an older
  // unfinished selection. Do not rewrite either saved field here.
  uint earlier=CharStore.GetCompletedQuests(row).FirstOrDefault(Handles);
  if(earlier!=0)return earlier==id;
  uint explicitChoice=Choice(row);
  if(Handles(explicitChoice))return explicitChoice==id;
  earlier=CharStore.GetAcceptedQuests(row).FirstOrDefault(Handles);
  return earlier==0||earlier==id;
 }
 // Check again when an already accepted branch is resumed or turned in.
 // Some old entries have a saved dialogue without a matching answer.
 internal static bool CanProgress(CharRow row,uint id) =>
  !Handles(id) || (row!=null && row.Level>=85 && Visible(row,id)
    && QuestCatalog.RequirementsMet(row,id) && !CharStore.GetCompletedQuests(row).Any(Handles));
}
