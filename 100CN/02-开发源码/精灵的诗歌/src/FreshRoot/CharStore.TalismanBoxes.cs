using System;
using System.Linq;
using System.Collections.Generic;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Security.Cryptography;
namespace FreshRoot;
public sealed partial class CharStore {
 public sealed record TalismanItem(int Slot,uint Item,byte[] Sockets);
 public static List<TalismanItem> GetTalismanItems(CharRow row){var data=JsonNode.Parse(row.StateJson)?["talisman_inventory"];return data==null?new():JsonSerializer.Deserialize<List<TalismanItem>>(data.ToJsonString())!;}
 public (CharRow Row,TalismanItem Reward,long Remaining,long SourceItemId) OpenGuideTalismanBox(CharRow expected,int sourceSlot)
 {
  if(expected==null || LockedInBag(expected,sourceSlot))return default;
  var inventory=GetInventory(expected);
  if(inventory.Count(i=>i.Slot==sourceSlot)!=1)return default;
  var source=inventory.Single(i=>i.Slot==sourceSlot);
  var box=RuneBook.Box(source.ItemId);
  if(box==null || source.Count<1 || !AllowedBagPosition(expected,source.ItemId,sourceSlot))return default;
  var product=AdventureRules.Product(source.ItemId);
  if(product!=null && !AdventureItemUsable(expected,sourceSlot,product))return default;
  var choice=RuneBook.DrawBox(expected,box,Random.Shared);
  if(choice==null)return default;
  var bag=GetTalismanItems(expected);
  if(bag.Select(t=>t.Slot).Distinct().Count()!=bag.Count)return default;
  var reward=NewStone(bag,choice.Item,choice.Family==0);
  if(reward==null)return default;
  var root=PrepareBagRemoval(expected,[(0u,source.Slot,source.ItemId,1L)],out var rest);
  if(root==null)return default;
  bag.Add(reward);
  root["talisman_inventory"]=JsonSerializer.SerializeToNode(bag);
  string state=WithInventory(root.ToJsonString(),rest);
  var check=expected with {StateJson=state};
  if(!GetInventory(check).OrderBy(i=>i.Slot).SequenceEqual(rest.OrderBy(i=>i.Slot)) ||
     !GetTalismanItems(check).Any(i=>i.Slot==reward.Slot && i.Item==reward.Item &&
        i.Sockets.SequenceEqual(reward.Sockets)))return default;
  var saved=CommitCharacterState(expected,state);
  return saved==null ? default : (saved,reward,source.Count-1,source.ItemId);
 }
 private static bool InCompoundBag(TalismanItem item,RuneBook.Entry data) =>
  data!=null && (data.Family==0 ? item.Slot is >=80 and <320 : item.Slot is >=0 and <80);

 // The set of inputs is fixed before the first draw. Neither a newly produced rune
 // nor a worn socket can become a later input to the same automatic request.
 private (CharRow Row,List<(TalismanItem Item,bool Upgraded)> Awards) CommitCompound(
     CharRow expected,List<TalismanItem> bag,List<TalismanItem> inputs,RuneBook.CompoundRule rule,int toolSlot=0,uint tool=0)
 {
  if(rule==null || rule.Count!=3 || inputs.Count<rule.Count || inputs.Count%rule.Count!=0 ||
     inputs.Select(x=>x.Slot).Distinct().Count()!=inputs.Count ||
     bag.Select(x=>x.Slot).Distinct().Count()!=bag.Count)return default;
  int groups=inputs.Count/rule.Count;
  var state=expected.StateJson;
  if(tool!=0 || toolSlot!=0)
  {
   if(groups!=1 || tool==0 || (rule.Family,tool) is not ((0,10317914) or (2,10317913)) ||
      !AllowedBagPosition(expected,tool,toolSlot) ||
      PrepareBagRemoval(expected,[(0u,toolSlot,(long)tool,1L)],out var inventory) is not {} paid)return default;
   state=WithInventory(paid.ToJsonString(),inventory);
  }
  long price=tool!=0 ? 0 : (long)groups*rule.Price;
  if(price<0 || price>GetGold(expected))return default;
  foreach(var item in inputs)
  {
   var info=RuneBook.Find(item.Item);
   if(!InCompoundBag(item,info) || info.Family!=rule.Family || info.Rarity!=rule.Rarity ||
      (rule.Mode==1 && !info.Own(expected)) || !bag.Remove(item))return default;
  }
  var awards=new List<(TalismanItem,bool)>();
  int grow=RuneBook.Branch(expected);
  for(int i=0;i<groups;i++)
  {
   bool upgraded=RandomNumberGenerator.GetInt32(10000)<rule.Upgrade;
   int rarity=rule.Rarity+(upgraded?1:0);
   var entry=RuneBook.Draw(rule.Family,rarity,expected.Job,grow,rule.Own,false,Random.Shared);
   if(entry==null)return default;
   var result=NewStone(bag,entry.Item,rule.Family==0);
   if(result==null)return default;
   bag.Add(result);
   awards.Add((result,upgraded));
  }
  var root=JsonNode.Parse(state).AsObject();
  root["talisman_inventory"]=JsonSerializer.SerializeToNode(bag);
  root["gold"]=GetGold(expected)-(int)price;
  var saved=CommitCharacterState(expected,root.ToJsonString());
  return saved==null?default:(saved,awards);
 }

