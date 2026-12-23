using System;

namespace FreshRoot;

// Sirocco conquest run state (one object per session, solo only).
// The cleared-dungeon set is persisted per character (see
// CharStore.SiroccoChallengeCounts.cs) so a relog resumes the run;
// this object only holds the per-dungeon timer and coin counter.
public sealed class SiroccoChallengeRun
{
    public int CharId;
    public uint CurrentDungeon;
    public DateTimeOffset DungeonEnteredAt;
    public DateTimeOffset Deadline;
    public int CoinsUsed;

    public SiroccoChallengeRun(int charId) => CharId = charId;

    public void EnterDungeon(uint dungeonId, DateTimeOffset now)
    {
        CurrentDungeon = dungeonId;
        DungeonEnteredAt = now;
        Deadline = now.AddSeconds(SiroccoChallengeDungeons.DungeonTimeLimitSeconds);
        CoinsUsed = 0;
    }

    public bool Expired(DateTimeOffset now) => now > Deadline;
}
