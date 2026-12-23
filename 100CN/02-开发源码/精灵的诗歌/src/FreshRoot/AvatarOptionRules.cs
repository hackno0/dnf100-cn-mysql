using System;using System.Linq;using System.Collections.Generic;using System.Text.Json;
namespace FreshRoot;
public static class AvatarOptionRules {
 private static readonly Lazy<Dictionary<long,int>> NativeModels=new(()=>{
  using var file=typeof(AvatarOptionRules).Assembly.GetManifestResourceStream("FreshRoot.avatar-model-jobs.json.gz")!;
  using var input=new System.IO.Compression.GZipStream(file,System.IO.Compression.CompressionMode.Decompress);
  return JsonSerializer.Deserialize<Dictionary<long,int>>(input)!;
 });
 public sealed record Rule(string[] Jobs,int[] Options);
 private static readonly Lazy<Dictionary<long,Rule>> Rules=new(()=>{
  using var f=typeof(AvatarOptionRules).Assembly.GetManifestResourceStream("FreshRoot.avatar-option-rules.json")!;
  var rules=JsonSerializer.Deserialize<Dictionary<long,Rule>>(f)!;
  foreach(var (id,jobs) in MayRewardsCN.PandaJobs)rules.TryAdd(id,new Rule(jobs,Array.Empty<int>()));
  foreach(var outfit in AeternaCN.Outfits)
   foreach(int id in outfit.Items) rules.TryAdd(id,new Rule(outfit.Jobs,Array.Empty<int>()));
  foreach(var (id,avatar) in ForestOutfits.Rules) {
   // Native coats list their own three fixed options in addition to the
   // class-specific skill table. Keep 0 where this particular coat offers it.
   int sample=CN100.Mods.ModRules.CoatSample(avatar.AbilityCase);
   var choices=sample!=0 && rules.TryGetValue(sample,out var baseRule)
       ? avatar.Options.Union(baseRule.Options).ToArray() : avatar.Options;
   rules.TryAdd(id,new Rule(avatar.Jobs,choices));
  }
  foreach(var (id,avatar) in ModCatalog.Data.Avatars) {
   int sample=CN100.Mods.ModRules.CoatSample(avatar.AbilityCase);
   var choices=sample!=0 && rules.TryGetValue(sample,out var baseRule) ? baseRule.Options : avatar.Options;
   rules.TryAdd(id,new Rule(avatar.Jobs,choices));
  }
  // 本版联动原件没有可选属性。按同版 [usable job] 补齐原规则索引缺少的职业，
  // 男鬼剑士与黑暗武士共用两把，女鬼剑士使用另一把。光环为全职业。
  if(ModCatalog.Data.Gifts.Keys.Any(k=>k is 490985121 or 490985124 or 490985131 or 490985134))
  {
   foreach(int id in new[]{101600023,101600024,112600021,101590023,101590024})
    rules.TryAdd(id,new Rule(id switch {
     101600023 or 101600024 => ["swordman","demonic swordman"],
     112600021 => ["at swordman"], _ => ["all"]
    },[]));
  }
  return rules;
 });
 // 角色创建序号 0..15。共享关系只由各件装扮的 Jobs 决定。
 private static readonly string[] Jobs = {
  "swordman", "fighter", "gunner", "mage", "priest", "at gunner", "thief", "at fighter",
  "at mage", "demonic swordman", "creator mage", "at swordman", "knight", "demonic lancer", "at priest", "gun blader"
 };
 internal static bool MatchesJob(int job,string[] allowed)=>
     job>=0 && job<Jobs.Length && (allowed.Contains("all") || allowed.Contains(Jobs[job]));
 internal static bool HasGiftOptions(long item) =>
     Rules.Value.TryGetValue(item,out var rule) && rule.Options.Length!=0;
 // 保留原生旧衣未选择时的 0。新礼盒按调整箱里的同版技能、属性与职业核发。
 private static bool ExtraOption(long item,out Rule rule){
  if(GiftCatalog.CollectionGrade(item)==2){
   // 本版 SAO、ALO 四十件全身外观均穿在皮肤栏。仅两种防御可选，无上衣技能。
   string[] jobsForSkin=item switch {
    >=101580163 and <=101580166 => ["swordman","demonic swordman"],
    >=102580158 and <=102580161 => ["fighter"],
    >=103580147 and <=103580150 => ["at fighter"],
    >=104580167 and <=104580170 => ["gunner"],
    >=105580163 and <=105580166 => ["at gunner"],
    >=106580162 and <=106580165 => ["mage","creator mage"],
    >=107580148 and <=107580151 => ["at mage"],
    >=108580157 and <=108580160 => ["priest"],
    >=109580153 and <=109580156 => ["thief"],
    >=112580095 and <=112580098 => ["at swordman"],
    _=>[]
   };
   if(jobsForSkin.Length>0){rule=new Rule(jobsForSkin,[0,1]);return true;}
  }
  if(AvatarChangeCN.CollectionOptions(item,out int jobs,out var options)){
   rule=new Rule(Jobs.Where((_,j)=>(jobs&(1<<j))!=0).ToArray(),options);
   return true;
  }
  return SewingCatalogCN.ExtraOption(item,out rule);
 }
 public static int Default(long item)=>
     (Rules.Value.TryGetValue(item,out var r)||ExtraOption(item,out r)) &&
     r.Options.Length>0 ? r.Options.Min() : 0;
 internal static bool TryDefinition(long item,out Rule rule)=>Rules.Value.TryGetValue(item,out rule!)||ExtraOption(item,out rule!);
 internal static bool CanPurchase(CharRow row,long item,int option) {
  if(!TryDefinition(item,out var rule))return CanWear(row,item,option);
  return (rule.Jobs.Length==0||MatchesJob(row.Job,rule.Jobs))&&
      (rule.Options.Length==0?option==0:rule.Options.Contains(option));
 }

