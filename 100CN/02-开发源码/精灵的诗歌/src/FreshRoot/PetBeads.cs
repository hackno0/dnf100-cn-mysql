using System;
using System.IO;
using System.Linq;
using System.Collections.Generic;
using System.Text.Json;
using System.Threading.Tasks;
namespace FreshRoot;
public static class PetBeads {
 public sealed record Cost(long Item,int Count);
 public sealed record Rule(uint Card,int MinimumLevel,long[] Targets,Cost[] Materials);
 public static readonly Lazy<Dictionary<long,Rule>> Rules=new(()=>{using var f=typeof(PetBeads).Assembly.GetManifestResourceStream("FreshRoot.pet-beads.json")!;return JsonSerializer.Deserialize<Dictionary<long,Rule>>(f)!;});
}
public sealed partial class CharStore {
 public CharRow? EnchantPet(CharRow expected,ushort materialSlot,byte list,ushort targetSlot,uint context){
  if(context!=0 || (list!=7 && !(list==3&&targetSlot==26)) ||
     list==7 && targetSlot>159 || LockedInBag(expected,materialSlot))return null;
  var inv=GetInventory(expected);var sources=inv.Where(i=>i.Slot==materialSlot).ToArray();
  if(sources.Length!=1 || sources[0].Count<=0 || !AllowedBagPosition(expected,sources[0].ItemId,materialSlot))return null;
  var bead=sources[0];
  if(!PetBeads.Rules.Value.TryGetValue(bead.ItemId,out var rule)||expected.Level<rule.MinimumLevel)return null;
  var pets=PetInventory.Read(expected);int slot=list==3?1000:targetSlot;
  if(pets.Select(p=>p.Slot).Distinct().Count()!=pets.Count)return null;
  if(!PetInventory.IsCreatureSlot(slot)||slot==1001)return null;
  var target=pets.SingleOrDefault(p=>p.Slot==slot);if(target==null||PetProgress.Definition(target.Item) is { Egg:true }||target.EnchantCard==rule.Card||(rule.Targets.Length>0&&!rule.Targets.Contains(target.Item)))return null;
  pets[pets.IndexOf(target)]=target with{EnchantCard=rule.Card,EnchantStage=0};
  var costs=rule.Materials.Concat(new[]{new PetBeads.Cost(bead.ItemId,1)}).GroupBy(c=>c.Item).Select(g=>(Item:g.Key,Count:g.Sum(c=>c.Count))).ToArray();
  if(costs.Any(c=>inv.Where(i=>i.ItemId==c.Item && !LockedInBag(expected,i.Slot)).Sum(i=>i.Count)<c.Count))return null;
  foreach(var cost in costs){long left=cost.Count;foreach(var src in inv.Where(i=>i.ItemId==cost.Item && !LockedInBag(expected,i.Slot)).OrderBy(i=>i.Slot==materialSlot?0:1).ToArray()){int take=(int)Math.Min(left,src.Count);ConsumeFromSlot(inv,src.Slot,src.ItemId,take);left-=take;if(left==0)break;}}
  return CommitCharacterState(expected,PetInventory.Write(WithInventory(expected.StateJson,inv),pets));
 }
}
public sealed partial class GameServer {
 private async Task HandlePetBeadAsync(Stream stream,GameSession s,byte[] body){
  if (await TryJourneyBeadAsync(stream,s,body)) return;
  CharRow saved=null;var before=s.Selected;
  if(CurrentPlayer(s)&&s.Phase=="Town"&&body.Length==10&&body[0]==0)
   saved=_store.EnchantPet(before,BitConverter.ToUInt16(body,1),body[3],BitConverter.ToUInt16(body,4),BitConverter.ToUInt32(body,6));
  if(saved==null){await SendAsync(stream,s,1,272,Packets.Fail(20),"pet-bead-rejected272");return;}
  ApplyTicketRow(s,saved);await SendCraftChangesAsync(stream,s,before);await SendPetsAsync(stream,s);
  await SendAsync(stream,s,1,272,new byte[]{1,body[3],body[4],body[5]},"pet-bead-success272");
  await SendAsync(stream,s,0,2,TownUserInfo549For(s),"pet-bead-actor2");
 }
}
