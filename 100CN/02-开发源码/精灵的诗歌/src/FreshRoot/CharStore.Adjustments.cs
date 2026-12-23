using System;
using System.IO;
using System.Linq;
using System.Collections.Generic;
using System.Text.Json;
using System.Text.Json.Nodes;
namespace FreshRoot;

public static class EquipmentAdjustments {
 public const long TreeMyth=490025681, TreeGold=490025682, SingleMyth=490710880;
 public static bool MythBox(long item) => item is TreeMyth or SingleMyth;
 public sealed record QualityRule(int MinimumPercent,int MaximumPercent,int MinimumLevel,string[] Jobs,string[] Parts,int[] ExcludedRarities,int MinimumItemLevel,int MaximumItemLevel,int Kind,int RequiredRarity);
 public sealed record Catalog(Dictionary<long,QualityRule> Quality,Dictionary<long,byte[][]> Myth,Dictionary<long,long[]> Texture,Dictionary<int,Dictionary<long,int>> TextureCosts);
 public static readonly Lazy<Catalog> Data=new(()=>{using var f=typeof(EquipmentAdjustments).Assembly.GetManifestResourceStream("FreshRoot.equipment-adjustments.json")!;var data=JsonSerializer.Deserialize<Catalog>(f)!;
  // Both [mythology kaleido] scripts select a single option on Lv100 gear.
  data.Quality[TreeMyth]=data.Quality[SingleMyth];
  data.Quality[FestivalSupplies.SilverKaleido]=new(80,99,1,["[all]"],
    ["[weapon]","[coat]","[pants]","[shoulder]","[waist]","[shoes]","[amulet]","[ring]","[wrist]","[support]","[magic stone]","[earring]"],
    [7],1,100,2,-1);
  // 世界树黄金品级调整箱 [fixed probability kaleido] 100 100，原表没有银箱的品级排除。
  data.Quality[TreeGold]=new(100,100,1,["[all]"],
    ["[weapon]","[coat]","[pants]","[shoulder]","[waist]","[shoes]","[amulet]","[ring]","[wrist]","[support]","[magic stone]","[earring]"],
    [],1,100,2,-1);
  return data;});
 public static string Part(long item) => CharStore.WornSlotForEquipment(item) switch {11=>"[weapon]",12=>"[shoulder]",13=>"[coat]",14=>"[waist]",15=>"[pants]",16=>"[shoes]",18=>"[support]",19=>"[magic stone]",20=>"[earring]",21=>"[amulet]",22=>"[wrist]",23=>"[ring]",_=>""};
 public static bool Allowed(CharRow row,long source,long target) {
  if(!Data.Value.Quality.TryGetValue(source,out var r))return false;
  int level=EquipmentMetadata.Level(target),rarity=EquipmentMetadata.Rarity(target);
  return row.Level>=r.MinimumLevel && r.Jobs.Contains("[all]") && level>=r.MinimumItemLevel && level<=r.MaximumItemLevel && !r.ExcludedRarities.Contains(rarity) && (r.RequiredRarity<0||r.RequiredRarity==rarity) && (r.Parts.Length==0||r.Parts.Contains(Part(target)));
 }
}
public sealed partial class CharStore {
 private static void ConsumeFromSlot(List<(int Slot,long ItemId,long Count)> inv,int slot,long item,int count){int at=inv.FindIndex(i=>i.Slot==slot&&i.ItemId==item);if(at<0||inv[at].Count<count)throw new InvalidDataException("Adjustment material changed");var src=inv[at];inv.RemoveAt(at);if(src.Count>count)inv.Add((slot,item,src.Count-count));}
 public sealed record AdjustmentResult(CharRow Row,int Slot,int MaterialSlot,long Remaining);
 // Both equipment state and consumed materials are committed together.
 public AdjustmentResult? AdjustEquipment(CharRow expected,ushort op,ushort slot,uint requested,ushort materialSlot,byte option=0) {
  var inv=GetInventory(expected);var target=inv.FirstOrDefault(i=>i.Slot==slot);var material=inv.FirstOrDefault(i=>i.Slot==materialSlot);
  if(slot==materialSlot||target.ItemId<=0||material.ItemId<=0||target.Count!=1||material.Count<=0||!IsKnownEquipment(target.ItemId)||(requested!=0&&requested!=target.ItemId)||!EquipmentAdjustments.Allowed(expected,material.ItemId,target.ItemId))return null;
  var rule=EquipmentAdjustments.Data.Value.Quality[material.ItemId];var states=GetCraftState(expected);var current=states.GetValueOrDefault(slot)??new CraftState(target.ItemId);
  // Ordinary boxes and event boxes use the same item and lock checks.
  // Never overwrite a different item's craft record in a reused slot.
  if(current.Item!=target.ItemId || current.GrowthUntil!=0 ||
     !AllowedBagPosition(expected,material.ItemId,materialSlot) ||
     (material.ItemId is FestivalSupplies.SilverKaleido or EquipmentAdjustments.TreeGold && op!=81))return null;
  var root=PrepareBagRemoval(expected,[(0u,materialSlot,material.ItemId,1L)],out var remaining);
  if(root==null || !CraftBagRow(expected,root,inv,slot,target.ItemId))return null;
  if(op==81) {
   if(rule.Kind==5)return null;
   int percent=rule.MinimumPercent<0?System.Security.Cryptography.RandomNumberGenerator.GetInt32(101):System.Security.Cryptography.RandomNumberGenerator.GetInt32(rule.MinimumPercent,rule.MaximumPercent+1);
   current=current with{Quality=percent==100?999999998u:999999893u+(uint)percent};
  } else if(op is 1733 or 1826) {
   if((op==1733&&rule.Kind!=0)||(op==1826&&rule.Kind!=5)||!EquipmentAdjustments.Data.Value.Myth.TryGetValue(target.ItemId,out var opts)||opts.Length==0||opts.Length>5||(op==1826&&option>=opts.Length))return null;
   // Keep every unselected byte, including an implicit zero on older
   // equipment. A partial or invalid saved option must not consume a box.
   if(opts.Any(o=>o.Length==0) || current.Myth is null ||
      current.Myth.Length is not (0 or 10) || !current.Myth.All(Uri.IsHexDigit))return null;
   var bytes=current.Myth.Length==10?Convert.FromHexString(current.Myth):new byte[5];
   for(int i=0;i<opts.Length;i++)
    if(op==1733 || i==option)
     bytes[i]=opts[i][System.Security.Cryptography.RandomNumberGenerator.GetInt32(opts[i].Length)];
   current=current with{Myth=Convert.ToHexString(bytes)};
  } else return null;
  if((root["equipment_craft"]??=new JsonObject()) is not JsonObject records)return null;
  string key=slot.ToString();
  if(records[key] is JsonObject record)
  {
   if(op==81)record[nameof(CraftState.Quality)]=current.Quality;
   else record[nameof(CraftState.Myth)]=current.Myth;
  }
  else if(records.ContainsKey(key))return null;
  else records[key]=JsonSerializer.SerializeToNode(current);
  var state=WriteReceivedItems(expected,root.ToJsonString(),remaining);
  if(state==null)return null;
  var saved=CommitCharacterState(expected,state);
  return saved==null?null:new(saved,slot,materialSlot,material.Count-1);
 }
 public AdjustmentResult? ChangeTexture(CharRow expected,ushort slot,byte texture,uint ticket,out string reason)
 {
  reason="请确认防具未锁定，且支持转换为所选材质。";
  var inv=GetInventory(expected);
  var root=System.Text.Json.Nodes.JsonNode.Parse(expected.StateJson)!.AsObject();
  var target=inv.FirstOrDefault(i=>i.Slot==slot);
  var catalog=EquipmentAdjustments.Data.Value;
  if(PostgresUp || texture>4 || target.Count!=1 || !CraftBagRow(expected,root,inv,slot,target.ItemId) ||
     !catalog.Texture.TryGetValue(target.ItemId,out var outputs) || outputs.Length!=5 ||
     outputs[texture]<=0 || outputs[texture]==target.ItemId) return null;
  long output=outputs[texture];
  var current=GetCraftState(expected).GetValueOrDefault(slot);
  var ability=GetChangeAbility(expected).GetValueOrDefault(slot);
  if(!AllowedBagPosition(expected,output,slot) ||
     WornSlotForEquipment(target.ItemId)!=WornSlotForEquipment(output) ||
     (current!=null && (current.Item!=target.ItemId || current.PrivilegeLease!=0 || current.GrowthUntil!=0 || current.Fusion!=null)) ||
     (ability!=null && ability.Item!=target.ItemId) ||
     PcRoomRental.IsRental(target.ItemId) || PrivilegeRentals.Contains(target.ItemId)) return null;

  int sourceSlot=-1, gold=GetGold(expected);
  long remaining=0;
  bool Spend(int pos,long id,int n) =>
      ConsumeCraft(inv,pos,id,n) &&
      (inv.Any(i=>i.Slot==pos) || ClearBagPosition(root,expected,pos,false));
  if(ticket!=0)
  {
   reason="请检查转换器及防具等级。一次性转换器只适用于1至100级防具。";
   if(!EquipmentInheritance.TextureTool(ticket) || EquipmentMetadata.Level(target.ItemId) is <1 or >100)
       return null;
   var source=inv.Where(i=>i.ItemId==ticket && i.Count>0).OrderBy(i=>i.Slot)
       .FirstOrDefault(i=>CraftBagRow(expected,root,inv,i.Slot,i.ItemId));
   if(source.ItemId==0 || !Spend(source.Slot,ticket,1)) return null;
   sourceSlot=source.Slot;
   remaining=source.Count-1;
  }
  else
  {
   if(!catalog.TextureCosts.TryGetValue(texture,out var costs) || costs.Count!=3) return null;
   foreach(var cost in costs)
   {
    if(cost.Value<=0) return null;
    if(cost.Key==0)
    {
     reason="普通材质转换需要50万金币。";
     if(gold<cost.Value) return null;
     gold-=cost.Value;
     continue;
    }
    reason=cost.Key==10099775 ? "普通材质转换需要1个传说灵魂。" :
        "请备好所选材质对应的80个未锁定材料。";
    int left=cost.Value;
    foreach(var source in inv.Where(i=>i.ItemId==cost.Key).OrderBy(i=>i.Slot).ToArray())
    {
     if(!CraftBagRow(expected,root,inv,source.Slot,source.ItemId)) continue;
     int take=(int)Math.Min(left,source.Count);
     if(!Spend(source.Slot,source.ItemId,take))return null;
     left-=take;
     if(left==0)break;
    }
    if(left>0)return null;
   }
  }

  // Preserve all other per-piece attributes, including the inheritance flag.
  reason="防具或登记记录已变化，请重新打开材质转换窗口。";
  inv[inv.FindIndex(i=>i.Slot==slot)]=(slot,output,1);
  if(current!=null) root["equipment_craft"]![slot.ToString()]![nameof(CraftState.Item)]=output;
  string state=WithGold(WithInventory(root.ToJsonString(),inv),gold);
  if(ability!=null)state=WithChangeAbility(state,slot,(uint)output,ability.Packed);
  if(SkillSwitchCN.Has(expected))
  {
   var data=SkillSwitchCN.Read(expected);
   if(data==null)return null;
   if(data.Parts.Any(x=>x.List==0 && x.Slot==slot && x.Item==target.ItemId))
   {
    var parts=data.Parts.Select(x=>x.List==0 && x.Slot==slot && x.Item==target.ItemId
        ? x with {Item=output} : x).ToArray();
    state=SkillSwitchCN.Write(state,data with {Parts=parts});
   }
  }
  var saved=CommitCharacterState(expected,state);
  return saved==null?null:new(saved,slot,sourceSlot,remaining);
 }
}
