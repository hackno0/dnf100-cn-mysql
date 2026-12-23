using System;
using System.Linq;
using System.IO;
using System.Collections.Generic;
using System.Text.Json.Nodes;
using System.Threading.Tasks;
namespace FreshRoot;
public sealed partial class CharStore {
 private static bool MoveSortedAttributes(CharRow row,JsonObject root,IReadOnlyDictionary<int,int> mapping)
 {
  foreach(int target in mapping.Values)
   if(!mapping.ContainsKey(target)&&!ClearBagPosition(root,row,target,true))return false;
  foreach(string key in new[]{"unsealed","durability","equipment_craft","change_ability"})
  {
   if(root[key]==null)continue;
   if(root[key] is not JsonObject attrs)return false;
   var original=mapping.Keys.ToDictionary(slot=>slot,slot=>attrs[slot.ToString()]);
   foreach(int slot in mapping.Keys)attrs.Remove(slot.ToString());
   foreach(var pair in mapping)
    if(original[pair.Key]!=null)attrs[pair.Value.ToString()]=original[pair.Key];
  }
  return true;
 }

 public CharRow SortInventory(CharRow expected,uint category,uint order)
 {
  int first=category switch{1=>9,2=>65,3=>121,4=>177,9=>289,10=>233,_=>-1};
  if(expected==null||first<0||order!=0)return null;
  int last=category==9?360:Math.Min(first+31+GetExpansionExtraSlots(expected),first+55);
  var inv=GetInventory(expected);
  if(inv.Select(i=>i.Slot).Distinct().Count()!=inv.Count)return null;
  var root=JsonNode.Parse(expected.StateJson)!.AsObject();
  int[] positions=Enumerable.Range(first,last-first+1).Where(slot=>!LockedForCraft(root,slot)).ToArray();
  var movable=positions.ToHashSet();
  // Recover earlier grants that were put in locked expansion space only
  // when real free space exists. Never evict an accessible row.
  int end=category==9?last:first+55;
  var selected=inv.Where(i=>movable.Contains(i.Slot)||
      (i.Slot>last&&i.Slot<=end&&!LockedForCraft(root,i.Slot)))
   .OrderBy(i=>i.Slot).Take(positions.Length)
   .OrderBy(i=>category==1?WornSlotForEquipment(i.ItemId):0)
   .ThenByDescending(i=>category==1?EquipmentMetadata.Level(i.ItemId):0)
   .ThenByDescending(i=>category==1?EquipmentMetadata.Rarity(i.ItemId):0)
   .ThenBy(i=>i.ItemId).ThenBy(i=>i.Slot).ToArray();
  var mapping=selected.Select((item,index)=>(item.Slot,To:positions[index])).ToDictionary(x=>x.Slot,x=>x.To);
  if(mapping.All(pair=>pair.Key==pair.Value))return expected;
  if(!MoveSortedAttributes(expected,root,mapping))return null;
  var next=inv.Select(i=>mapping.TryGetValue(i.Slot,out int slot)?(Slot:slot,i.ItemId,i.Count):i).ToList();
  string state=MoveAdventureTimes(expected,WithInventory(root.ToJsonString(),next),mapping);
  if(category==1 && SkillSwitchCN.Has(expected))
  {
   var registration=SkillSwitchCN.Read(expected);
   if(registration==null)return null;
   // All references use the old positions, including overlapping moves
   // and two separate copies of the same template. Apply the sort's
   // mapping once rather than replaying a sequence of pairwise swaps.
   var parts=registration.Parts.Select(p=>p.List==0 && mapping.TryGetValue(p.Slot,out int slot)
       ? p with {Slot=checked((ushort)slot)} : p).ToArray();
   state=SkillSwitchCN.Write(state,registration with {Parts=parts});
  }
  return CommitCharacterState(expected,state);
 }
 public CharRow SortTalismanInventory(CharRow expected,uint order){
  if(expected==null||order!=0)return null;
  var bag=GetTalismanItems(expected);var result=bag.Where(i=>i.Slot>=320).ToList();
  foreach(var group in new[]{bag.Where(i=>i.Slot<80).OrderBy(i=>i.Item),bag.Where(i=>i.Slot>=80&&i.Slot<320).OrderBy(i=>i.Item)}){
   int at=group.Any()&&group.First().Slot>=80?80:0;foreach(var item in group)result.Add(item with{Slot=at++});
  }
  return CommitTalismanMove(expected,result,GetWornTalismans(expected));
 }
 public CharRow SortPersonalCargo(CharRow expected,uint order){
  if(expected==null||order!=0)return null;
  var items=GetPersonalCargo(expected).OrderBy(i=>i.ItemId).ThenBy(i=>i.Slot).ToArray();
  int capacity=GetCargoCapacity(expected);
  if(items.Length>capacity||items.Any(i=>i.Slot<0||i.Slot>=capacity)||items.Select(i=>i.Slot).Distinct().Count()!=items.Length)return null;
  var root=JsonNode.Parse(expected.StateJson).AsObject();
  var available=new Queue<int>(Enumerable.Range(0,capacity).Where(slot=>!LockedForCraft(root,131072+slot)));
  var mapping=items.ToDictionary(i=>131072+i.Slot,i=>LockedForCraft(root,131072+i.Slot)?131072+i.Slot:131072+available.Dequeue());
  if(mapping.All(pair=>pair.Key==pair.Value))return expected;
  root["personal_cargo_items"]=new JsonArray(items.Select(i=>(JsonNode)new JsonArray(mapping[131072+i.Slot]-131072,i.ItemId,i.Count)).ToArray());
  if(!MoveSortedAttributes(expected,root,mapping))return null;
  return CommitCharacterState(expected,MoveAdventureTimes(expected,root.ToJsonString(),mapping));
 }

}
public sealed partial class GameServer {
 private static uint SortField(byte[] b,ref int at,byte tag){
  if(at>=b.Length||b[at++]!=tag)throw new InvalidDataException();uint v=0;
  for(int shift=0;shift<=28;shift+=7){if(at>=b.Length)throw new InvalidDataException();byte x=b[at++];if(shift==28&&x>15)throw new InvalidDataException();v|=(uint)(x&127)<<shift;if(x<128)return v;}throw new InvalidDataException();
 }
 private static byte[] SortAck(bool ok,uint list){var p=new List<byte>{8};uint v=list;while(v>=128){p.Add((byte)(v|128));v>>=7;}p.Add((byte)v);p.Add(16);p.Add(0);var b=new List<byte>{ok?(byte)1:(byte)0};if(!ok)Wire.PutU16(b,0);Wire.PutU32(b,(uint)p.Count);b.AddRange(p);return b.ToArray();}
 private async Task HandleSortInventoryAsync(Stream stream,GameSession s,byte[] body){
  uint list=0;CharRow row=null;
  try{
   if(body.Length<10||body.Length>22||BitConverter.ToUInt32(body,0)!=body.Length-4)throw new InvalidDataException();
   int at=4;list=SortField(body,ref at,16);uint category=SortField(body,ref at,24),order=SortField(body,ref at,32);
   if(at!=body.Length)throw new InvalidDataException();
   if(CurrentPlayer(s)&&s.Phase=="Town")row=list==0?_store.SortInventory(s.Selected,category,order):list==2?_store.SortPersonalCargo(s.Selected,order):list==46?_store.SortTalismanInventory(s.Selected,order):null;
  }catch(InvalidDataException){}
  if(row==null){await SendAsync(stream,s,1,20,SortAck(false,list),"sort20-rejected");return;}
  ApplyTicketRow(s,row);
  if(list==46)await SendAsync(stream,s,0,13,TalismanInventory(row),"sort-talisman13");
  else if(list==2)await SendAsync(stream,s,0,13,Packets.PersonalCargo13(row),"sort-cargo13");
  else await SendAsync(stream,s,0,13,Packets.ItemMain13Town((uint)Math.Max(0,CharStore.GetGold(row)),CharStore.GetInventory(row),CharStore.GetExpansionExtraSlots(row),CharStore.GetUnsealed(row),CharStore.GetDurability(row)),"sort-main13");
  await SendAsync(stream,s,1,20,SortAck(true,list),"sort20");
 }
}
