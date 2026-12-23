using System;
using System.Collections.Generic;
using System.Linq;

namespace FreshRoot;

// Sirocco raid guide/squad run state — DATA/FRAMEWORK ONLY (see
// SiroccoDungeons.cs: no start op is wired, so no code path creates
// this yet). Mirrors OculusRun/EvildomRun shape for the day the
// guide-mode start op is captured live.
// Guide rules (17173 + PVF .dgn): coin limit 4 per dungeon, phase 1
// 40 min + 5 min standby + phase 2 40 min, flip reward needs >= 2
// dungeon clears, entry consumes NO fatigue (.dgn [no fatigue] +
// [enter without fatigue] 1), weekly 2 / daily 1 (shared across the
// 4 raid modes).
public sealed partial class SiroccoRun
{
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
    internal readonly Dictionary<int,HashSet<uint>> ChallengeEntries = new();
    public readonly Dictionary<uint, byte> Symbols = new();
    public int CoinsUsed;

    public SiroccoRun(uint leaderCharId, DateTimeOffset now)
    {
        Id = 0xC90000u | (leaderCharId & 0xFFFFu);
        Phase = 1;
        PhaseStartedAt = now;
        ExpiresAt = now.AddSeconds(SiroccoDungeons.Phase1Seconds);
    }

    public void Tick(DateTimeOffset now)
    {
        if (Finished || Failed) return;
        if (InBreak && now >= BreakEndsAt)
        {
            InBreak = false;
            Phase = 2;
            PhaseStartedAt = now;
            ExpiresAt = now.AddSeconds(SiroccoDungeons.Phase2Seconds);
        }
        else if (!InBreak && now >= ExpiresAt) Failed = true;
    }

    public uint Remaining(DateTimeOffset now)
    {
        if (Finished || Failed) return 0;
        var end = InBreak ? BreakEndsAt : ExpiresAt;
        return (uint)Math.Clamp(Math.Ceiling((end - now).TotalSeconds), 0, 3000);
    }

    // Flip reward eligibility: >= 2 dungeon clears (official).
    public bool FlipEligible => Cleared.Count >= 2;

    public bool CanEnter(uint id, DateTimeOffset now)
    {
        if (Admission!=null && !Admission.Allows(id)) return false;
        Tick(now);
        if (Finished || Failed) return false;
        if (!SiroccoDungeons.IsRaidDungeon(id) || Cleared.Contains(id) || !FloorOpen(id)) return false;
        // Allow entering Phase 2 immediately if player starts a Phase 2 map during break
        if (InBreak && SiroccoDungeons.IsPhase2(id))
        {
            InBreak = false;
            Phase = 2;
            PhaseStartedAt = now;
            ExpiresAt = now.AddSeconds(SiroccoDungeons.Phase2Seconds);
        }
        if (InBreak) return false;
        if (Phase == 1 && !SiroccoDungeons.IsPhase1(id)) return false;
        if (Phase == 2 && !SiroccoDungeons.IsPhase2(id)) return false;
        return Remaining(now) > 0;
    }

    public bool MarkCleared(uint id, DateTimeOffset now)
    {
        if (Admission!=null && (Admission.Paid==0 || !Admission.Allows(id))) return false;
        if (!CanEnter(id,now) || !Cleared.Add(id)) return false;
        CoinsUsed = 0;
        if (Phase == 1 && FirstCleared(id))
        {
            FirstExit=id;
            InBreak = true;
            BreakEndsAt = now.AddSeconds(SiroccoDungeons.BreakSeconds);
            return true;
        }
        if (Phase == 2 && SiroccoDungeons.IsPhase2Final(id) && HasFirstPhase(id))
        {
            LastExit=id;
            Finished = true;
            return true;
        }
        return true;
    }

    // RAID_SET_TIMER (noti 597): U8 kind / U32 dungeon / U32 due(unix) / U32 remaining.
    public byte[] TimerPacket(DateTimeOffset now)
    {
        Tick(now);
        var p = new List<byte> { 0 };
        Wire.PutU32(p, 0);
        long due = (InBreak ? BreakEndsAt : ExpiresAt).ToUnixTimeSeconds();
        Wire.PutU32(p, (uint)Math.Max(0, due));
        Wire.PutU32(p, Remaining(now));
        return p.ToArray();
    }

    // RAID_ENTRY_COST_INFO (noti 599): U32 1 / U16 charId / U8 ready / U16 itemCount.
    public static byte[] CostPacket(ushort charId, bool ready, long itemCount)
    {
        var p = new List<byte>();
        Wire.PutU32(p, 1);
        Wire.PutU16(p, charId);
        p.Add(ready ? (byte)1 : (byte)0);
        Wire.PutU16(p, (ushort)Math.Clamp(itemCount, 0, 65535));
        return p.ToArray();
    }

}
