using System;
using System.Linq;
using System.Collections.Generic;
using System.Text.Json;
namespace FreshRoot;
public static class AwakeningProfiles {
 public sealed record Profile(int Job,int Branch,int Stage,int[][] Skills,int[] Selectable,uint[] Quests,int MinLevel,uint[][] Routes=null);
 private static readonly Lazy<Profile[]> Data=new(()=>{var asm=typeof(AwakeningProfiles).Assembly;using var file=asm.GetManifestResourceStream(asm.GetManifestResourceNames().Single(n=>n.EndsWith("awakening-profiles.json")));return JsonSerializer.Deserialize<Profile[]>(file);});
 private static readonly Lazy<Dictionary<int,Dictionary<int,int[]>>> Caps=new(()=>{var asm=typeof(AwakeningProfiles).Assembly;using var file=asm.GetManifestResourceStream(asm.GetManifestResourceNames().Single(n=>n.EndsWith("awakening-skill-caps.json")));return JsonSerializer.Deserialize<Dictionary<int,Dictionary<int,int[]>>>(file);});
 public static int? Maximum(int job,int branch,int stage,int skill)=>stage is >=1 and <=3&&branch is >=0 and <=5&&Caps.Value.TryGetValue(job,out var bySkill)&&bySkill.TryGetValue(skill,out var values)?values[(stage-1)*6+branch]:null;
 public static Profile Get(int job,int branch,int stage)=>Data.Value.SingleOrDefault(p=>p.Job==job&&p.Branch==branch&&p.Stage==stage);
 public static IEnumerable<int[]> SkillFloors(int job,byte grow)=>Data.Value.Where(p=>p.Job==job&&p.Branch==(grow&15)&&p.Stage<=(grow>>4)).SelectMany(p=>p.Skills);
 public static int RequiredStage(int job,int branch,int skill) {
  // mage.chr grants these ranks again with the second awakening. Their
  // .skl files allow normal training at 10/20/20 before that free grant.
  if(job==3 && branch==1 && skill is 16 or 29 or 2) return 0;
  var profiles=Data.Value.Where(p=>p.Job==job&&p.Branch==branch);
  int stage=profiles.Where(p=>p.Skills.Any(s=>s[0]==skill)).Select(p=>p.Stage).DefaultIfEmpty(0).Min();
  foreach(var p in profiles)for(int i=0;i<p.Selectable.Length&&i<2;i++)if(p.Selectable[i]==skill&&skill>0)stage=stage==0?i+1:Math.Min(stage,i+1);
  return stage;
 }
 // Each terminal carries [awakening type]. Quest numbers are not chronological.
 public static uint[] TicketRoute(CharRow row, Profile profile) {
  if(profile?.Routes==null)return Array.Empty<uint>();
  var active=CharStore.GetAcceptedQuests(row).ToHashSet();
  var completed=CharStore.GetCompletedQuests(row).ToHashSet();
  // A previously accepted story room is still a story objective after a
  // ticket. Consume only the independent awakening route.
  return profile.Routes.Where(r=>r.Length>0 && !QuestCatalog.NorthmyreChoice(r[^1]) && !completed.Contains(r[^1]))
      .OrderByDescending(r=>r.Any(active.Contains))
      .ThenByDescending(r=>r.Count(completed.Contains))
      .FirstOrDefault() ?? Array.Empty<uint>();
 }
 public static uint CompletedTerminal(CharRow row,Profile profile) {
  if(profile?.Routes==null)return 0;
  var completed=CharStore.GetCompletedQuests(row).ToHashSet();
  return profile.Routes.Where(r=>r.Length>0).Select(r=>r[^1]).FirstOrDefault(completed.Contains);
 }
 public static readonly uint[][] SlotChains={new uint[]{674,649},new uint[]{675,650},new uint[]{2635,2636}};
}
