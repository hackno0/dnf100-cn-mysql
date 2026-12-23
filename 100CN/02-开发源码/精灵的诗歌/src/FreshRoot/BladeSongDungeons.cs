using System;using System.Linq;using System.Collections.Generic;using System.Text.Json;
namespace FreshRoot;
// 刃影之歌专属地下城目录: 150 活动图 (400001401-400001550, 15 图 x 10 阶段)
// + 13 剧情图 (100002457-100002469). 数据: blade-dungeon-layouts.json /
// blade-dungeon-rooms.json (PVF .dgn [map specification] + .map [monster] 提取;
// 每房 Source 字段记录来源文件与映射方式). 房间跨阶段共用, 怪物 Level 在
// rooms.json 里为 0 占位, 发包/经验时按当前图 BasisLevel 改写 (见
// ApplyMonsterLevel / Packets.BladeKillExp), 不编造阶段等级.
// 注意: 本目录经 SpecialDungeons.Find 注册 (DungeonRooms/ApplyInfo 复用),
// 但疲劳/单人/经验在 GameServer 里走 blade-song 明确分支, 不吃特殊图豁免.
public static class BladeSongDungeons {
 public sealed record Room(uint Id,byte X,byte Y);
 public sealed record Layout(uint Id,uint First,uint Boss,int Stage,int Area,int BasisLevel,int MinLevel,int LimitParty,string Kind,string Name,string SourceFile,Room[] Rooms,bool NoFatigue=false);
 public const long BadgeItemId=490022512; // 刃影徽记 (PVF stackable)
 public static readonly int[] StageBasisLevel={20,35,45,55,65,75,85,95,110,120}; // 阶段1-10, .dgn [basis level]
 public static readonly string[] AreaNames={"格兰之森","诺斯玛尔","地轨中心"}; // Area 0/1/2
 // etc [recommend level by stage]: 阶段 -> (min,max)
 public static readonly (int Min,int Max)[] RecommendLevelByStage={(17,27),(28,36),(37,45),(46,53),(54,62),(63,71),(72,81),(82,91),(92,99),(100,100)};
 public static readonly Lazy<Layout[]> Layouts=new(()=>{using var f=typeof(BladeSongDungeons).Assembly.GetManifestResourceStream("FreshRoot.blade-dungeon-layouts.json")!;return JsonSerializer.Deserialize<Layout[]>(f)!;});
 private static readonly Lazy<Dictionary<uint,Layout>> ByDungeon=new(()=>
     Layouts.Value.DistinctBy(l=>l.Id).ToDictionary(l=>l.Id));
 internal static void PrepareIndex() => _ = ByDungeon.Value;
 public static Layout Find(uint id)=>ByDungeon.Value.GetValueOrDefault(id);
 public static bool IsBladeSongDungeon(uint id)=>Find(id)!=null;
 public static bool IsActivityDungeon(uint id)=>Find(id)?.Kind=="activity";
 public static bool IsBossRoom(uint dungeonId,uint mapId)=>Find(dungeonId)?.Boss==mapId;
 public static int BasisLevel(uint id)=>Find(id)?.BasisLevel??0;
 // 官方规则: 专属地下城每房间消耗 1 疲劳. 剧情图 tutorial.dgn 有
 // [no fatigue] 原文 -> 0; 其余剧情图 etc/.dgn 没查到疲劳字段, 暂同活动图
 // 每房 1 点 (待实测确认, 见汇报).
 public static int FatiguePerRoom(uint id){var l=Find(id);return l==null||l.NoFatigue?0:1;}
 public static SpecialDungeons.Layout ToSpecialLayout(Layout l)=>l==null?null:new SpecialDungeons.Layout(l.Id,l.First,l.Boss,l.Rooms.Select(r=>new SpecialDungeons.Room(r.Id,r.X,r.Y)).ToArray());
 public static void ApplyInfo(byte[] p,uint id){var l=Find(id);if(l==null)return;var b=l.Rooms.Single(r=>r.Id==l.Boss);p[8]=b.X;p[9]=b.Y;}
 // StartMap 包 (Packets.StartMap): 头 19B, 每怪 22B, Level 在怪记录 +12.
 // 房间跨阶段共用且 rooms.json Level=0 占位, 发包前按 BasisLevel 改写.
 public static byte[] ApplyMonsterLevel(byte[] packet,uint dungeonId){
  var l=Find(dungeonId);if(l==null||packet.Length<19)return packet;
  int count=packet[18];byte level=(byte)Math.Min(255,l.BasisLevel);
  for(int i=0;i<count;i++){int off=19+i*22+12;if(off<packet.Length)packet[off]=level;}
  return packet;
 }
 // ---- 经验修正 (characgrowtheventdungeon.etc 原文表) ----
 // [exp level bonus]: 按角色等级 1-100 的倍率 (17 级起 3.03, 100 级 1).
 private static readonly double[] ExpLevelBonus={1,1,1,1,1,1,1,1,1,1,1,1,1,1,1,1,3.03,3.49,4.02,4.61,4.68,5.32,6.02,5.56,6.25,7,7.01,8.64,8.76,8.92,9.78,9.89,10.88,11.93,13.05,14.23,16.64,18.07,19.57,21.16,20.74,22.33,24.01,25.76,27.6,36.39,38.87,41.46,44.16,46.98,45.34,44.42,47.08,46.29,64.66,59.21,66.96,61.78,69.43,68.52,61.61,64.75,67.98,65.28,67.44,73.76,76.19,70.41,72.72,72.1,61.61,63.46,60.13,61.92,59.05,49.75,51.22,48.34,49.15,47.13,44.46,44.99,45.54,45.03,174.32,269.24,214.96,182.59,207.39,187.05,142.5,128.39,119.05,140.89,130.25,130.58,122.81,114.16,107.68,1};
 // [exp penalty table] 与 [result exp penalty table] 原文逐值相同:
 // 键 -20..103, 按 (basisLevel - charLevel) 查 (键上限 103 = 120-17,
 // 与阶段10 basis120 / 最低17 级吻合; 下限 -20 为角色高于 basis 的截断).
 private static readonly double[] ExpPenaltyTable={0.1,0.1,0.2,0.3,0.4,0.5,0.6,0.7,0.8,0.9,1,1.1,1.1,1.1,1.1,1.1,1.1,1.1,1.1,1.1,1.1,1.1,1.1,1.1,1.1,1.1,1.1,1.1,1.1,1.1,1.1,1.1,1.1,1.1,1.1,1.2,1.2,1.2,1.2,1.2,1.2,1.2,1.2,1.2,1.2,1.275,1.275,1.275,1.275,1.275,1.275,1.275,1.275,1.275,1.275,1.16,1.16,1.16,1.16,1.16,1.16,1.16,1.16,1.16,1.16,1.055,1.055,1.055,1.055,1.055,1.055,1.055,1.055,1.055,1.055,0.96,0.96,0.96,0.96,0.96,0.96,0.96,0.96,0.96,0.96,0.873,0.873,0.873,0.873,0.873,0.873,0.873,0.873,0.873,0.873,0.873,0.873,0.873,0.873,0.873,0.794,0.794,0.794,0.794,0.794,0.794,0.794,0.794,0.794,0.794,0.7,0.7,0.7,0.7,0.7,0.7,0.7,0.7,0.7,0.7,0.7,0.7,0.7,0.7};
 public static double ExpBonus(int charLevel)=>charLevel>=1&&charLevel<=100?ExpLevelBonus[charLevel-1]:1.0;
 public static double ExpPenalty(int basisLevel,int charLevel)=>ExpPenaltyTable[Math.Clamp(basisLevel-charLevel,-20,103)+20];
 // 击杀/通关经验倍率 = 等级加成 x 等级差修正. 两表如何组合 etc 未注明,
 // 此组合为推断 (待实测); 表值本身为原文.
 public static double KillExpMultiplier(int basisLevel,int charLevel)=>ExpBonus(charLevel)*ExpPenalty(basisLevel,charLevel);
 public static double ClearExpMultiplier(int basisLevel,int charLevel)=>ExpBonus(charLevel)*ExpPenalty(basisLevel,charLevel);
 // ---- 徽记结算直发接口 (给奖励线调用) ----
 // 通关结算时把 count 个刃影徽记 (490022512) 直发进背包, 走
 // CharStore.GrantDungeonLoot 的 receipts 幂等: 同一 runKey 重复调用不重发.
 // 每图/每阶段发多少徽记 PVF/官方都没查到数值, 由调用方 (奖励线) 传 count,
 // 本方法不编造数量. 返回更新后的 CharRow; 背包满/参数非法返回 null;
 // 幂等命中返回 expected 本身. 调用方负责发 noti14 差量与 DIAG.
 // runKey 建议: $"{dungeonId}:{进入时间Ticks}" 或结算唯一键.
 public static CharRow GrantClearBadges(CharStore store,CharRow expected,uint dungeonId,long count,string runKey){
  if(store==null||expected==null||count<=0||string.IsNullOrEmpty(runKey)||!IsBladeSongDungeon(dungeonId))return null;
  return store.GrantDungeonLoot(expected,$"blade-song-badge:{dungeonId}:{runKey}",new List<(long,long)>{(BadgeItemId,count)});
 }
}
public static partial class Packets {
 private sealed record BladeRoom(uint Id,byte X,byte Y,long[][] Monsters);
 // 仿 SpecialDungeons.LoadSpecialDungeonRooms: 房间灌入 StartMapRooms.
 // 由 SpecialDungeons.cs 的 LoadSpecialDungeonRooms 末尾调用.
 private static void LoadBladeSongRooms(){using var f=typeof(Packets).Assembly.GetManifestResourceStream("FreshRoot.blade-dungeon-rooms.json")!;foreach(var r in JsonSerializer.Deserialize<BladeRoom[]>(f)!)StartMapRooms[r.Id]=(r.X,r.Y,r.Monsters.Select(m=>((ushort)m[0],(uint)m[1],(byte)m[2],(byte)m[3],(byte)m[4],(byte)m[5])).ToArray());}
 // 刃影击杀经验: monsterexp.tbl[basis] x etc 修正 (不叠通用 LevelPenalty,
 // etc 修正表已含等级差). difficultyIndex 0=普通, 与 MonsterKillExp 同口径.
 public static uint BladeKillExp(int basisLevel,int charLevel,int difficultyIndex){
  if(basisLevel<1||basisLevel>300)return 0;
  if(difficultyIndex<0||difficultyIndex>4)difficultyIndex=0;
  double step1=Math.Truncate((double)MonsterExpTable[basisLevel]*BladeSongDungeons.KillExpMultiplier(basisLevel,charLevel));
  double step2=Math.Truncate(step1*DifficultyExpRate[difficultyIndex]);
  return step2<0||step2>uint.MaxValue?0:(uint)step2;
 }
 // 刃影通关经验: clearByLevel[basis-1] x etc 修正 x 难度率 (ClearExpFor
 // 的 basis 表里没有刃影图, 故按 BasisLevel 直查).
 public static uint BladeClearExp(uint dungeonId,int charLevel,int difficultyIndex){
  var l=BladeSongDungeons.Find(dungeonId);if(l==null)return 0;
  if(l.BasisLevel<1||l.BasisLevel>ClearExpByLevel.Length)return 0;
  if(difficultyIndex<0||difficultyIndex>4)difficultyIndex=0;
  double num=Math.Floor((double)ClearExpByLevel[l.BasisLevel-1]*BladeSongDungeons.ClearExpMultiplier(l.BasisLevel,charLevel)*DifficultyExpRate[difficultyIndex]);
  return !double.IsFinite(num)||num<0||num>uint.MaxValue?0:(uint)num;
 }
}
