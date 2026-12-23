using System;
using System.Collections.Generic;
using System.Linq;

namespace FreshRoot;

// Anton raid state machine. Behavior mirrors S100's AntonRaid
// (serve100-decompile, protocol-behavior reference only) against the
// client Script.pvf (etc/raid/anton.etc); re-implemented in FreshRoot style.
// Time base is Unix seconds, matching the U32 due/remaining fields on the wire.
// Dungeon states: 0 = open, 2 = hide/close, 3 = clear.
// This object is session-scoped (like OculusRun/EvildomRun); the weekly
// clear counter lives in the character StateJson instead.
public enum AntonState
{
    Recruiting = 0,
    Preparing = 1,
    Fighting = 2,
    Reward = 3,
    Finished = 4,
    Intermission = 5,
    Failed = 6,
}

public sealed record AntonLoot(long ItemId, int Count, int Flags);
public sealed record AntonVisit(Guid Token, int Dungeon, int Phase);
public sealed record AntonTimer(int Kind, int Dungeon, long Due, string Action);

public sealed class AntonRaid
{
    public Guid Instance { get; set; } = Guid.NewGuid();
    public uint Id { get; set; }
    public byte RaidType { get; set; }
    public int CharacterId { get; set; }
    public string Title { get; set; } = "安徒恩攻坚队";
    public AntonState State { get; set; } = AntonState.Recruiting;
    public int Phase { get; set; }
    public long PhaseStarted { get; set; }
    public long Deadline { get; set; }
    public long DisconnectedAt { get; set; }
    public int Deaths { get; set; }
    public int PhaseClears { get; set; }
    public int ClearSeconds { get; set; }
    public bool TicketConsumed { get; set; }
    public bool WeekClearRecorded { get; set; }
    public bool MovieAcknowledged { get; set; }
    public Dictionary<int, int> DungeonStates { get; set; } = new();
    public Dictionary<int, int> Clears { get; set; } = new();
    public Dictionary<int, int> Symbols { get; set; } = new();
    public List<AntonTimer> Timers { get; set; } = new();
    public AntonVisit Visit { get; set; }
    public HashSet<Guid> CompletedVisits { get; set; } = new();
    public Dictionary<int, AntonLoot> Rewards { get; set; } = new();
    public Dictionary<int, AntonLoot> RewardPlan { get; set; } = new();
    public Dictionary<int, int> SelectedCards { get; set; } = new();
    public int ReturnTown { get; set; }
    public int ReturnArea { get; set; }
    public int ReturnX { get; set; }
    public int ReturnY { get; set; }
    public int Version { get; set; } = 1;

    public bool RewardsComplete
        => Rewards.ContainsKey(0) && Rewards.ContainsKey(1) && Rewards.ContainsKey(3);

    public static uint RaidIdFor(int characterId)
        => 0xC80000u | ((uint)characterId & 0xFFFFu);

    public void Prepare(long now)
    {
        if (State == AntonState.Preparing) return;
        if (State == AntonState.Intermission) Phase = 1;
        else if (State != AntonState.Recruiting)
            throw new InvalidOperationException("Raid is not ready to start");
        State = AntonState.Preparing;
        Deadline = now + AntonRaidCatalog.StartDelaySeconds;
        Timers.Clear();
        Visit = null;
        Version++;
    }

