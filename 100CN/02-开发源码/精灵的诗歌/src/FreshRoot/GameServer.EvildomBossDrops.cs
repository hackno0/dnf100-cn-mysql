using System;using System.IO;using System.Linq;using System.Collections.Generic;using System.Text.Json;using System.Threading.Tasks;
namespace FreshRoot;
public static class EvildomBossRewards {
 public sealed record Pool(int Rarity,int Weight,int[] Items);
 public sealed record Catalog(int Material,Pool[] Pools);
 private static readonly Lazy<Catalog> Data=new(()=>{using var f=typeof(EvildomBossRewards).Assembly.GetManifestResourceStream("FreshRoot.evildom-boss-runes.json")!;var c=JsonSerializer.Deserialize<Catalog>(f)!;if(c.Pools.Sum(p=>p.Weight)!=10000||c.Pools.Any(p=>p.Items.Length==0))throw new InvalidDataException("Invalid PVF rune reward pool");return c;});
 // The true Evildom reward groups belong to the reserved throne card.
 // Keep just the existing material on the floor; never duplicate rune rewards
 // from the compensation boosters 10312082..84.
 internal static long Material=>Data.Value.Material;

 internal static List<(long Item,long Count)> Exile(CharRow row,ushort mode,Random random){
  if(mode is not (ExileRun.ModeGuide or ExileRun.ModeNormal or ExileRun.ModeSolo))
   throw new InvalidDataException("Unsupported Exile reward mode");
  // Use the native exile pool, not the lower-level Evildom pool.
  // Keep this edition's ground counts and extra-box rate. The separate
  // compensation booster 10318062 does not establish live boss rates.
  int count=mode==ExileRun.ModeNormal?16:random.Next(9,11);
  var result=new List<(long,long)>();
  AppendRunes(row,result,10317433,count,random);
  if(random.Next(2)==0)result.Add((10317422,5));
  return result;
 }

 private static void AppendRunes(CharRow row,List<(long,long)> result,long source,int count,Random random){
  var box=RuneBook.Box(source)??throw new InvalidDataException("缺少原版符文表。");
  for(int i=0;i<count;i++){
   var rune=RuneBook.DrawBox(row,box,random);
   if(rune is not {Family:0})throw new InvalidDataException("副本符文没有对应产物。");
   result.Add((rune.Item,1));
  }
 }
 public static int RuneRarity(uint itemId){foreach(var p in Data.Value.Pools)if(Array.IndexOf(p.Items,(int)itemId)>=0)return p.Rarity;return 1;}
 public static int MaxRuneRarity => Data.Value.Pools.Max(p=>p.Rarity);
 public static uint DrawRune(int targetRarity,Random random){
  var pool=Data.Value.Pools.FirstOrDefault(p=>p.Rarity==targetRarity)??throw new InvalidDataException("Rune rarity pool unavailable");
  return (uint)pool.Items[random.Next(pool.Items.Length)];
 }
 public static uint DrawRandomRune(Random random){
  int roll=random.Next(10000);
  foreach(var pool in Data.Value.Pools){if(roll<pool.Weight)return (uint)pool.Items[random.Next(pool.Items.Length)];roll-=pool.Weight;}
  var fallback=Data.Value.Pools[0];return (uint)fallback.Items[random.Next(fallback.Items.Length)];
 }
}
public static partial class Packets {
 public static bool IsRoomBossActor(uint map,ushort actor)=>StartMapRooms.TryGetValue(map,out var room)&&room.Item3.Any(m=>m.Item1==actor&&m.Item4==3);
}
public sealed partial class GameServer {
 private async Task<bool> SendEvildomBossDropsAsync(Stream stream,GameSession s,ushort actor,bool modEnemy){
  if(s.SpecialRunKind!=5||s.Evildom==null||DateTimeOffset.UtcNow>=s.Evildom.ExpiresAt||!s.Evildom.Roles.TryGetValue(s.DungeonId,out byte role)||role!=4||SpecialDungeons.Find(s.DungeonId)?.Boss!=s.MapId||!Packets.IsRoomBossActor(s.MapId,actor))return false;
  if(!CurrentPlayer(s)||!s.Evildom.SealsCleared||!CharStore.EvildomPaid(s.Selected,s.Evildom))return false;
  var rewards=new List<(long Item,long Count)>{(EvildomBossRewards.Material,1)};var drops=new List<DungeonGroundDrop>();
  ushort scene=(ushort)(1000+s.GroundDrops.Count);
  foreach(var item in rewards){uint key=(uint)(70000+scene);var drop=new DungeonGroundDrop(key,scene++,item.Item,item.Count,s.MapId);s.GroundDrops[key]=drop;drops.Add(drop);}
  await SendAsync(stream,s,0,38,EnemyGround(s,modEnemy,actor,0,drops),"evildom-boss-ground38");
  _log.Write($"DIAG evildom-boss-ground char={s.Selected.Id} map={s.MapId} actor={actor} rows={drops.Count}");return true;
 }
}
