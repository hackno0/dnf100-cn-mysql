using System.Linq;
namespace FreshRoot;
public sealed partial class CharStore {
 public const long GhostEssenceItem=10089420;
 public static bool GhostEssenceReady(CharRow row)=>row!=null&&GetInventory(row).Any(i=>i.ItemId==GhostEssenceItem&&i.Count>0);
 public (CharRow Row,int Slot,bool Granted) GrantGhostEssence(CharRow expected) {
  if(expected==null||!GetAcceptedQuests(expected).Contains(5155)||!QuestCatalog.CharacterEligible(expected,5155)||GhostEssenceReady(expected))return (null,-1,false);
  var inv=GetInventory(expected);int slot=FirstFreeSlot(inv.Select(i=>i.Slot).ToHashSet(),177,208+GetExpansionExtraSlots(expected));
  if(slot<0)return (null,-1,false);inv.Add((slot,GhostEssenceItem,1));
  var row=CommitCharacterState(expected,WithInventory(expected.StateJson,inv));return(row,slot,row!=null);
 }
 public (CharRow Row,int Slot,long Remaining) FinishGhostEssence(CharRow expected) {
  if(expected==null||!GetAcceptedQuests(expected).Contains(5155)||!QuestCatalog.CharacterEligible(expected,5155)||GetCompletedQuests(expected).Contains(5155))return(null,-1,0);
  var inv=GetInventory(expected);int index=inv.FindIndex(i=>i.ItemId==GhostEssenceItem&&i.Count>0);if(index<0)return(null,-1,0);
  var item=inv[index];inv.RemoveAt(index);long left=item.Count-1;if(left>0)inv.Add((item.Slot,item.ItemId,left));
  var accepted=GetAcceptedQuests(expected).Where(q=>q!=5155).ToList();var completed=GetCompletedQuests(expected);completed.Add(5155);
  string state=WithCompletedQuests(WithAcceptedQuests(WithInventory(expected.StateJson,inv),accepted),completed);
  return(CommitCharacterState(expected,state),item.Slot,left);
 }
}