 internal static int SewingOption(long item,int? selection){
  if(!Rules.Value.TryGetValue(item,out var rule) && !ExtraOption(item,out rule))
   throw new System.IO.InvalidDataException("缺少该装扮的原版属性表。");
  if(selection==null)return Default(item);
  if(!rule.Options.Contains(selection.Value))
   throw new System.IO.InvalidDataException("所选属性不适用于该装扮。");
  return selection.Value;
 }
 internal static int GiftOption(long item,int? selected,long source=0){
  if(!ModCatalog.Data.Avatars.ContainsKey(item) && (GiftCatalog.CollectionGrade(item)>0 ||
     ModCatalog.Data.Gifts.ContainsKey(source) && SewingCatalogCN.ExtraOption(item,out var known) && known.Options.Length>0))
   return SewingOption(item,selected==0 ? null : selected);
  if(ForestOutfits.Rules.ContainsKey(item) && Rules.Value.TryGetValue(item,out var original)){
   int value=selected??0;
   if(original.Options.Length==0 ? value!=0 : !original.Options.Contains(value))
       throw new System.IO.InvalidDataException("所选属性不适用于这件精灵咏叹调装扮。");
   return value;
  }
  if(!ModCatalog.Data.Avatars.ContainsKey(item)||!Rules.Value.TryGetValue(item,out var rule))return selected??0;
  if(rule.Options.Length==0)return 0;
  int option=Repair(item,selected??0);
  if(!rule.Options.Contains(option))throw new System.IO.InvalidDataException("装扮属性不在本作品的选项中。");
  return option;
 }
 public static int Repair(long item,int option)=>option==0&&Rules.Value.TryGetValue(item,out var r)&&r.Options.Length>0&&!r.Options.Contains(0)?r.Options.Min():option;
 public static bool CanWear(CharRow row,long item,int option){
  // The original index lacked these rare sets. Do not normalize an older unselected
  // coat into a different skill on login. Newly opened sets always resolve a valid option.
  bool extra=!Rules.Value.TryGetValue(item,out var r);
  if(extra && !ExtraOption(item,out r))
   return !NativeModels.Value.TryGetValue(item,out int models) || row.Job is >=0 and <16 && (models&(1<<row.Job))!=0;
  bool job=r.Jobs.Length==0||r.Jobs.Contains("all")||
           row.Job>=0&&row.Job<Jobs.Length&&r.Jobs.Contains(Jobs[row.Job]);
  return job&&(r.Options.Length==0||r.Options.Contains(option)||extra&&option==0);
 }
}
public sealed partial class CharStore {
 public CharRow NormalizeAvatarOptions(CharRow expected){
  if(expected==null)return null;bool changed=false;var bag=GetAvatarInventory(expected);var worn=GetWornAvatars(expected);
  for(int i=0;i<bag.Count;i++){var a=bag[i];int option=AvatarOptionRules.Repair(a.ItemId,a.Ability);if(option!=a.Ability){changed=true;bag[i]=(a.Slot,a.ItemId,a.Period,a.PurchasedAt,a.Count,option);}}
  for(int i=0;i<worn.Count;i++){var a=worn[i];int option=AvatarOptionRules.Repair(a.ItemId,a.Ability);if(option!=a.Ability){changed=true;worn[i]=(a.Slot,a.ItemId,a.Period,a.PurchasedAt,option);}}
  return changed?CommitCharacterState(expected,WithWornAvatars(WithAvatarInventory(expected.StateJson,bag),worn)):expected;
 }
}
