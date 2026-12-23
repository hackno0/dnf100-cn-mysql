using System;using System.Linq;using System.Collections.Generic;using System.Text.Json.Nodes;
namespace FreshRoot;
public static class WorldTreeStory {
 public const ushort PortalEvent=10003;
 public const uint Town=156;
 public const byte Area=0;
 public const long Reward=490025698;
 public const uint Elder=500000175, Smith=500000176, Jeweler=500000177;
 public static bool Handles(uint quest)=>quest is 9758 or 9759;
 internal static int Flag(uint quest)=>quest switch {9758=>1,9759=>2,_=>0};
 internal static bool Near(GameSession s,uint npc){
  if(s.Selected==null||s.Town!=Town||s.Area!=Area)return false;
  var spot=npc switch {
   500000173=>(697,378), Elder=>(594,237), Smith=>(845,261), Jeweler=>(285,268), _=>(-1,-1)
  };
  return spot.Item1>=0 && Math.Abs((long)s.X-spot.Item1)<=180 && Math.Abs((long)s.Y-spot.Item2)<=100;
 }
 // Positions from the live event's 7th_ElvenTown.map, not the older WorldTree minigame.
 public static bool CanSpeak(GameSession s,uint quest){
  if(!Handles(quest))return true;
  return Near(s,quest==9758 ? 500000173u : Elder) &&
   (quest==9758||CharStore.GetCompletedQuests(s.Selected).Contains(9758u));
 }
}
public sealed partial class CharStore {
 public CharRow NormalizeDenseOre(CharRow expected){
  var inv=GetInventory(expected);var wrong=inv.Where(i=>i.ItemId==490023247&&(i.Slot<121||i.Slot>176)).ToArray();if(wrong.Length==0)return expected;
  long amount=inv.Where(i=>i.ItemId==490023247).Sum(i=>i.Count);if(amount>int.MaxValue)return expected;
  int slot=inv.FirstOrDefault(i=>i.ItemId==490023247&&i.Slot>=121&&i.Slot<=176).Slot;
  if(slot==0)slot=FirstFreeSlot(inv.Select(i=>i.Slot).ToHashSet(),121,Math.Min(176,152+GetExpansionExtraSlots(expected)));if(slot<0)return expected;
  inv.RemoveAll(i=>i.ItemId==490023247);inv.Add((slot,490023247,amount));return CommitCharacterState(expected,WithInventory(expected.StateJson,inv))??expected;
 }
 private uint[] EventQuestReceipts(string account) {
  if(PostgresUp)return Array.Empty<uint>();
  lock(_gate){
   var saved=AdventureData(account);
   return new uint[]{9758,9759}.Where(id=>(saved.TreeQuests&WorldTreeStory.Flag(id))!=0)
      .Concat(NeoDimensionCN.Quests.Where(id=>(saved.NeoQuests&NeoDimensionCN.QuestBit(id))!=0))
      .Concat(Sanctuary.Quests.Where(id=>(saved.SanctuaryQuests&Sanctuary.Flag(id))!=0)).ToArray();
  }
 }
 private uint[] AccountCompletedQuests(CharRow row)=>ListCharacters(row.AccountId).SelectMany(GetCompletedQuests)
  .Where(QuestCatalog.Shared).Concat(EventQuestReceipts(row.AccountId)).Distinct().ToArray();
 public CharRow SyncAccountQuests(CharRow expected){
  var roster=ListCharacters(expected.AccountId);
  var shared=roster.SelectMany(GetCompletedQuests).Where(QuestCatalog.Shared).Concat(EventQuestReceipts(expected.AccountId)).Distinct().ToArray();
  var old=GetCompletedQuests(expected);
  var books=roster.SelectMany(c=>UnlockedStoryBooks(c)).ToHashSet();
  string state=expected.StateJson;
  if(!shared.All(old.Contains) || GetAcceptedQuests(expected).Intersect(shared).Any()) {
   var completed=old.Concat(shared).Distinct().ToList();
   state=WithCompletedQuests(WithAcceptedQuests(state,GetAcceptedQuests(expected).Except(shared).ToList()),completed);
  }
  if(!PostgresUp && !shared.Contains(17004u) && GetAcceptedQuests(expected).Contains(17004u))
      state=WithSanctuaryHunts(state,expected.AccountId);
  if(books.Count>0&&!books.IsSubsetOf(UnlockedStoryBooks(expected)))state=WithStoryBooks(state,books);
  return state==expected.StateJson ? expected : CommitCharacterState(expected,state)??expected;
 }
}
