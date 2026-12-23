using System;using System.Collections.Generic;using System.Linq;using System.Text.Json;
namespace FreshRoot;
public static class TutorialCatalog {
 public sealed record Route(int Job,int Grow,uint Dungeon,int[] Town,int[] Position,bool EventOnly);
 public sealed record Tile(uint Id,byte X,byte Y);
 public sealed record Layout(uint Id,byte Maze,byte BossX,byte BossY,Tile[] Rooms);
 public sealed record Room(uint Id,byte X,byte Y,long[][] Monsters,int[] Enemies,Dictionary<ushort,uint> Indexes,Dictionary<ushort,uint> Teams);
 private sealed record Data(Route[] Routes,Layout[] Layouts,Room[] Rooms);
 private static readonly Lazy<Data> Source=new(()=>{using var input=typeof(TutorialCatalog).Assembly.GetManifestResourceStream("FreshRoot.tutorial-data.json")!;return JsonSerializer.Deserialize<Data>(input)!;});
 public static Route[] Routes=>Source.Value.Routes;
 public static Layout[] Layouts=>Source.Value.Layouts.GroupBy(x=>x.Id).Select(x=>x.Last()).ToArray();
 public static Room[] Rooms=>Source.Value.Rooms.GroupBy(x=>x.Id).Select(x=>x.Last()).ToArray();
 public static Route For(CharRow row)=>Routes.FirstOrDefault(x=>x.Job==row.Job&&x.Grow==(CharStore.GetGrowType(row)&15)&&x.EventOnly)??Routes.Single(x=>x.Job==row.Job&&!x.EventOnly);
 // Lookup must select the last original entry for duplicate IDs, just like
 // GroupBy(...).Last(), without rebuilding the full lists for individual IDs.
 public static Layout Find(uint dungeon){
     var layouts=Source.Value.Layouts;
     for(int i=layouts.Length-1;i>=0;i--)if(layouts[i].Id==dungeon)return layouts[i];
     return null;
 }
 public static Room Map(uint map){
     var rooms=Source.Value.Rooms;
     for(int i=rooms.Length-1;i>=0;i--)if(rooms[i].Id==map)return rooms[i];
     return null;
 }
 public static bool IsTutorial(uint dungeon)=>Find(dungeon)!=null;
 public static bool IsBoss(uint map)=>Layouts.Any(l=>l.Rooms.Any(r=>r.Id==map&&r.X==l.BossX&&r.Y==l.BossY));
 public static void ApplyInfo(byte[] info,uint dungeon){var l=Find(dungeon);if(l==null)return;info[7]=l.Maze;info[8]=l.BossX;info[9]=l.BossY;}
}
public static partial class Packets {
 private static void LoadTutorialRooms(){foreach(var r in TutorialCatalog.Rooms){if(r.Id>=53127&&r.Id<=53130)continue;StartMapRooms[r.Id]=(r.X,r.Y,r.Monsters.Select(m=>((ushort)m[0],(uint)m[1],(byte)m[2],(byte)m[3],m[5]==255?(byte)0:(byte)m[4],(byte)m[5])).ToArray());}}
}