    public void Start(long now)
    {
        if (State != AntonState.Preparing || now < Deadline)
            throw new InvalidOperationException("Raid preparation incomplete");
        State = AntonState.Fighting;
        PhaseStarted = now;
        Deadline = now + AntonRaidCatalog.PhaseSeconds[Phase];
        ClearSeconds = 0;
        PhaseClears = 0;
        Deaths = 0;
        MovieAcknowledged = false;
        Clears.Clear();
        Rewards.Clear();
        RewardPlan.Clear();
        SelectedCards.Clear();
        CompletedVisits.Clear();
        Timers.Clear();
        foreach (int d in AntonRaidCatalog.RequiredClears.Keys)
            DungeonStates[d] = 2;
        Symbols.Clear();
        // Symbol keys actually read by the state machine (see anton-flow report §5.4):
        // 1-12 movie/passive flags, 50-63 per-dungeon clear counts,
        // 100-115 + 120-127 phase/barrier/smoke flags. S100 seeds 1-12, 50-63
        // plus 16 further keys whose exact values are not recoverable from the
        // decompile text; the superset below covers every key the code touches.
        foreach (int k in Enumerable.Range(1, 12)) Symbols[k] = 0;
        foreach (int k in Enumerable.Range(50, 14)) Symbols[k] = 0;
        foreach (int k in Enumerable.Range(100, 16)) Symbols[k] = 0;
        foreach (int k in Enumerable.Range(120, 8)) Symbols[k] = 0;
        if (Phase == 0)
        {
            DungeonStates[210] = 0;
        }
        else
        {
            DungeonStates[218] = 0;
            DungeonStates[219] = 0;
            Symbols[106] = 1;
            Symbols[110] = 10000;
            SetTimer(4, 219, now + 1, "shield");
            SetTimer(3, 219, now + Math.Max(1, AntonRaidCatalog.Timer(1, 219, 3)), "hatcheries");
        }
        Version++;
    }

    public AntonVisit Enter(int dungeon)
    {
        if (State != AntonState.Fighting || !AntonRaidCatalog.InPhase(Phase, dungeon)
            || GetDungeonState(dungeon) != 0)
            throw new InvalidOperationException("Raid dungeon is not open in this phase");
        if (Visit != null)
            throw new InvalidOperationException("Raid already has an active dungeon");
        Visit = new AntonVisit(Guid.NewGuid(), dungeon, Phase);
        Version++;
        return Visit;
    }

    // Returns true when this clear changed the raid (false = duplicate token).
    public bool Clear(Guid token, long now, Random rng)
    {
        if (CompletedVisits.Contains(token)) return false;
        if (State != AntonState.Fighting)
            throw new InvalidOperationException("Stale raid completion");
        AntonVisit visit = Visit;
        if (visit == null || visit.Token != token || visit.Phase != Phase || now >= Deadline)
            throw new InvalidOperationException("Stale raid completion");
        if (visit.Dungeon == 219 && GetSymbol(111) == 0)
            throw new InvalidOperationException("Black volcano barrier is still active");
        CompletedVisits.Add(token);
        Visit = null;
        PhaseClears++;
        int dungeon = visit.Dungeon;
        int clears = GetClears(dungeon) + 1;
        Clears[dungeon] = clears;
        Symbols[dungeon < 218 ? dungeon - 160 : dungeon - 161] = clears;
        if (Phase == 0)
        {
            if (dungeon == 210 && clears >= AntonRaidCatalog.RequiredClears[dungeon])
            {
                DungeonStates[210] = 2;
                DungeonStates[211] = 3;
                Symbols[122] = 1;
                Symbols[120] = 1;
                foreach (int d in new[] { 212, 213, 214, 215 }) DungeonStates[d] = 0;
                Recover(211, now);
                Active(212, now);
                Active(214, now);
                SetTimer(5, 216, now + AntonRaidCatalog.Timer(0, 216, 5), "open");
            }
            else if (dungeon is 213 or 215)
            {
                if (clears >= AntonRaidCatalog.RequiredClears[dungeon])
                    DungeonStates[dungeon] = 3;
                if (GetClears(213) >= AntonRaidCatalog.RequiredClears[213]
                    && GetClears(215) >= AntonRaidCatalog.RequiredClears[215])
                    Complete(now);
            }
            else if (dungeon != 210)
            {
                DungeonStates[dungeon] = 3;
                Recover(dungeon, now);
                if (dungeon == 211) Symbols[1] = 0;
                if (dungeon == 216) Symbols[2] = 0;
            }
        }
        else
        {
            switch (dungeon)
            {
                case 218:
                    Clears[dungeon] = 0;
                    Symbols[57] = 0;
                    break;
                case 219:
                    foreach (int d in DungeonStates.Keys.ToArray()) DungeonStates[d] = 2;
                    DungeonStates[220] = 0;
                    Timers.Clear();
                    Symbols[7] = 0;
                    break;
                case 220:
                    if (clears >= AntonRaidCatalog.RequiredClears[dungeon])
                        Complete(now);
                    break;
                default:
                    DungeonStates[dungeon] = 3;
                    Symbols[dungeon - 218] = 0;
                    if (GetSymbol(8) == dungeon) Symbols[7] = 0;
                    Recover(dungeon, now);
                    break;
            }
        }
        Version++;
        if (State == AntonState.Reward)
        {
            RewardPlan[0] = AntonRaidCatalog.RollReward(Phase, "gold", rng);
            RewardPlan[1] = AntonRaidCatalog.RollReward(Phase, "party_card", rng);
            RewardPlan[3] = AntonRaidCatalog.RollReward(Phase, "squad_item", rng);
        }
        return true;
    }

