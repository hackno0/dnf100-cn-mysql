using System;using System.IO;using System.Linq;using System.Collections.Generic;using System.Text.Json;using System.Text.Json.Nodes;
namespace FreshRoot;
public static class MedalDaphne {
 public sealed record Cost(uint Item,long Amount,bool AccountCommon);
 public sealed record Offer(long ItemId,long Gold,Cost[] Materials,bool SinglePurchase,int MinimumPurchaseLevel,JsonElement[] Limits);
 public sealed record Gem(string[] Attributes,long[] Medals);
 public sealed record Catalog(Dictionary<long,bool> Flags,Dictionary<long,Gem> Gems,Dictionary<long,Offer> Offers,Dictionary<long,string[]> Emblems,Dictionary<string,string[]> Sockets);
 public static readonly Lazy<Catalog> Data=new(()=>
 {
  using var f=typeof(MedalDaphne).Assembly.GetManifestResourceStream("FreshRoot.medal-daphne.json")!;
  var catalog=JsonSerializer.Deserialize<Catalog>(f)!;
  if(ModCatalog.Data.Flags is {} flags)
   foreach(var (id,flag) in flags)catalog.Flags.TryAdd(id,flag.Restricted);
  EmblemColorsCN.Include(catalog.Emblems);
  return catalog;
 });
 // A damaged legacy field must not abort the whole town inventory or appearance packet.
 internal static bool HasSockets(string text)=>text is {Length:16} && text.All(Uri.IsHexDigit);
 internal static bool ValidSockets(string text)=>text=="" || HasSockets(text);
 public static bool Dedicated(long item)=>Data.Value.Flags.ContainsKey(item)||Data.Value.Gems.ContainsKey(item);
}
public sealed partial class CharStore {
 public sealed record MedalItem(int Slot,long Item,long Count,string Gems="",int Upgrade=0);
 public static List<MedalItem> GetMedals(CharRow row)=>JsonNode.Parse(row.StateJson)?["medal_inventory"]?.Deserialize<List<MedalItem>>()??new();
 // 关闭作品后只过滤发给客户端的勋章；存档与其他槽位的操作始终读取全量装备。
 internal static IReadOnlyList<(int EquipSlot,uint ItemId)> EquipmentForClient(CharRow row) {
  var all=GetEquipment(row);
  return all.Any(e=>e.EquipSlot==32 && ModCatalog.HiddenFlag(e.ItemId)) ?
      all.Where(e=>e.EquipSlot!=32).ToArray() : all;
 }
 private static string WithMedals(string state,List<MedalItem> items){var root=JsonNode.Parse(state)!.AsObject();root["medal_inventory"]=JsonSerializer.SerializeToNode(items);return root.ToJsonString();}
 private static int MedalSlot(List<MedalItem> bag,long item)=>Enumerable.Range(MedalDaphne.Data.Value.Flags.ContainsKey(item)?0:56,56).FirstOrDefault(i=>bag.All(b=>b.Slot!=i),-1);
 private static (string State,int Slot,long NewCount,bool IsNew) PlanMedal(CharRow row,long item,long count){
  if(count is <1 or >int.MaxValue||!MedalDaphne.Dedicated(item))return(null,-1,0,false);var bag=GetMedals(row);bool flag=MedalDaphne.Data.Value.Flags.ContainsKey(item);int slot=-1;long total=0;
  if(flag){if(count>56)return(null,-1,0,false);for(int i=0;i<count;i++){slot=MedalSlot(bag,item);if(slot<0)return(null,-1,0,false);bag.Add(new(slot,item,1));}total=1;}
  else{var old=bag.FirstOrDefault(b=>b.Item==item);slot=old?.Slot??MedalSlot(bag,item);if(slot<0)return(null,-1,0,false);total=checked((old?.Count??0)+count);if(total>int.MaxValue)return(null,-1,0,false);if(old!=null)bag.Remove(old);bag.Add(new(slot,item,total));}
  return(WithMedals(row.StateJson,bag),slot,total,true);
 }
 public (CharRow? Row,int Slot,long NewCount,bool IsNew) AddMedal(CharRow row,long item,long count){
  var plan=PlanMedal(row,item,count);
  return(plan.State==null?null:CommitCharacterState(row,plan.State),plan.Slot,plan.NewCount,plan.IsNew);
 }
 public CharRow MigrateMedals(CharRow row){
  var inv=GetInventory(row);var candidates=inv.Where(i=>MedalDaphne.Dedicated(i.ItemId)).ToArray();if(candidates.Length==0)return row;
  var bag=GetMedals(row);
  if(!UniqueMedalSlots(bag) || inv.Select(i=>i.Slot).Distinct().Count()!=inv.Count)return row;
  var root=JsonNode.Parse(row.StateJson)!.AsObject();
  var states=GetCraftState(row);
  var moves=new List<(uint,int,long,long)>();
  foreach(var item in candidates)
  {
   bool flag=MedalDaphne.Data.Value.Flags.ContainsKey(item.ItemId);
   if(item.Slot is <3 or >ushort.MaxValue || item.Count is <1 or >int.MaxValue ||
      (flag&&item.Count>56) || LockedForCraft(root,item.Slot))continue;
   // Do not silently drop properties the dedicated slot cannot represent.
   string key=item.Slot.ToString();
   if(new[]{"unsealed","durability","change_ability"}.Any(name=>root[name]!=null &&
      (root[name] is not JsonObject map || map.ContainsKey(key))))continue;
   int level=0;
   string gems="";
   if(states.TryGetValue(item.Slot,out var saved))
   {
    if(!flag || item.Count!=1 || saved==null || saved.Upgrade is <0 or >20 ||
       !MedalDaphne.ValidSockets(saved.Gems) ||
       saved!=new CraftState(item.ItemId,Upgrade:saved.Upgrade,Gems:saved.Gems))continue;
    level=saved.Upgrade;
    gems=saved.Gems;
   }
   int need=flag?(int)item.Count:1;
   var slots=Enumerable.Range(flag?0:56,56).Where(n=>bag.All(b=>b.Slot!=n)).Take(need).ToArray();
   if(slots.Length!=need)continue;
   foreach(int slot in slots)bag.Add(new(slot,item.ItemId,flag?1:item.Count,gems,level));
   moves.Add((0u,item.Slot,item.ItemId,item.Count));
  }
  if(moves.Count==0)return row;
  // Remove only after reserving all slots. The normal removal clears the old craft key.
  var next=PrepareBagRemoval(row,moves,out var remaining);
  if(next==null)return row;
  string updated=WithMedals(WithInventory(next.ToJsonString(),remaining),bag);
  return CommitCharacterState(row,updated)??row;
 }
 private static bool UniqueMedalSlots(List<MedalItem> bag) =>
  bag.Select(x=>x.Slot).Distinct().Count()==bag.Count;
 public CharRow? MoveMedal(CharRow row,byte from,ushort source,byte to,ushort target){
  var bag=GetMedals(row);var eq=GetEquipment(row).ToList();var states=GetCraftState(row);var worn=eq.FirstOrDefault(e=>e.EquipSlot==32);
  // A same-cell move used to insert both ends of the swap as copies.
  // Leave an existing ambiguous bag intact instead of guessing a survivor.
  if(from==to && source==target || !UniqueMedalSlots(bag) || eq.Count(e=>e.EquipSlot==32)>1)return null;
  if(from==3 && ModCatalog.HiddenFlag(worn.ItemId) ||
     bag.Any(b=>(from==38 && source==b.Slot || to==38 && target==b.Slot) && ModCatalog.HiddenFlag(b.Item)))return null;
  var wornState=states.GetValueOrDefault(65568);
  if(from==38&&to==3)
  {
   var item=bag.FirstOrDefault(b=>b.Slot==source);
   if(item==null || item.Count!=1 || item.Upgrade is <0 or >20 || !MedalDaphne.ValidSockets(item.Gems) ||
      !MedalDaphne.Data.Value.Flags.ContainsKey(item.Item) || (target!=32 && target!=ushort.MaxValue))return null;
   if(ModCatalog.Flag(item.Item) is {} rule &&
      (row.Level<rule.Level || !AvatarOptionRules.MatchesJob(row.Job,rule.Jobs)))return null;
   bag.Remove(item);
   if(worn.ItemId>0)
   {
    if(wornState!=null && wornState.Item!=worn.ItemId)return null;
    bag.Add(new(source,worn.ItemId,1,wornState?.Gems??"",wornState?.Upgrade??0));
    eq.RemoveAll(e=>e.EquipSlot==32);
   }
   eq.Add((32,(uint)item.Item));
   states[65568]=new CraftState(item.Item,Upgrade:item.Upgrade,Gems:item.Gems);
  }
  else if(from==3&&source==32&&to==38)
  {
   if(worn.ItemId==0 || wornState!=null && wornState.Item!=worn.ItemId)return null;
   int slot=target==ushort.MaxValue?MedalSlot(bag,worn.ItemId):target;
   if(slot<0 || slot>=56 || bag.Any(b=>b.Slot==slot))return null;
   bag.Add(new(slot,worn.ItemId,1,wornState?.Gems??"",wornState?.Upgrade??0));
   eq.RemoveAll(e=>e.EquipSlot==32);
   states.Remove(65568);
  }
  else if(from==38&&to==38){var item=bag.FirstOrDefault(b=>b.Slot==source);if(item==null||target>=112||(item.Slot<56)!=(target<56))return null;var swap=bag.FirstOrDefault(b=>b.Slot==target);bag.Remove(item);if(swap!=null){bag.Remove(swap);bag.Add(swap with{Slot=source});}bag.Add(item with{Slot=target});}
  else return null;
  return CommitCharacterState(row,WithCraftState(WithEquipment(WithMedals(row.StateJson,bag),eq),states));
 }
 public CharRow? AttachGem(CharRow row,uint medal,ushort material,uint gem,byte socket){
  if(socket>=4||material is <56 or >=112||!MedalDaphne.Data.Value.Gems.TryGetValue(gem,out var rule))return null;
  var worn=GetEquipment(row).Where(e=>e.EquipSlot==32).ToArray();
  if(worn.Length!=1 || worn[0].ItemId!=medal || !MedalDaphne.Data.Value.Flags.ContainsKey(medal))return null;
  var bag=GetMedals(row);if(!UniqueMedalSlots(bag))return null;
  var source=bag.FirstOrDefault(i=>i.Slot==material&&i.Item==gem&&i.Count>0);if(source==null)return null;
  if((rule.Medals.Length>0||MedalDaphne.Data.Value.Flags.GetValueOrDefault(medal))&&!rule.Medals.Contains(medal))return null;
  var states=GetCraftState(row);var state=states.GetValueOrDefault(65568)??new CraftState(medal);
  if(!MedalDaphne.ValidSockets(state.Gems))return null;
  var bytes=state.Gems.Length==16?Convert.FromHexString(state.Gems):new byte[8];
  if(state.Item!=medal||BitConverter.ToInt16(bytes,socket*2)==gem-89999)return null;
  for(int i=0;i<4;i++)if(i!=socket){int old=BitConverter.ToInt16(bytes,i*2);if(old>0&&MedalDaphne.Data.Value.Gems.TryGetValue(old+89999,out var existing)&&existing.Attributes.Intersect(rule.Attributes).Any())return null;}
  BitConverter.GetBytes(checked((short)(gem-89999))).CopyTo(bytes,socket*2);states[65568]=state with{Gems=Convert.ToHexString(bytes)};bag.Remove(source);if(source.Count>1)bag.Add(source with{Count=source.Count-1});return CommitCharacterState(row,WithCraftState(WithMedals(row.StateJson,bag),states));
 }
 public sealed record NpcBuyResult(CharRow Row,int Slot,long Item,long Count);
 public NpcBuyResult? BuyDaphne(CharRow row,uint npc,uint shop,long item,uint quantity) =>
  npc==30 && shop==33 ? BuyMiangShop(row,npc,shop,item,quantity,DateTimeOffset.UtcNow) : null;
 public CharRow? EquipmentSockets(CharRow row,ushort slot,uint item,ushort material,(ushort Slot,uint Item,byte Socket)[]? entries)
 {
  var inv=GetInventory(row);
  if(inv.Any(i=>i.Count<=0) || inv.Select(i=>i.Slot).Distinct().Count()!=inv.Count ||
     !inv.Any(i=>i.Slot==slot && i.ItemId==item && i.Count==1) || !AllowedBagPosition(row,item,slot) ||
     LockedInBag(row,slot) || !MedalDaphne.Data.Value.Sockets.TryGetValue(EquipmentAdjustments.Part(item),out var types) ||
     EquipmentMetadata.Rarity(item)<2)return null;
  var current=GetCraftState(row).GetValueOrDefault(slot)??new CraftState(item);
  if(current.Item!=item)return null;
  var costs=new List<(uint,int,long,long)>();
  if(entries==null)
  {
   long tool=GetInventory(row).FirstOrDefault(i=>i.Slot==material).ItemId;
   if(current.Emblems!=null || current.GrowthUntil!=0 || material==slot ||
      tool is not (2749124 or FestivalSupplies.Socket) || !AllowedBagPosition(row,tool,material))return null;
   costs.Add((0u,material,tool,1L));
   current=current with {Emblems=Enumerable.Repeat(uint.MaxValue,types.Length).ToArray()};
  }
  else
  {
   if(current.Emblems==null || current.Emblems.Length!=types.Length || entries.Length is <1 or >2 ||
      entries.Select(i=>i.Socket).Distinct().Count()!=entries.Length)return null;
   var values=current.Emblems.ToArray();
   foreach(var e in entries)
   {
    // Old deliveries could leave an emblem on the ordinary consumable tab.
    if(e.Socket>=types.Length || e.Slot==slot || values[e.Socket]==e.Item ||
       !MedalDaphne.Data.Value.Emblems.TryGetValue(e.Item,out var colors) ||
       (!colors.Contains(types[e.Socket]) && !colors.Contains("[M socket]")) ||
       !(e.Slot is >=289 and <=344 || e.Slot is >=3 and <=8 ||
         e.Slot>=65 && e.Slot<=96+GetExpansionExtraSlots(row)))return null;
    values[e.Socket]=e.Item;
   }
   // Both sockets may legitimately use one stack. Consume the combined
   // amount only after validating the color and position of both sockets.
   foreach(var group in entries.GroupBy(e=>(e.Slot,e.Item)))
       costs.Add((0u,group.Key.Slot,group.Key.Item,group.LongCount()));
   current=current with {Emblems=values};
  }
  var root=PrepareBagRemoval(row,costs,out var after);
  if(root==null)return null;
  string json=WithInventory(root.ToJsonString(),after);
  var states=GetCraftState(row with {StateJson=json});
  states[slot]=current;
  return CommitCharacterState(row,WithCraftState(json,states));
 }
}
