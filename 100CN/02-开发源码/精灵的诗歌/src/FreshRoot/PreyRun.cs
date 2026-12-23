using System;
using System.Linq;
using System.Collections.Generic;
namespace FreshRoot;
// CN100 etc/raid/prey/prey.etc. Preserve the older, separate normal map set.
// The first actual typed guide dungeon fixes SINGLE TYPE for this run.
public sealed partial class PreyRun {
 public const long EntryCostItem = 10308560L;
 public const long EntryCostItemGuide = 10309342L;
 public const int EntryCostCount = 1;
 public const int DailyEntryCap = 1;
 public const int WeeklyEntryCap = 2;
 public const int MinLevel = 95;
 public const int MemberMax = 12;
 public const int TotalSeconds = 3600;
 public const int CoinLimit = 4;
 public const int MinimalClears = 2;
 public const int GuideCoinLimit = 5;
 public enum Route { None, Raid, Guide, Normal }
 public Route Path { get; private set; }
 public int Branch { get; private set; } = -1;
 public static readonly uint[] Sanctuaries = { 4995u, 4996u, 4997u, 4998u };
 public static readonly uint[] NormalSanctuaries = { 400000039u, 400000040u, 400000041u, 400000042u };
 public static readonly uint[] Courtyards = { 4991u, 4992u, 400000035u, 400000036u, 291100386u, 291100387u };
 public static Route PathFor(uint id) => id switch {
  (>= 4988 and <= 4999) or (>= 5001 and <= 5003) => Route.Raid,
  291100382 or (>= 291100384 and <= 291100397) => Route.Guide,
  >= 400000032 and <= 400000046 => Route.Normal,
  _ => Route.None
 };
 public static int TypeFor(uint id) => id switch {
  291100387 or 291100389 or 291100391 or 291100393 => 0,
  291100386 or 291100388 or 291100390 or 291100392 => 1,
  _ => -1
 };
 public static bool IsPreyDungeon(uint id) => PathFor(id) != Route.None;
 public static bool IsPhase1(uint id) => id is (>=4988 and <=4998) or
  (>=400000032 and <=400000042) or 291100382 or (>=291100384 and <=291100393);
 public static bool IsPhase2(uint id) => IsPreyDungeon(id) && !IsPhase1(id);
 public static bool IsSanctuary(uint id) => Sanctuaries.Contains(id) || NormalSanctuaries.Contains(id) ||
  id is >=291100390 and <=291100393;
 public static bool IsSkyNest(uint id) => id is 5003 or 400000046 or 291100397;
 public static bool IsScenery(uint code) => code is 61457 or 110681 or 107002171;
 public int CurrentCoinLimit => Path==Route.Guide ? GuideCoinLimit : CoinLimit;
 private readonly Dictionary<uint,uint> entered = new();
 private readonly Dictionary<uint,HashSet<uint>> credited = new();
 public uint Id;
 internal RaidAdmission Admission;
 public byte Phase;
 public bool Finished;
 public bool Failed;
 public DateTimeOffset StartedAt;
 internal DateTimeOffset SecondPhaseStartedAt { get; private set; }
 public DateTimeOffset ExpiresAt;
 public bool NestEntered;
 public readonly HashSet<uint> Cleared = new();
 public int CourtyardsCleared;
 public readonly Dictionary<uint, int> ClearedP1ByChar = new();
 public readonly HashSet<uint> ClearedP2BossByChar = new();
 // Raid markers set by clients via cmd 663 RAID_SET_SYMBOL (key -> value).
 public readonly Dictionary<uint, byte> Symbols = new();
 public int CoinsUsed;
 public PreyRun(uint leaderCharId, DateTimeOffset now) {
  Id = 0xC90000u | (leaderCharId & 0xFFFFu);
  Phase = 1; StartedAt = now; ExpiresAt = now.AddSeconds(TotalSeconds);
 }
 public void Tick(DateTimeOffset now) {
  if (Finished || Failed) return;
  if (now >= ExpiresAt) Failed = true;
  else TickFlight(now);
 }
 public uint Remaining(DateTimeOffset now) {
  if (Finished || Failed) return 0;
  return (uint)Math.Clamp(Math.Ceiling((ExpiresAt - now).TotalSeconds), 0, TotalSeconds);
 }
 public bool PhaseComplete => Phase == 1 && (Path switch {
  Route.Raid => Sanctuaries.All(Cleared.Contains),
  Route.Normal => NormalSanctuaries.All(Cleared.Contains),
  Route.Guide when Branch==0 => Cleared.Contains(291100391) && Cleared.Contains(291100393),
  Route.Guide when Branch==1 => Cleared.Contains(291100390) && Cleared.Contains(291100392),
  _ => false
 });
 public bool RaidComplete => Phase == 2 && Cleared.Any(IsSkyNest);
 // FIX-0011 8921. The solo raid has three native defence maps. Reuse a
 // cleared one for a new tower force without counting the original defenders,
 // granting an extra sanctuary or adding a second first-clear receipt.
 private DateTimeOffset[] nextForce=new DateTimeOffset[2];
 private int pendingForces,encounters,intercepts;
 private uint defending;
 private bool SoloTowers => Phase==1 && !Finished && !Failed && Path==Route.Raid &&
  Admission is {Paid:EntryCostItem,Paths:RaidPath.PreyRaid,Members.Length:1};
 private void AdvanceTowers(DateTimeOffset now) {
  if (!SoloTowers) return;
  for (int i=0;i<2;i++) {
   if (nextForce[i]==default) nextForce[i]=StartedAt.AddSeconds(180);
   if (now<nextForce[i]) continue;
   int due=1+(int)((now-nextForce[i]).TotalSeconds/180);
   pendingForces+=due;
   nextForce[i]=nextForce[i].AddSeconds(180*due);
  }
 }
 internal bool InterceptGoal(uint character) => Admission is {Paid:EntryCostItem,Paths:RaidPath.PreyRaid,Members.Length:1} &&
  Admission.Members[0].Id==character && intercepts>=5 && encounters<=7;
 internal string DefenceHint => $"阻击援军 {intercepts}/5，已遭遇 {encounters}/7。初始阻击不计，两座魔塔各每 180 秒派出一队，攻破后延至 360 秒。回到已清的阻击图迎击，随后通关攻坚战。";