    private void Complete(long now)
    {
        State = AntonState.Reward;
        ClearSeconds = (int)Math.Max(0, now - PhaseStarted);
        Timers.Clear();
        foreach (int d in DungeonStates.Keys.ToArray()) DungeonStates[d] = 2;
        if (Phase == 0) Symbols[105] = 1;
        Version++;
    }

    // Abort only drops the active dungeon visit (S100 semantics); the raid
    // itself keeps running until its deadline or an explicit Fail/Finish.
    public void Abort()
    {
        if (Visit != null)
        {
            Visit = null;
            Version++;
        }
    }

    public void MovieDone()
    {
        if (State != AntonState.Reward)
            throw new InvalidOperationException("No raid reward movie");
        MovieAcknowledged = true;
        Version++;
    }

    public void RewardGranted(int type, int card, AntonLoot loot)
    {
        if (Rewards.ContainsKey(type)) return;
        if (State != AntonState.Reward || !MovieAcknowledged || PhaseClears < 1
            || (type != 0 && type != 1 && type != 3) || card < 0 || card > 3)
            throw new InvalidOperationException("Raid card not available");
        Rewards[type] = loot;
        SelectedCards[type] = card;
        Version++;
    }

    public void FinishRewards(long now)
    {
        if (State == AntonState.Finished || State == AntonState.Failed
            || State == AntonState.Intermission || State == AntonState.Preparing)
            return;
        if (State != AntonState.Reward || !RewardsComplete)
            throw new InvalidOperationException("Raid rewards not collected");
        State = Phase == 0 ? AntonState.Intermission : AntonState.Finished;
        Deadline = now + AntonRaidCatalog.PhaseBreakSeconds;
        Version++;
    }

    // op654 shield event: operand 0-10000, operation 0=set / 1=add / 2=subtract.
    // Only inside dungeon 218 or 221-224, phase 1, Fighting.
    public void ChangeBarrier(int operand, int operation, long now)
    {
        bool inDungeon = Visit != null && (Visit.Dungeon == 218 || Visit.Dungeon is >= 221 and <= 224);
        if (State != AntonState.Fighting || Phase != 1 || !inDungeon
            || operand < 0 || operand > 10000 || operation < 0 || operation > 2)
            throw new InvalidOperationException("Invalid raid shield event");
        int value = operation switch
        {
            0 => operand,
            1 => Math.Min(10000, GetSymbol(110) + operand),
            _ => Math.Max(0, GetSymbol(110) - operand),
        };
        SetBarrier(value);
        if (value < 10000 && !Timers.Any(t => t.Kind == 4))
            SetTimer(4, 219, now + 1, "shield");
        Version++;
    }

    private void SetBarrier(int value)
    {
        int before = GetSymbol(110);
        Symbols[110] = value;
        if (value == 0 && before != 0)
        {
            Symbols[126] = 1;
            Symbols[111] = 1;
            Symbols[127] = 0;
        }
        if (value == 10000 && before != 10000)
        {
            Symbols[126] = 0;
            Symbols[111] = 0;
            Symbols[127] = 1;
        }
    }

