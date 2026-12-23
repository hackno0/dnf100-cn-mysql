using System;using System.Linq;using System.Text.Json;
using System.Collections.Generic;
namespace FreshRoot;
public static class SpecialDungeons {
 public sealed record Room(uint Id,byte X,byte Y);
 public sealed record Layout(uint Id,uint First,uint Boss,Room[] Rooms);
 public static readonly Lazy<Layout[]> Layouts=new(()=>{using var f=typeof(SpecialDungeons).Assembly.GetManifestResourceStream("FreshRoot.special-dungeon-layouts.json")!;return JsonSerializer.Deserialize<Layout[]>(f)!;});
 public static readonly Lazy<Layout[]> ExileBlackCrowLayouts=new(()=>{using var f=typeof(SpecialDungeons).Assembly.GetManifestResourceStream("FreshRoot.exile-blackcrow-layouts.json")!;return JsonSerializer.Deserialize<Layout[]>(f)!;});
 public static readonly Lazy<Layout[]> OzmaRaidLayouts=new(()=>{using var f=typeof(SpecialDungeons).Assembly.GetManifestResourceStream("FreshRoot.ozma-raid-layouts.json")!;return JsonSerializer.Deserialize<Layout[]>(f)!;});
 public static readonly Lazy<Layout[]> PreyFiendWarLayouts=new(()=>{using var f=typeof(SpecialDungeons).Assembly.GetManifestResourceStream("FreshRoot.prey-fiendwar-layouts.json")!;return JsonSerializer.Deserialize<Layout[]>(f)!;});
 // DIAG blade-song: 刃影 163 图经此注册 (DungeonRooms/ApplyInfo 复用);
 // 疲劳/单人/经验不吃特殊图豁免, GameServer 里走 blade-song 明确分支.
 // Keep the original source priority. Ordinary rooms now miss in two lookups.
 private static readonly Lazy<Dictionary<uint,Layout>> ByDungeon=new(()=>
     Layouts.Value.Concat(SiroccoChallengeDungeons.Layouts.Value).Concat(SiroccoDungeons.Layouts.Value)
         .Concat(ExileBlackCrowLayouts.Value).Concat(OzmaRaidLayouts.Value).Concat(PreyFiendWarLayouts.Value)
         .DistinctBy(l=>l.Id).ToDictionary(l=>l.Id));
 internal static void PrepareIndex() => _ = ByDungeon.Value;
 public static Layout Find(uint id)=>ByDungeon.Value.GetValueOrDefault(id)
     ?? BladeSongDungeons.ToSpecialLayout(BladeSongDungeons.Find(id));
 // Prey (kind 9): no single entry dungeon — the raid is entered per-dungeon
 // via the run's unlock set (START_RAID op 667 creates the run), so Entry
 // returns 0. Allows is the 15 Prey dungeon IDs (4988-4999, 5001-5003).
 // Sirocco (kind 10): guide entry is 100000231 (data only — no start op
 // wired); conquest dungeons do not go through Entry (op16 gate).
 // 黑鸦之境 (kind 11): 没有固定入口图, 由队长 op16 直接选 521/522-525/663.
 // Entry 返回 0 表示"无固定入口", 不走 StartSpecialDungeonAsync.
 public static uint Entry(byte kind,ushort mode)=>kind==11?0u:kind==10?SiroccoDungeons.Entry(kind,mode):kind==9?0u:kind==8?100000592u:kind==6?mode switch{0=>100000007u,2=>400000389u,3=>100000213u,6=>100002669u,_=>0u}:mode switch{0=>5416u,1=>5422u,2=>5436u,6=>100002670u,_=>0u};
 public static bool Allows(byte kind,ushort mode,uint id)=>kind==7?ExileRun.IsExileDungeon(id):kind==11?BlackCrowRun.IsBlackCrowDungeon(id):kind==12?CosmoFiendWarRun.IsCosmoFiendDungeon(id):kind==10?SiroccoDungeons.Allows(kind,mode,id):kind==9?PreyRun.IsPreyDungeon(id):kind==8?OzmaRun.IsOzmaDungeon(id):kind==6?id==Entry(kind,mode):kind==5&&mode switch{0=>id is >=5416 and <=5421,1=>id is >=5422 and <=5427,2=>id is >=5436 and <=5441,6=>id is >=100002670 and <=100002675,_=>false};
 public static void ApplyInfo(byte[] p,uint id){var l=Find(id);if(l==null)return;var b=l.Rooms.Single(r=>r.Id==l.Boss);p[8]=b.X;p[9]=b.Y;}
}
public static partial class Packets {
 private sealed record SpecialRoom(uint Id,byte X,byte Y,long[][] Monsters);
 private static void LoadSpecialDungeonRooms(){using var f=typeof(Packets).Assembly.GetManifestResourceStream("FreshRoot.special-dungeon-rooms.json")!;foreach(var r in JsonSerializer.Deserialize<SpecialRoom[]>(f)!)StartMapRooms[r.Id]=(r.X,r.Y,r.Monsters.Select(m=>((ushort)m[0],(uint)m[1],(byte)m[2],(byte)m[3],(byte)m[4],(byte)m[5])).ToArray());using var eb=typeof(Packets).Assembly.GetManifestResourceStream("FreshRoot.exile-blackcrow-rooms.json")!;foreach(var r in JsonSerializer.Deserialize<SpecialRoom[]>(eb)!)StartMapRooms[r.Id]=(r.X,r.Y,r.Monsters.Select(m=>((ushort)m[0],(uint)m[1],(byte)m[2],(byte)m[3],(byte)m[4],(byte)m[5])).ToArray());using var oz=typeof(Packets).Assembly.GetManifestResourceStream("FreshRoot.ozma-raid-rooms.json")!;foreach(var r in JsonSerializer.Deserialize<SpecialRoom[]>(oz)!)StartMapRooms[r.Id]=(r.X,r.Y,r.Monsters.Select(m=>((ushort)m[0],(uint)m[1],(byte)m[2],(byte)m[3],(byte)m[4],(byte)m[5])).ToArray());using var pf=typeof(Packets).Assembly.GetManifestResourceStream("FreshRoot.prey-fiendwar-rooms.json")!;foreach(var r in JsonSerializer.Deserialize<SpecialRoom[]>(pf)!)StartMapRooms[r.Id]=(r.X,r.Y,r.Monsters.Select(m=>((ushort)m[0],(uint)m[1],(byte)m[2],(byte)m[3],(byte)m[4],(byte)m[5])).ToArray());SiroccoChallengeDungeons.LoadRooms();SiroccoDungeons.LoadRooms();LoadBladeSongRooms();} // DIAG blade-song: 灌入刃影 199 房
}