 public bool CanEnter(uint id, DateTimeOffset now) {
  Tick(now);
  if (Finished || Failed || !IsPreyDungeon(id) || defending!=0 && defending!=id) return false;
  if (SoloPrey && Phase==2 && PathFor(id)==Path && IsPhase2(id))
   return CanVisitSky(id,now);
  if (Cleared.Contains(id)) {
   if (id is <4988 or >4990 || !SoloTowers) return false;
   AdvanceTowers(now);
   return defending==id || defending==0 && pendingForces>0;
  }
  if (Path != Route.None && PathFor(id) != Path) return false;
  if (Branch >= 0 && TypeFor(id) >= 0 && Branch != TypeFor(id)) return false;
  if (Phase == 1 && !IsPhase1(id) || Phase == 2 && !IsPhase2(id)) return false;
  if (id is 4999 or 5001 or 400000043 or 400000044 && !NestEntered) return false;
  return id != 291100397 || Cleared.Contains(291100394);
 }
 public bool Enter(uint id, uint character, DateTimeOffset now) {
  if (character==0 || !CanEnter(id,now)) return false;
  if (SoloPrey && (Admission.Members[0].Id!=character || entered.TryGetValue(character,out uint prior) && prior!=id)) return false;
  if (Cleared.Contains(id) && !SoloSkyVisit(id)) {
   if (Admission.Members[0].Id!=character) return false;
   if (defending!=0) return defending==id && Inside(id,character);
   if (!Credited(id,character)) return false;
   if (pendingForces<=0 || entered.ContainsKey(character)) return false;
   --pendingForces;
   ++encounters;
   defending=id;
  }
  Path = PathFor(id);
  if (TypeFor(id)>=0) Branch = TypeFor(id);
  if (IsSkyNest(id)) NestEntered = true;
  entered[character] = id;
  return true;
 }
 public void Leave(uint character,bool cleared=false) {
  if (!entered.Remove(character,out var dungeon)) return;
  bool repeat=defending==dungeon;
  if (repeat) defending=0;
  if (!cleared && (repeat || !Cleared.Contains(dungeon)) && !entered.ContainsValue(dungeon))
   FailedDefence(dungeon,DateTimeOffset.UtcNow);
  if (IsSkyNest(dungeon) && !entered.Values.Any(IsSkyNest)) {
   NestEntered=false;
   if (SoloPrey) FinishNestVisit(cleared);
  }
 }
 public bool Inside(uint id, uint character) => entered.TryGetValue(character,out uint current) && current==id;
 public bool Credited(uint id, uint character) =>
  defending!=id && credited.TryGetValue(character,out var maps) && maps.Contains(id);
 public bool MarkCleared(uint id, uint charId, DateTimeOffset now) {
  if (!Inside(id,charId)) return false;
  if (defending==id && SoloTowers && Admission.Members[0].Id==charId) {
   Tick(now);
   if (Failed) return false;
   ++intercepts;
   Leave(charId,cleared:true);
   CoinsUsed=0;
   return true;
  }
  if (SoloSkyVisit(id) && Cleared.Contains(id)) {
   if (Admission.Members[0].Id!=charId || !CanEnter(id,now)) return false;
   Leave(charId,cleared:true);
   CoinsUsed=0;
   StoreSkySupport(id,now);
   FlightOnClear(id,now);
   return true;
  }
  if (Credited(id,charId)) return false;
  // Party members receive the same boss event in sequence. Only the first
  // advances the run, each member must have entered that map and killed its boss.
  bool first=!Cleared.Contains(id);
  if (Failed || first && !CanEnter(id,now)) return false;
  if (!credited.TryGetValue(charId,out var maps)) credited[charId]=maps=new();
  maps.Add(id);
  Leave(charId,cleared:true);
  if (IsPhase1(id)) ClearedP1ByChar[charId]=maps.Count(IsPhase1);
  if (IsSkyNest(id)) ClearedP2BossByChar.Add(charId);
  if (!first) return false;
  if (SoloTowers && id is 4993 or 4994) {
   AdvanceTowers(now);
   nextForce[id-4993]=now.AddSeconds(360);
  }
  Cleared.Add(id);
  CoinsUsed=0;
  if (Courtyards.Contains(id)) CourtyardsCleared++;
  if (PhaseComplete) { Phase=2; SecondPhaseStartedAt=now; }
  if (SoloSkyVisit(id)) StoreSkySupport(id,now);
  if (IsSkyNest(id)) Finished=true;
  FlightOnClear(id,now);
  return true;
 }
 public bool RewardEligible(uint charId) => Finished && !Failed && RaidComplete &&
  credited.TryGetValue(charId,out var maps) && maps.Count>=MinimalClears &&
  ClearedP2BossByChar.Contains(charId);
 // RAID_SET_TIMER (S4 noti 597) body, S100 AntonPackets.Timer format
 // (same as OzmaRun.TimerPacket): U8 kind / U32 dungeon / U32 due / U32 remaining.
 public byte[] TimerPacket(DateTimeOffset now) {
  Tick(now);
  var p = new List<byte> { 0 };
  Wire.PutU32(p, 0);
  Wire.PutU32(p, (uint)Math.Max(0, ExpiresAt.ToUnixTimeSeconds()));
  Wire.PutU32(p, Remaining(now));
  return p.ToArray();
 }
 // RAID_ENTRY_COST_INFO (S4 noti 599) body, S100 AntonPackets.Cost format
 // (same as OzmaRun.CostPacket): U32 1 / U16 charId / U8 ready / U16 itemCount.
 public static byte[] CostPacket(ushort charId, bool ready, long itemCount) {
  var p = new List<byte>();
  Wire.PutU32(p, 1); Wire.PutU16(p, charId); p.Add(ready ? (byte)1 : (byte)0);
  Wire.PutU16(p, (ushort)Math.Clamp(itemCount, 0, 65535));
  return p.ToArray();
 }
}
