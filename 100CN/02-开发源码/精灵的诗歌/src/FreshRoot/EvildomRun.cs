using System;
using System.Linq;
using System.Collections.Generic;
namespace FreshRoot;
// One operation shared by every member: room loads and retreats never recreate it.
public sealed class EvildomRun {
 public readonly DateTimeOffset StartedAt;
 public readonly ushort Mode;
 public DateTimeOffset ExpiresAt;
 internal static bool Final(uint dungeon)=>dungeon is 5416 or 5422 or 5436 or 100002670;
 internal static bool Defeated(GameSession s){
  if(s.SpecialRunKind!=5 || s.Evildom==null || !s.Evildom.Roles.ContainsKey(s.DungeonId) ||
     SpecialDungeons.Find(s.DungeonId)?.Boss!=s.MapId || !s.KilledByMap.TryGetValue(s.MapId,out var kills))return false;
  var foes=Packets.BaseRoomMonsters(s.MapId);
  return foes.Any(m=>m.Item4==3) && foes.All(m=>kills.Contains(m.Item1));
 }
 public readonly Dictionary<uint,byte> Roles;
 public readonly HashSet<uint> Cleared=new();
 public EvildomRun(ushort mode,DateTimeOffset now){
  StartedAt=now;Mode=mode;
  ExpiresAt=now.AddSeconds(3000);
  uint throne=SpecialDungeons.Entry(5,mode);
  byte[] roles={0,1,2,3};System.Security.Cryptography.RandomNumberGenerator.Shuffle(roles.AsSpan());
  int i=0;Roles=SpecialDungeons.Layouts.Value.Where(l=>l.Id>=throne&&l.Id<throne+5).ToDictionary(l=>l.Id,l=>l.Id==throne?(byte)4:roles[i++]);
 }
 public uint Remaining(DateTimeOffset now)=>Completed?0u:(uint)Math.Clamp(Math.Ceiling((ExpiresAt-now).TotalSeconds),0,3000);
 public bool Completed=>Roles.Any(p=>p.Value==4&&Cleared.Contains(p.Key));
 // Native N1659 roles: 0 key, 1 magic circle, 2 sword, 3 shield, 4 throne.
 // The client applies attack bonuses from cleared sword/shield rows; never scale base STR/INT.
 public int DamageBuffPercent=>Math.Min(30,15*Roles.Count(p=>p.Value is 2 or 3&&Cleared.Contains(p.Key)));
 public bool SealsCleared=>Roles.Where(p=>p.Value is 0 or 1).All(p=>Cleared.Contains(p.Key));
 public byte Status(uint id)=>Cleared.Contains(id)?(byte)2:Roles[id]==4&&!SealsCleared?(byte)1:(byte)0;
 public bool CanEnter(uint id,DateTimeOffset now)=>Remaining(now)>0&&!Completed&&Roles.ContainsKey(id)&&Status(id)==0;
 public byte[] Packet(DateTimeOffset now){var p=new List<byte>{Remaining(now)==0||Completed?(byte)3:(byte)2,Completed?(byte)1:(byte)0};Wire.PutU32(p,Remaining(now));Wire.PutU32(p,(uint)Roles.Count);foreach(var r in Roles.OrderBy(p=>p.Key)){Wire.PutU32(p,r.Key);p.Add(0);p.Add(r.Value);p.Add(Status(r.Key));}return p.ToArray();}
}
