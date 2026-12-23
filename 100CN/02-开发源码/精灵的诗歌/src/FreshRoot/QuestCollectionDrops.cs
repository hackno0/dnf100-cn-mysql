using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
namespace FreshRoot;
public static class QuestCollectionDrops {
 public sealed record Definition(uint Id,int[] Requirements,int[] Dungeons,int[][] Rules);
 private static readonly Lazy<Dictionary<uint,Definition>> Catalog=new(()=>{
  var asm=typeof(QuestCollectionDrops).Assembly;using var file=asm.GetManifestResourceStream(asm.GetManifestResourceNames().Single(n=>n.EndsWith("quest-collection-drops.json")));
  var table=JsonSerializer.Deserialize<Definition[]>(file).ToDictionary(q=>q.Id);
  // 20738 [seeking] has no monster drop. The couple obtains the doll
  // separately, and the normal quest transaction takes one at hand-in.
  table.TryAdd(20738,new Definition(20738,new[]{10002610,1},Array.Empty<int>(),Array.Empty<int[]>()));
  return table;
 });
 // All 75 distinct drops in the CN100 collection rules are [quest] 0 or 2.
 // Use this same classification for moves, rewards and ordinary item use.
 private static readonly Lazy<HashSet<long>> DropItems=new(()=>
     Catalog.Value.Values.SelectMany(q=>q.Rules).Select(r=>(long)r[4]).ToHashSet());
 // Shonan tickets are [quest] stacks from Jun's shop rather than monster drops.
 internal static bool IsQuestItem(long item)=>item is 4726 or 4727 || DropItems.Value.Contains(item);
 public static bool Handles(uint quest)=>Catalog.Value.ContainsKey(quest);
 public static Definition Get(uint quest)=>Catalog.Value.GetValueOrDefault(quest);
 public static Dictionary<long,long> Required(Definition q) {
  var result=new Dictionary<long,long>();for(int i=0;i<q.Requirements.Length;i+=2)result[q.Requirements[i]]=result.GetValueOrDefault(q.Requirements[i])+q.Requirements[i+1];return result;
 }
 // In [seeking] objectives item 0 is the gold wallet, not an inventory stack.
 public static long Held(CharRow row,long item)=>item==0 ? CharStore.GetGold(row) :
     CharStore.GetInventory(row).Where(i=>i.ItemId==item && !CharStore.LockedInBag(row,i.Slot)).Sum(i=>i.Count);
 public static uint Remaining(CharRow row,uint quest) {
  if(quest==20738 && !QuestCatalog.RequirementsMet(row,quest))return 1;
  var q=Get(quest);if(q==null)return 1;var required=Required(q);uint mask=0;
  for(int i=0;i<q.Requirements.Length;i+=2)if(Held(row,q.Requirements[i])<required[q.Requirements[i]])mask|=1u<<(i/2);
  return mask;
 }
 public static bool Matches(Definition q,int[] r,uint dungeon,int difficulty,uint code,int kind) {
  bool destinations=q.Dungeons.Length==0;
  for(int i=0;i+1<q.Dungeons.Length;i+=2)if(q.Dungeons[i]==dungeon&&(q.Dungeons[i+1]<0||difficulty>=q.Dungeons[i+1]))destinations=true;
  return destinations&&r[0]==code&&r[1]==kind&&(r[2]==-1||r[2]==dungeon)&&(r[3]<0||difficulty>=r[3]);
 }
}
public sealed partial class CharStore {
 public (CharRow Row,List<(int Slot,long Item,long Count)> Updates) GrantQuestCollections(CharRow expected,uint dungeon,int difficulty,uint code,int kind=1,Func<int> draw=null) {
  var (next,deltas)=PlanQuestCollections(expected,dungeon,difficulty,code,kind,draw);
  if(next==null||ReferenceEquals(next,expected))return(next,deltas);
  var committed=CommitCharacterState(expected,next.StateJson);
  return(committed,committed==null?new():deltas);
 }
 // Stage the same drops when a tournament round also consumes fatigue or completes a quest.
 private (CharRow Row,List<(int Slot,long Item,long Count)> Updates) PlanQuestCollections(CharRow expected,uint dungeon,int difficulty,uint code,int kind=1,Func<int> draw=null) {
  var updates=new Dictionary<int,(int Slot,long Item,long Count)>();if(expected==null||difficulty<0||difficulty>4)return(null,new());
  List<(int Slot,long ItemId,long Count)>? inv=null;
  bool changed=false;bool? contract=null,helper=null;
  var active=GetAcceptedQuests(expected).ToHashSet();
  HashSet<uint>? completed=null;
  foreach(uint id in active) {
   var q=QuestCollectionDrops.Get(id);if(q==null||q.Rules.Length==0)continue;
   Dictionary<long,long>? required=null;
   foreach(var r in q.Rules) {
    if(!QuestCollectionDrops.Matches(q,r,dungeon,difficulty,code,kind))continue;
    // Only read the bag for a matching target. Keep this kill's mutations for subsequent rules.
    if(required==null) {
     completed??=GetCompletedQuests(expected).ToHashSet();
     if(!QuestCatalog.CharacterEligible(expected,id)||completed.Contains(id)||
        !EpicQuests.CanUseStep(id,active,completed))break;
     required=QuestCollectionDrops.Required(q);
     inv??=GetInventory(expected);
    }
    long held=inv.Where(i=>i.ItemId==r[4]).Sum(i=>i.Count);long limit=r[7]<0?required[r[4]]:Math.Min(required[r[4]],r[7]);
    if(held>=limit)continue;int awarded=0;
    bool questTab=r[6] is >0 and <100 && CategoryRange(r[4]).Start==177;
    if (r[6] is >0 and <100) contract ??= GrowthContractActive(expected);
    if (questTab) helper ??= QuestHelperActive(expected,DateTimeOffset.UtcNow);
    // chn_explain_2681932 limits the benefit to quest inventory.
    bool assisted=questTab && helper==true;
    for (int trial=0;trial<r[5];trial++)
        if (WinQuestItem(r[6],contract==true,draw,assisted)) awarded++;
    long count=Math.Min(awarded,limit-held);if(count<=0)continue;
    // Locked stacks still count against the PVF drop limit, but must
    // never be changed by collection, hand-in or inventory updates.
    if(!PlaceInBag(expected,inv,r[4],count,out var receipt))return(null,new());
    updates[receipt.Slot]=(receipt.Slot,r[4],receipt.Count);
    changed=true;
   }
  }
  if(!changed)return(expected,new());
  var state=WriteReceivedItems(expected,expected.StateJson,inv);
  if(state==null)return(null,new());
  return(expected with { StateJson=state },updates.Values.ToList());
 }
}
