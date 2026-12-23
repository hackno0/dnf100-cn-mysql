using System;using System.Linq;using System.Collections.Generic;using System.Text.Json;using System.Text.Json.Nodes;
namespace FreshRoot;
public static partial class DungeonRewards {
 public sealed record Gear(long Id,int Level,int Rarity,int Weight);
 private static readonly Lazy<Gear[]> Gears=new(()=>{using var f=typeof(DungeonRewards).Assembly.GetManifestResourceStream("FreshRoot.dungeon-rewards.json");return JsonSerializer.Deserialize<Gear[]>(f)!;});
 public static bool IsEquipment(long id)=>OperationHope.IsDrop(id)||RaidRewards.IsGear(id)||Gears.Value.Any(g=>g.Id==id)||QuestRewards.IsEquipment(id);
 // The full gear catalog also contains untranslated CHN templates. Keep it for
 // inventory classification, but never issue unresolved-name templates as cards.
 private static readonly Lazy<HashSet<long>> NamedCardItems=new(()=>{using var f=typeof(DungeonRewards).Assembly.GetManifestResourceStream("FreshRoot.card-reward-items.json")!;return JsonSerializer.Deserialize<HashSet<long>>(f)!;});
 // The name list includes name tags, artifacts and charms. Only ordinary
 // gear can use the equipment card and its full-bag mail delivery.
 private static readonly Lazy<Gear[]> CardGear = new(() => Gears.Value.Where(g =>
     g.Rarity is 0 or 1 or 2 && NamedCardItems.Value.Contains(g.Id) &&
     EquipmentMetadata.WornSlot(g.Id) is >= 11 and <= 23).ToArray());
 private static readonly Lazy<HashSet<long>> CardIds = new(() => CardGear.Value.Select(g=>g.Id).ToHashSet());
 internal static bool OrdinaryCardItem(long id) => CardIds.Value.Contains(id);
 public static uint Card(int level)
 {
     // CN100 equipment.chn.str: an explicit test item, eight self-referencing
     // name keys and 39 explicitly marked event items. New generic draws only.
     // Preserve CardIds for saved receipts, mail and pending card recovery.
     static bool Excluded(long id) => id is 100270550
         or 10194 or 27250 or 2312900 or 100341597 or 104010553 or 108020301 or 108020302 or 114000155
         or (>= 100330668 and <= 100330677) or (>= 100330827 and <= 100330836)
         or (>= 100330848 and <= 100330854) or 100331081 or 100331082
         or (>= 100331091 and <= 100331100);
     var all=CardGear.Value.Where(g=>g.Level<=level && !Excluded(g.Id)).ToArray();
     if(all.Length==0)throw new System.IO.InvalidDataException("No named card rewards for level "+level);
     int top=all.Max(g=>g.Level);
     var pool=all.Where(g=>g.Level>=top-5).ToArray();
     return checked((uint)pool[Random.Shared.Next(pool.Length)].Id);
 }
 public static List<(long Item,long Count)> Wisdom(byte difficulty)=>PrepareWisdom(difficulty).Rewards;

}
public sealed partial class CharStore {
 // A repeated successful receipt may arrive with a superseded session row.
 // Resolve it against the authoritative native roster so the caller cannot
 // install an old wallet/bag view or revive a character that was deleted.
 private CharRow ReplayedDungeonReceipt(CharRow expected,string key){
  if(PostgresUp)return expected;
  lock(_gate){
   var current=_file.Characters.FirstOrDefault(c=>c.Id==expected.Id&&c.AccountId==expected.AccountId);
   if(current==null)return null;
   var receipts=JsonNode.Parse(current.StateJson)?["dungeon_reward_receipts"] as JsonObject;
   return receipts?.ContainsKey(key)==true?current:null;
  }
 }
 public CharRow GrantDungeonLoot(CharRow expected,string key,List<(long Item,long Count)> rewards,int gold=0,int goldCost=0){
  var state=JsonNode.Parse(expected.StateJson)!.AsObject();var receipts=state["dungeon_reward_receipts"]?.DeepClone() as JsonObject??new JsonObject();if(receipts.ContainsKey(key))return ReplayedDungeonReceipt(expected,key);
  if(gold<0 || goldCost<0 || GetGold(expected)<goldCost || (long)GetGold(expected)+gold-goldCost>int.MaxValue)return null;
  var inv=GetInventory(expected);var special=GetTalismanItems(expected);
  int songs=0;
  var pendingRaid=!PostgresUp && key.StartsWith("raid-card:",StringComparison.Ordinal)
      ? ReadRaidCard(state,key) : null;
  int booked=pendingRaid?.ReservedSongs??0;
  // 保留主牌原有字段和数量，附加礼遇按同一张待领牌入包并提交，同一个凭证只消费一次。
  var privilege=PrivilegeCard.From(pendingRaid?.PrivilegeSource??0) ??
      (key.StartsWith("card:",StringComparison.Ordinal) ? HopePrivilege(state,key) : null);
  List<(long Item,long Count)> delivery=privilege==null ? rewards :
      [..rewards,((long)privilege.Item,(long)privilege.Count)];
  List<(int Slot,long Item)> bound = null;
  foreach(var reward in delivery){if(reward.Count<=0)return null;
   if(!PostgresUp && reward.Item==SongId){
    if(reward.Count>AccountSongCap-songs)return null;
    songs+=(int)reward.Count;
    continue;
   }
   if(IsRune(reward.Item) || IsTalisman(reward.Item)){
    bool rune=IsRune(reward.Item);
    if(reward.Count>(rune?240:80) || !rune && RuneBook.Find(reward.Item) is not {Family:1 or 2} ||
       special.Select(t=>t.Slot).Distinct().Count()!=special.Count)return null;
    for(int i=0;i<reward.Count;i++){
     var part=NewStone(special,checked((uint)reward.Item),rune);
     if(part==null)return null;
     special.Add(part);
    }
    continue;
   }
   if(!PlaceInBag(expected,inv,reward.Item,reward.Count,out var placed,gear:DungeonRewards.IsEquipment(reward.Item)))return null;
   if(key.StartsWith("raid-card:",StringComparison.Ordinal) && RaidRewards.NoEpicExchange(reward.Item)){
    if(!placed.IsNew || reward.Count!=1 || placed.Slot is <9 or >64)return null;
    (bound??=new()).Add((placed.Slot,reward.Item));
   }
  }
  if(delivery.Count!=0){
   var json=WriteReceivedItems(expected,expected.StateJson,inv);
   if(json==null)return null;
   if(bound!=null){
    var craft=GetCraftState(expected with { StateJson=json });
    foreach(var entry in bound)
    {
     var option=EpicChoiceCN.OzmaOption(entry.Item,false);
     craft[entry.Slot]=new CraftState(entry.Item,Myth:option??"",NoEpicExchange:true);
    }
    json=WithCraftState(json,craft);
   }
   state=JsonNode.Parse(json)!.AsObject();
   state["talisman_inventory"]=JsonSerializer.SerializeToNode(special);
  }
  if(key.StartsWith("raid-card:",StringComparison.Ordinal) &&
     (goldCost!=0 || !ConsumeRaidCard(state,key,rewards,gold)))return null;
  bool singleRow = rewards.Count==1 && goldCost==0;
  if(!ConsumeHopeCard(state,key,singleRow?rewards[0].Item:0,gold,singleRow?rewards[0].Count:0))return null;
  if(!ConsumeStoryCard(state,key,singleRow?rewards[0].Item:0,gold,singleRow?rewards[0].Count:0))return null;
  if(gold>0||goldCost>0)state["gold"]=(int)((long)GetGold(expected)+gold-goldCost);
  if(gold is 7 or 77 or 777 or 1777 && goldCost==0 && key.StartsWith("pickup:",StringComparison.Ordinal))
   TitleBook.Advance(expected,state,6541);
  // FIX-0011. A solo participant may collect white gear. Count the paid-out
  // ground receipt once, never cards, purchases, bag transfers or full-bag attempts.
  if(singleRow && gold==0 && rewards[0].Count==1 && key.StartsWith("pickup:",StringComparison.Ordinal) &&
     EquipmentMetadata.WornSlot(rewards[0].Item) is >=11 and <=23 and not 17 &&
     EquipmentMetadata.Rarity(rewards[0].Item)==0)
   TitleBook.Advance(expected,state,6542);
  receipts[key]=true;state["dungeon_reward_receipts"]=receipts;
  if(booked<0 || (booked!=0 && booked!=songs))return null;
  if(key.StartsWith("paid-card:",StringComparison.Ordinal) && goldCost==SettlementCardRound.PaidCost &&
      rewards.Count==1 && rewards[0].Count==1 && gold==0 && songs==0)
   return CommitWithPassFact(expected,22,1,()=>CommitCharacterState(expected,state.ToJsonString()),param:1);
  return CommitDungeonGold(expected,state.ToJsonString(),gold,songs,booked);
 }
}
