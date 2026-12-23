using System;using System.IO;using System.IO.Compression;using System.Linq;using System.Text.Json;using System.Collections.Generic;
namespace FreshRoot;
public static class SirocoQuestChain {
 // list/dungeon.lst and Dungeon/2ndAwakening/2ndAwakening.dgn.
 public const uint FirstAwakening = 7123, SecondAwakening = 5100;
 public static bool CanEnterAwakening(uint dungeon, CharRow row, int members) => dungeon switch {
  FirstAwakening => row != null && row.Level >= 50 && members <= 1 &&
      ForDungeon(dungeon,CharStore.GetAcceptedQuests(row),row)!=null,
  SecondAwakening => row != null && row.Level >= 75 && members <= 1,
  _ => true
 };
 public sealed record Room(uint Id,byte X,byte Y,bool Layer);
 public sealed record Layout(uint Quest,uint Dungeon,uint First,uint Boss,uint Target,Room[] Rooms,byte Maze=255,bool Secondary=false);
 public static readonly Lazy<Layout[]> Layouts=new(()=>{
  var asm=typeof(SirocoQuestChain).Assembly;
  using var input=asm.GetManifestResourceStream("FreshRoot.siroco-quest-layouts.json")!;
  var main=JsonSerializer.Deserialize<Layout[]>(input)!;
  var known=main.Select(l=>l.Quest).ToHashSet();
  using var gzRaw=asm.GetManifestResourceStream("FreshRoot.epic-quest-layouts.json.gz");
  if(gzRaw==null)return main;
  using var gz=new GZipStream(gzRaw,CompressionMode.Decompress);
  var extra=JsonSerializer.Deserialize<Layout[]>(gz)!;
  // The old Grandine maze reuses two quest numbers. CN100 Behimos
  // 14 and 15 are level-29 NPC visits (19 then 11) with no dungeon.
  // Retain the NPC hand-in and exclude only the stale level-79 pairing.
  return main.Concat(extra.Where(l=>!known.Contains(l.Quest)))
      .Where(l=>l is not { Dungeon:7136, Quest:3207 or 3208 })
      .Select(ResolveStoryRooms).ToArray();
 });
 // A C45 move supplies only the tile and the layer bit. Some CN100 mazes
 // list two base maps at that tile. Resolve those alternatives once, before
 // movement, enemy lists, and the minimap read the selected route.
 private static Layout ResolveStoryRooms(Layout route) => route switch {
  // Hamelin: map 3 0 76327, boss 3 0 76329. QST 3344 requires the latter.
  { Quest:3344, Dungeon:51, Target:76329 } when route.Rooms.Any(r =>
      r is {Id:76329, X:3, Y:0, Layer:false}) => route with {
       Boss=76329,
       Rooms=route.Rooms.Where(r => r is not {Id:76327, X:3, Y:0, Layer:false}).ToArray()
      },
  // Pursuit: [greed] at (5,1) is JJ (south and east). 92467 has FF,
  // 92470 has JJ and connects 92471 to the boss room 92472.
  { Quest:3553, Dungeon:85, Target:92472 } when route.Rooms.Any(r =>
      r is {Id:92470, X:5, Y:1, Layer:false}) => route with {
       Rooms=route.Rooms.Where(r => r is not {Id:92467, X:5, Y:1, Layer:false}).ToArray()
      },
  _ => route
 };
 internal static bool IsRangeQuest(uint quest) =>
  quest is 3759 or 3832 or 12302 or 12312 or 12314 || EpicQuests.IsNpcRange(quest) || ExileRange(quest)!=null;
 // Only index the native layouts. The active step and completed set are per entry.
 private static readonly Lazy<ILookup<uint,Layout>> ByQuest=new(()=>
     Layouts.Value.ToLookup(l=>l.Quest));
 private static readonly Lazy<Dictionary<uint,Layout[]>> ByDungeon=new(()=>
     Layouts.Value.GroupBy(l=>l.Dungeon).ToDictionary(g=>g.Key,g=>g.OrderBy(l=>l.Secondary).ToArray()));
 internal static void PrepareIndexes() { _ = ByDungeon.Value; _ = ByQuest.Value; }
 public static bool Handles(uint quest)=>IsRangeQuest(quest)||ByQuest.Value.Contains(quest);
 public static Layout ForQuest(uint quest)=>ByQuest.Value[quest].SingleOrDefault();
 public static bool IsEndRoom(Layout layout,uint map)=>
  (layout.Target!=0?layout.Target:layout.Boss)==map ||
  (StoryScene.For(layout.Quest) is {} scene && scene.Dungeon==layout.Dungeon && scene.InScene(map));
 public static Layout ForDungeon(uint dungeon,IEnumerable<uint> accepted,CharRow row){
  if(row==null || !ByDungeon.Value.TryGetValue(dungeon,out var candidates))return null;
  var active=accepted.ToHashSet();
  var completed=CharStore.GetCompletedQuests(row).ToHashSet();
  // Some story mazes are linked to a [sub] objective in the DGN. A side
  // mission in the same dungeon must not displace the active story route.
  var chosen=candidates.FirstOrDefault(l=>!completed.Contains(l.Quest) &&
      EpicQuests.CanUseStep(l.Quest,active,completed) &&
      (active.Contains(l.Quest) || EpicQuests.ParentOf(l.Quest) is > 0 and var parent && active.Contains(parent)) &&
      QuestCatalog.CharacterEligible(row,l.Quest));
  // aganzo.dgn: the unbound first maze and quest 3330 use the same two
  // rooms. Keep its original maze index and never credit 3330 on a normal visit.
  if (chosen == null && dungeon == 140 &&
      candidates.FirstOrDefault(l=>l.Quest==3330) is { First:76200, Boss:76201 } pub)
      return pub with { Quest=0, Maze=0 };
  return chosen;
 }
 // A map number can occur at two coordinates. Keep the route position,
 // not just the map number shared by the room's monsters and drops.
 internal static Room CurrentRoom(Layout layout,GameSession s) {
  if((uint)s.Room < (uint)layout.Rooms.Length && layout.Rooms[s.Room].Id==s.MapId)
   return layout.Rooms[s.Room];
  var room=layout.Rooms.FirstOrDefault(r=>r.Id==s.MapId);
  return room!=null && !layout.Rooms.Any(r=>r.Id==s.MapId && r!=room) ? room : null;
 }
 internal static bool SameMapWarp(Layout layout,Room from,Room to) =>
  layout.Quest==6032 && layout.Dungeon==291100319 && from is { Id:59914,X:2,Y:0,Layer:true } &&
  to is { Id:59914,X:3,Y:0,Layer:false };
 public static Room NextLayer(Layout layout, Room current) {
  var layers=layout.Rooms.Where(r=>r.X==current.X && r.Y==current.Y && r.Layer).ToArray();
  if(layers.Length==0)return null;
  if(!current.Layer)return layers[0];
  int at=Array.FindIndex(layers,r=>r.Id==current.Id);
  if(at<0)return null;
  return at+1<layers.Length?layers[at+1]:layout.Rooms.FirstOrDefault(r=>r.X==current.X && r.Y==current.Y && !r.Layer);
 }
 public static void ApplyDungeonInfo(byte[] packet, Layout layout){
  if(layout==null)return;
  var mazes=Layouts.Value.Where(l=>l.Dungeon==layout.Dungeon).ToArray();
  packet[7]=layout.Maze!=255?layout.Maze:checked((byte)Array.FindIndex(mazes,l=>l.Quest==layout.Quest));
  var boss=layout.Rooms.First(r=>r.Id==layout.Boss);
  packet[8]=boss.X;packet[9]=boss.Y;
 }
 public static int[] ExileRange(uint q)=>q switch {
  12112 => [9,0,0,0,1300,500],
  12121 => [6,3,0,0,1000,500],
  12142 => [80,0,0,0,1300,500],
  12151 => [38,2,11,152,1000,200],
  12177 => [78,0,1073,263,100,100],
  12217 => [77,0,0,0,2000,2000],
  12350 => [39,1,192,194,520,155],
  12354 or 12383 => [92,0,11,176,2000,230],
  12363 => [39,0,725,155,1000,300],
  12364 => [92,0,7,137,2000,400],
  12385 => [80,0,1000,180,400,200],
  12388 => [80,3,160,110,400,230],
  12392 or 12395 or 12399 => [80,0,11,176,2000,230],
  _ => EpicQuests.Range(q)
 };
 public static bool RangeReached(GameSession s,uint quest){
  if(!s.Authed||s.Selected==null||s.Account!=s.Selected.AccountId||s.Phase!="Town"||!s.AcceptedQuests.Contains(quest)||!QuestCatalog.CharacterEligible(s.Selected,quest))return false;
  if(EpicQuests.ParentOf(quest)!=0 && !EpicQuests.CanUseStep(quest,
     CharStore.GetAcceptedQuests(s.Selected),CharStore.GetCompletedQuests(s.Selected)))return false;
  if(quest==7978 && (s.Selected.Level<(s.Area==6?95:85) ||
      !QuestCatalog.RequirementsMet(s.Selected,quest)))return false;
  // Floor rectangles use PtInRect. Only the left and top edges count.
  var r=ExileRange(quest);
  if(r!=null)return s.Town==r[0] && s.Area==r[1] &&
     s.X>=r[2] && s.X<r[2]+r[4] && s.Y>=r[3] && s.Y<r[3]+r[5];
  return LevelStory.AtDestination(s,quest);
 }
}
