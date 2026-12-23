using System;
using System.Linq;
using System.Collections.Generic;
namespace FreshRoot;
// Ozma raid run state: one object shared by every member (cf. EvildomRun).
// All numbers from the client Script.pvf Contents/2021/Ozma_Raid/etc/ozma.etc
// (8586 lines, extracted 2026-12-07):
//   PHASE MAX 2, PHASE TIME OVER 1800 1200, PHASE BREAK TIME 300,
//   RAID MEMBER MAX 12, RAID START MINIMUM MEMBER 1, RAID PARTY MAX 3,
//   DISCONN MEMBER WAIT TIME 300, ENTRY COST 490021188 x1, RETRY 1,
//   WEEKLY CLEAR COUNT 2, REVIVAL TIME 20 20,
//   SANITY START 100 / MAX 100 / LIMIT EXPAND MAX 130 /
//   THRONE OF THE CHAOS ENTER LIMIT 80 / RETURN VILLAGE 10 / REVIVAL COIN 50.
// Unlock rules: INIT STATE open/hide per dungeon (see Phase1Open); the
// cross-dungeon unlock chain (liberation -> main, area_1 -> area_2) is the
// simplified rule from the wiki flow — ozma.etc does not spell out the exact
// unlock edges, so this is 待真机验证 (see ozma-flow report §8).
public sealed partial class OzmaRun {
 public const long EntryCostItem = 490021188L;
 public const int EntryCostCount = 1;
 public const int WeeklyClearCap = 2;
 public const int DailyEntryCap = 1;
 public const int Phase1Seconds = 1800;
 public const int Phase2Seconds = 1200;
 public const int BreakSeconds = 300;
 public const int MemberMax = 12;
 public const int MinLevel = 100;
 public const int ElinosDelaySeconds = 300;
 public const int SanityStart = 100;
 public const int SanityMax = 100;
 public const int SanityExpandMax = 130;
 public const int ThroneEnterSanity = 80;
 public static readonly uint[] Phase1Dungeons = { 100000607u, 100000592u, 100000594u, 100000595u, 100000593u, 100000596u, 100000597u, 100000599u, 100000600u, 100000598u, 100000601u, 100000602u, 100000604u, 100000606u, 100000605u, 100000603u };
 public static readonly uint[] Phase1Open = { 100000592u, 100000593u, 100000594u, 100000595u, 100000602u, 100000604u, 100000605u, 100000606u };
 public static readonly uint[] Phase1Main = { 100000596u, 100000601u, 100000603u };
 public static readonly uint[] Phase1Chaos = { 100000595u, 100000600u, 100000606u };
 public static readonly uint[] Phase2Dungeons = { 100000610u, 100000611u, 100000612u, 100000608u, 100000609u };
 public static readonly uint[] Phase2Throne = { 100000610u, 100000611u, 100000612u };
 public static readonly uint[] GuidePhase1 = { 400001551u, 400001552u, 400001553u, 400001554u };
 public static readonly uint[] SquadPhase1 = { 400001556u, 400001557u, 400001558u, 400001559u };
 public static bool IsGuideDungeon(uint id) => id is >= 400001551u and <= 400001555u;
 public static bool IsSquadDungeon(uint id) => id is >= 400001556u and <= 400001560u;
 public static bool IsOzmaDungeon(uint id) => id is (>= 100000592u and <= 100000612u) or (>= 400001551u and <= 400001560u);
 public static bool IsPhase1(uint id) => Phase1Dungeons.Contains(id) || GuidePhase1.Contains(id) || SquadPhase1.Contains(id);
 public static bool IsPhase2(uint id) => Phase2Dungeons.Contains(id) || id is 400001555u or 400001560u;
 public static bool IsPhase2Final(uint id) => id is 100000612u or 400001555u or 400001560u;
 internal RaidAdmission Admission;
    public uint Id;
 public byte Phase;
 public bool InBreak;
 public bool Finished;
 public bool Failed;
 public DateTimeOffset PhaseStartedAt;
 public DateTimeOffset ExpiresAt;
 public DateTimeOffset BreakEndsAt;
 public readonly HashSet<uint> Cleared = new();
 public HashSet<uint> Unlocked { get; private set; } = new();
 public int ChaosLevel;
 public readonly Dictionary<uint, byte> Symbols = new();
 public OzmaRun(uint leaderCharId, DateTimeOffset now) {
  Id = 0xC80000u | (leaderCharId & 0xFFFFu);
  Phase = 1; PhaseStartedAt = now; ExpiresAt = now.AddSeconds(Phase1Seconds);
  foreach (var d in Phase1Open) Unlocked.Add(d);
  foreach (var d in GuidePhase1) Unlocked.Add(d);
  foreach (var d in SquadPhase1) Unlocked.Add(d);
 }
 public void Tick(DateTimeOffset now) {
  if (Finished || Failed) return;
  if (InBreak && now >= BreakEndsAt) { InBreak = false; Phase = 2; PhaseStartedAt = now; ExpiresAt = now.AddSeconds(Phase2Seconds); Unlocked.Clear(); foreach (var d in new uint[] { 100000610u, 100000609u, 400001555u, 400001560u }) Unlocked.Add(d); }
  else if (!InBreak && now >= ExpiresAt) Failed = true;
 }
 public uint Remaining(DateTimeOffset now) {
  if (Finished || Failed) return 0;
  var end = InBreak ? BreakEndsAt : ExpiresAt;
  return (uint)Math.Clamp(Math.Ceiling((end - now).TotalSeconds), 0, 3000);
 }
 public bool PhaseComplete => Phase==1 && (Admission?.Paid switch
 {
     490021188 => Phase1Main.All(Cleared.Contains),
     490021190 => (Cleared.Contains(400001552u) && (Cleared.Contains(400001551u) || Cleared.Contains(400001553u))) ||
                  (Cleared.Contains(400001557u) && (Cleared.Contains(400001556u) || Cleared.Contains(400001558u))),
     _ => false
 });
 public bool RaidComplete => Phase == 2 && (Cleared.Contains(100000612u) || Cleared.Contains(400001555u) || Cleared.Contains(400001560u));
 public byte Status(uint id) => CanRevisitKhazanSupport(id,DateTimeOffset.UtcNow) ? (byte)0 :
     Cleared.Contains(id) ? (byte)2 : Unlocked.Contains(id) ? (byte)0 : (byte)1;
 public bool CanEnter(uint id, DateTimeOffset now)
    {
        if (Admission!=null && !Admission.Allows(id)) return false;
  Tick(now);
  if (Finished || Failed || !StageOpen(id,now) ||
      SoloNormal && id is >=100000608 and <=100000612 && now<SoloRetry) return false;
  if (InBreak && IsPhase2(id)) { InBreak = false; Phase = 2; PhaseStartedAt = now; ExpiresAt = now.AddSeconds(Phase2Seconds); Unlocked.Clear(); foreach (var d in new uint[] { 100000610u, 100000609u, 400001555u, 400001560u }) Unlocked.Add(d); }
  if (InBreak) return false;
  if (!IsOzmaDungeon(id) || !Unlocked.Contains(id) ||
      (Cleared.Contains(id) && !CanRevisitKhazanSupport(id,now))) return false;
  if (Phase == 1 && !IsPhase1(id)) return false;
  if (Phase == 2 && !IsPhase2(id)) return false;
  if (id == 100000607u && (now - PhaseStartedAt).TotalSeconds < ElinosDelaySeconds) return false;
  // 个人理智只在选图核对。通关时不能再次要求 80 点。
  return Remaining(now) > 0;
 }
 // Returns true when this clear newly unlocks something or ends a phase.
 public bool MarkCleared(uint id, DateTimeOffset now) {
  if (Admission!=null && (Admission.Paid==0 || !Admission.Allows(id))) return false;
  if (!CanEnter(id,now) || !Cleared.Add(id)) return false;
  // A successful main room ends its own hard route. Do not allow adding a
  // harder level by returning later, or count the guide's shared maps as hard.
  if (id==100000596) Unlocked.Remove(100000595);
  if (id==100000601) Unlocked.Remove(100000600);
  if (id==100000603) Unlocked.Remove(100000606);
  if (Admission?.Paid==490021188 && Phase1Chaos.Contains(id))
      ChaosLevel=Phase1Chaos.Count(Cleared.Contains);
  if (id == 100000594u) Unlocked.Add(100000596u);
  if (id == 100000599u) Unlocked.Add(100000601u);
  if (id == 100000604u) Unlocked.Add(100000603u);
  if (Cleared.Contains(100000596u) && Cleared.Contains(100000603u))
   foreach (var d in new uint[] {100000597,100000598,100000599,100000600}) Unlocked.Add(d);
  if (id is 400001551 or 400001553 or 400001556 or 400001558)
   foreach (var d in new uint[] {100000598,100000599,100000600}) Unlocked.Add(d);
  if (Phase == 1 && PhaseComplete) { FirstExit=id; InBreak = true; BreakEndsAt = now.AddSeconds(BreakSeconds); return true; }
  if (Phase == 2) {
   if (id == 100000610u) Unlocked.Add(100000611u);
   if (id == 100000611u) Unlocked.Add(100000608u);
   // 单人达到王座伤害阈值后可先转战 608，但不提前跳过两侧王座。
   if (id is 100000608u or 100000611u && Cleared.Contains(100000608u) &&
       (!SoloThrone || Cleared.Contains(100000610u) && Cleared.Contains(100000611u)))
       Unlocked.Add(100000612u);
   if (IsPhase2Final(id)) { LastExit=id; Finished = true; return true; }
  }
  return true;
 }
 // RAID_SET_TIMER (S4 noti 597) body, S100 AntonPackets.Timer format:
 // U8 kind / U32 dungeon / U32 due(unix) / U32 remaining.
 public byte[] TimerPacket(DateTimeOffset now) {
  Tick(now);
  var p = new List<byte> { 0 };
  Wire.PutU32(p, 0);
  long due = (InBreak ? BreakEndsAt : ExpiresAt).ToUnixTimeSeconds();
  Wire.PutU32(p, (uint)Math.Max(0, due));
  Wire.PutU32(p, Remaining(now));
  return p.ToArray();
 }
 // RAID_ENTRY_COST_INFO (S4 noti 599) body, S100 AntonPackets.Cost format:
 // U32 1 / U16 charId / U8 ready / U16 itemCount.
 public static byte[] CostPacket(ushort charId, bool ready, long itemCount) {
  var p = new List<byte>();
  Wire.PutU32(p, 1); Wire.PutU16(p, charId); p.Add(ready ? (byte)1 : (byte)0);
  Wire.PutU16(p, (ushort)Math.Clamp(itemCount, 0, 65535));
  return p.ToArray();
 }
}