 public (CharRow Row,TalismanItem Reward,bool Upgraded) CompoundRuneOrTalisman(
     CharRow expected,byte mode,ushort[] sourceSlots,byte? family=null,int? rarity=null,int toolSlot=0,uint tool=0)
 {
  if(expected==null || expected.Job is <0 or >=16 || sourceSlots==null || sourceSlots.Length!=3 ||
     sourceSlots.Distinct().Count()!=3)return default;
  var bag=GetTalismanItems(expected);
  var inputs=new List<TalismanItem>();
  foreach(ushort slot in sourceSlots)
  {
   var source=bag.FirstOrDefault(item=>item.Slot==slot);
   if(source==null)return default;
   inputs.Add(source);
  }
  var first=RuneBook.Find(inputs[0].Item);
  if(first==null || family.HasValue && first.Family!=family.Value || rarity.HasValue && first.Rarity!=rarity.Value)return default;
  var result=CommitCompound(expected,bag,inputs,RuneBook.Rule(first.Family,mode,first.Rarity),toolSlot,tool);
  return result.Row==null?default:(result.Row,result.Awards[0].Item,result.Awards[0].Upgraded);
 }

 public (CharRow Row,List<(ushort Slot,uint Item,bool Upgraded)> Awards) AutomaticCompoundRunes(
     CharRow expected,byte family,byte mode,int rarity,bool includeOwn=true)
 {
  var awards=new List<(ushort,uint,bool)>();
  var rule=RuneBook.Rule(family,mode,rarity);
  if(expected==null || expected.Job is <0 or >=16 || rule==null || rule.Count!=3)return(null,awards);
  var bag=GetTalismanItems(expected);
  var inputs=new List<TalismanItem>();
  foreach(var copy in bag.OrderBy(x=>x.Slot))
  {
   var entry=RuneBook.Find(copy.Item);
   if(InCompoundBag(copy,entry) && entry.Family==family && entry.Rarity==rarity &&
      (mode==1 ? entry.Own(expected) : includeOwn || !entry.Own(expected)))inputs.Add(copy);
  }
  // rune_composite_23/26 consume only the current branch in targeted mode.
  // rune_composite_31 caps automatic work at twenty affordable groups.
  if(rule.Price<=0)return(null,awards);
  int usable=Math.Min(20,Math.Min(inputs.Count/rule.Count,GetGold(expected)/rule.Price))*rule.Count;
  if(usable==0)return(null,awards);
  var result=CommitCompound(expected,bag,inputs.GetRange(0,usable),rule);
  if(result.Row==null)return(null,awards);
  foreach(var pair in result.Awards)
   awards.Add((checked((ushort)pair.Item.Slot),pair.Item.Item,pair.Upgraded));
  return(result.Row,awards);
 }
 public static List<TalismanItem> GetWornTalismans(CharRow row){var data=JsonNode.Parse(row.StateJson)?["worn_talisman"];return data==null?new():JsonSerializer.Deserialize<List<TalismanItem>>(data.ToJsonString())!;}
}