    // Lazy tick: evaluated on every Anton interaction (no 1s background clock
    // in FreshRoot). Returns true when anything changed.
    public bool Tick(long now)
    {
        int version = Version;
        if (DisconnectedAt > 0 && now - DisconnectedAt >= AntonRaidCatalog.ReconnectSeconds
            && State != AntonState.Finished && State != AntonState.Failed)
            Fail();
        if (State == AntonState.Preparing && now >= Deadline)
            Start(now);
        if (State == AntonState.Fighting && now >= Deadline)
            Fail();
        if (State == AntonState.Intermission && now >= Deadline)
            Prepare(now);
        foreach (AntonTimer timer in Timers.Where(t => t.Due <= now).OrderBy(t => t.Due).ToArray())
        {
            if (!Timers.Remove(timer) || State != AntonState.Fighting) continue;
            switch (timer.Action)
            {
                case "open":
                    DungeonStates[timer.Dungeon] = 0;
                    Active(timer.Dungeon, now);
                    break;
                case "reset":
                    // Phase-0 fail: back to the start of the phase.
                    Visit = null;
                    Clears.Clear();
                    foreach (int d in DungeonStates.Keys.ToArray()) DungeonStates[d] = 2;
                    DungeonStates[210] = 0;
                    foreach (int k in Symbols.Keys.ToArray()) Symbols[k] = 0;
                    Symbols[104] = 1;
                    Timers.Clear();
                    break;
                case "shield":
                    if (GetDungeonState(219) == 0)
                    {
                        long elapsed = now - timer.Due + 1;
                        int rate = AntonRaidCatalog.ShieldChargeRates[GetSymbol(7) > 0 ? 1 : 0];
                        SetBarrier((int)Math.Min(10000L, (long)GetSymbol(110) + elapsed * rate));
                        if (GetSymbol(110) < 10000)
                            SetTimer(4, 219, now + 1, "shield");
                    }
                    break;
                case "hatcheries":
                    foreach (int d in AntonRaidCatalog.HatcheryDungeonIds.Take(AntonRaidCatalog.HatcheryOpenCount))
                    {
                        DungeonStates[d] = 0;
                        Active(d, now);
                    }
                    Symbols[7] = 1;
                    Symbols[8] = AntonRaidCatalog.HatcheryDungeonIds[0];
                    break;
                case "hatchery-fail":
                    Symbols[timer.Dungeon - 218] = GetSymbol(timer.Dungeon - 218) + 1;
                    Active(timer.Dungeon, now);
                    break;
            }
            Version++;
        }
        return Version != version;
    }

    private void Fail()
    {
        if (State == AntonState.Finished || State == AntonState.Failed) return;
        State = AntonState.Failed;
        Visit = null;
        Timers.Clear();
        foreach (int d in DungeonStates.Keys.ToArray()) DungeonStates[d] = 2;
        Version++;
    }

    private void SetTimer(int kind, int dungeon, long due, string action)
    {
        Timers.RemoveAll(t => t.Kind == kind && t.Dungeon == dungeon);
        Timers.Add(new AntonTimer(kind, dungeon, due, action));
    }

    private void Recover(int id, long now)
    {
        Timers.RemoveAll(t => t.Dungeon == id);
        int seconds = AntonRaidCatalog.Timer(Phase, id, 2);
        if (seconds > 0) SetTimer(2, id, now + seconds, "open");
    }

    private void Active(int id, long now)
    {
        int seconds = AntonRaidCatalog.Timer(Phase, id, 1);
        if (seconds > 0)
            SetTimer(1, id, now + seconds, Phase == 0 ? "reset" : "hatchery-fail");
    }

    public int GetDungeonState(int dungeon)
        => DungeonStates.TryGetValue(dungeon, out int v) ? v : 2;

    public int GetSymbol(int key)
        => Symbols.TryGetValue(key, out int v) ? v : 0;

    public int GetClears(int dungeon)
        => Clears.TryGetValue(dungeon, out int v) ? v : 0;
}
