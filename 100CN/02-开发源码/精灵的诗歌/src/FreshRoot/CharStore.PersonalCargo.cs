using System;using System.Linq;using System.Collections.Generic;using System.Text.Json.Nodes;
namespace FreshRoot;
public sealed partial class CharStore {
 public static List<(int Slot,long ItemId,long Count)> GetPersonalCargo(CharRow row){
  var root=JsonNode.Parse(row.StateJson)!.AsObject();var rows=root["personal_cargo_items"] as JsonArray;
  bool expired=OldSpiritCargo(root), raidExpired=OldRaidCargo(root), pcExpired=OldPcCargo(root), specialExpired=OldSpecialCargo(root);
  bool mondayExpired=OldMondayCargo(root);
  bool monthlyExpired=OldMonthlyCargo(root);
  return rows==null?new():rows.Where(n=>(!expired || n![1]!.GetValue<long>()!=SpiritStone) &&
      ((VoucherDays(n![1]!.GetValue<long>())==0 && !SharedStone(n[1]!.GetValue<long>())) || !VoucherExpired(root,131072+n[0]!.GetValue<int>(),n[1]!.GetValue<long>(),DateTimeOffset.UtcNow.ToUnixTimeSeconds())) &&
      (!pcExpired || !DailyShopItem(n![1]!.GetValue<long>())) &&
      (!specialExpired || !SpecialWeekly(n![1]!.GetValue<long>())) &&
      (!mondayExpired || !MondayCashItem(n![1]!.GetValue<long>())) &&
      (!monthlyExpired || !MonthlyCashItem(n![1]!.GetValue<long>())) &&
      (!raidExpired || !RaidWeeklyItem(n![1]!.GetValue<long>()))).Select(n=>(n![0]!.GetValue<int>(),n[1]!.GetValue<long>(),n[2]!.GetValue<long>())).ToList();
 }
 public (CharRow Row,int Slot) MovePersonalCargo(CharRow expected,bool deposit,int sourceSlot,int targetSlot,uint count,long expectedItem){var plan=PlanPersonalCargo(expected,deposit,sourceSlot,targetSlot,count,expectedItem);return(plan.State==null?null:CommitCharacterState(expected,plan.State),plan.Slot);}
 private (string State,int Slot) PlanPersonalCargo(CharRow expected,bool deposit,int sourceSlot,int targetSlot,uint count,long expectedItem,int capacity=-1){
  if(expected==null||count==0||count>StackCapacity(expectedItem))return(null,0);
  var transferStarted=DateTimeOffset.UtcNow;
  var originalState=JsonNode.Parse(expected.StateJson)!.AsObject();
  var bag=GetInventory(expected);
  var cargo=GetPersonalCargo(expected);
  var source=deposit?bag:cargo;
  var target=deposit?cargo:bag;
  if(source.Count(i=>i.Slot==sourceSlot)!=1||target.Select(i=>i.Slot).Distinct().Count()!=target.Count)return(null,0);
  var item=source.Single(i=>i.Slot==sourceSlot);
  if(LockedForCraft(originalState,deposit?sourceSlot:131072+sourceSlot))return(null,0);
  if(deposit && GetCraftState(expected).GetValueOrDefault(sourceSlot) is { GrowthUntil: > 0 } temporary &&
     temporary.Item == item.ItemId) return(null,0);
  if(item.ItemId<=0||item.ItemId!=expectedItem||item.Count<count||
     deposit&&(sourceSlot<3||sourceSlot is >=177 and <=232||LockedInBag(expected,sourceSlot)))return(null,0);
  var category=CategoryRange(item.ItemId).Start;
  if(deposit&&category==177)return(null,0);
  bool gear=category==9;
  bool single=SeparateCopies(item.ItemId);
  if(single&&(count!=1||item.Count!=1))return(null,0);
  int cargoEnd=(capacity<0?(int)GetCargoCapacity(expected):capacity)-1;
  if(!deposit&&(sourceSlot<0||sourceSlot>cargoEnd))return(null,0);
  var range=deposit?(Start:0,End:cargoEnd):BagRange(expected,item.ItemId);
  bool Allowed(int slot)=>deposit?slot>=0&&slot<=cargoEnd&&!LockedForCraft(originalState,131072+slot):
      // Old collection drops could be misfiled as potions and put in storage.
      // Allow withdrawal only into a valid unlocked slot of their own tab.
      slot>=3&&(slot is not (>=177 and <=232)||QuestCollectionDrops.IsQuestItem(item.ItemId))&&
      AllowedBagPosition(expected,item.ItemId,slot)&&!LockedInBag(expected,slot);
  var dates=SharedStone(item.ItemId) ? JsonNode.Parse(expected.StateJson)!.AsObject() : null;
  bool CanStackAt(int slot)=>dates==null ||
   StoneEnd(dates,deposit?sourceSlot:131072+sourceSlot)==StoneEnd(dates,deposit?131072+slot:slot);
  if(targetSlot==ushort.MaxValue)
  {
   var stack=single?default:target.FirstOrDefault(i=>i.ItemId==item.ItemId&&i.Count<=StackCapacity(item.ItemId)-count&&Allowed(i.Slot)&&CanStackAt(i.Slot));
   if(stack.ItemId>0)targetSlot=stack.Slot;
   else
   {
    var used=target.Select(i=>i.Slot).ToHashSet();
    targetSlot=Enumerable.Range(range.Start,range.End-range.Start+1).FirstOrDefault(pos=>!used.Contains(pos)&&Allowed(pos),-1);
    if(targetSlot<0&&!deposit&&range.Start==65)
      targetSlot=Enumerable.Range(3,6).FirstOrDefault(pos=>!used.Contains(pos)&&Allowed(pos),-1);
   }
  }
  if(!Allowed(targetSlot))return(null,0);
  var other=target.SingleOrDefault(i=>i.Slot==targetSlot);
  if(other.ItemId>0&&(other.ItemId!=item.ItemId||single)||other.Count>StackCapacity(item.ItemId)-count)return(null,0);
  source.Remove(item);
  if(item.Count>count)source.Add((sourceSlot,item.ItemId,item.Count-count));
  if(other.ItemId>0)target.Remove(other);
  target.Add((targetSlot,item.ItemId,other.Count+count));
  var root=JsonNode.Parse(WithInventory(expected.StateJson,bag))!.AsObject();
  root["personal_cargo_items"]=new JsonArray(cargo.OrderBy(i=>i.Slot).Select(i=>(JsonNode)new JsonArray(i.Slot,i.ItemId,i.Count)).ToArray());
  SetSpiritWeek(root,SpiritCargoWeek,cargo.Any(i=>i.ItemId==SpiritStone));
  SetRaidWeek(root,RaidCargoWeek,cargo.Any(i=>RaidWeeklyItem(i.ItemId)));
  SetPcDay(root,PcCargoDay,cargo.Any(i=>DailyShopItem(i.ItemId)));
  SetSpiritWeek(root,SpecialCargoWeek,cargo.Any(i=>SpecialWeekly(i.ItemId)));
  SetMondayWeek(root,MondayCargoWeek,cargo.Any(i=>MondayCashItem(i.ItemId)));
  SetMonthlyStamp(root,MonthCargoKey,cargo.Any(i=>MonthlyCashItem(i.ItemId)));
  int from=deposit?sourceSlot:131072+sourceSlot,to=deposit?131072+targetSlot:targetSlot;
  if(gear&&!MoveSortedAttributes(expected,root,new Dictionary<int,int>{[from]=to}))return(null,0);
  string state=root.ToJsonString();
  if(SharedStone(item.ItemId))
  {
   state=MoveStoneCount(expected,state,from,to,item.Count>count,other.ItemId>0,item.ItemId);
   if(state==null)return(null,0);
  }
  else if(AdventureRules.Product(item.ItemId)!=null || VoucherDays(item.ItemId)>0)
   state=MoveAdventureTimes(expected,state,new Dictionary<int,int>{[from]=to});
  // Both deposits and withdrawals stamp both containers. Discard a plan
  // straddling a 06:00 reset rather than carrying dated goods into a new cycle.
  var transferEnded=DateTimeOffset.UtcNow;
  if(CashShopMonth(transferStarted)!=CashShopMonth(transferEnded) &&
     (bag.Any(i=>MonthlyCashItem(i.ItemId)) || cargo.Any(i=>MonthlyCashItem(i.ItemId))))return(null,0);
  if(ShopWeek(transferStarted)!=ShopWeek(transferEnded) &&
     (bag.Any(i=>MondayCashItem(i.ItemId)) || cargo.Any(i=>MondayCashItem(i.ItemId))))return(null,0);
  return(state,targetSlot);
 }
}
public static partial class Packets {
 public static byte[] PersonalCargo13(CharRow row){var items=CharStore.GetPersonalCargo(row);var data=new List<byte>{2};Wire.PutU16(data,CharStore.GetCargoCapacity(row));Wire.PutU16(data,(ushort)items.Count);
  var seals=CharStore.GetUnsealed(row).Where(p=>p.Key>=131072&&p.Key<196608).ToDictionary(p=>p.Key-131072,p=>p.Value);var dur=CharStore.GetDurability(row).Where(p=>p.Key>=131072&&p.Key<196608).ToDictionary(p=>p.Key-131072,p=>p.Value);
  var craft=CharStore.GetCraftState(row);var abilities=CharStore.GetChangeAbility(row);
  foreach(var item in items.OrderBy(i=>i.Slot)){
   var core=UpdateItem14(item.Slot,item.ItemId,item.Count,seals,dur).AsSpan(3).ToArray();
   ApplyCraftAttributes(core,0,131072+item.Slot,craft,abilities);data.AddRange(core);
  }data.Add(0);return data.ToArray();}
}
