#nullable enable
using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;

namespace FreshRoot;

internal static partial class StoryEntry
{
    // Optional fourth field is the second [need quest or] alternative.
    internal sealed record Gate(uint Id, int Level, uint Finished, uint Alternative = 0);
    internal sealed record Door(uint Gate, int Level, int Party, int Fatigue,
        int DifficultyMask, int FixedDifficulty, uint[] Active, uint[] Finished, uint LockQuest, int StartCost);

    // CN100 DGN explicitly distinguishes [no fatigue] and
    // [use fatigue only start dungeon]. Leave special fees to their owners.
    internal static bool FreeEntry(uint dungeon) => dungeon is 522 or 100000157 or 100000158
        or (>= 400000898 and <= 400000916);

    // CN100: these exact 46 field ids are interleaved with unrelated DGNs.
    private static bool AeternaField(uint dungeon) => dungeon is
        400001053 or 400001058 or 400001063 or 400001073 or 400001078 or 400001083
        or 400001088 or 400001093 or 400001098 or 400001103 or 400001113 or 400001118
        or 400001123 or 400001128 or 400001133 or 400001138 or 400001148 or 400001153
        or 400001158 or 400001163 or 400001168 or 400001178 or 400001183 or 400001188
        or 400001193 or 400001198 or 400001203 or 400001208 or 400001213 or 400001218
        or 400001223 or 400001228 or 400001238 or 400001243 or 400001248 or 400001258
        or 400001263 or 400001268 or 400001273 or 400001278 or 400001283 or 400001288
        or 400001293 or 400001298 or 400001302 or 400001303;

    // All Aeterna maps disable character EXP. Exploration EXP is separate.
    // Same combat and settlement exclusion for all five Abaddon floors.
    internal static bool NoCombatExp(uint dungeon) =>
        NeoDimensionCN.Dungeon(dungeon) ||
        dungeon is SirocoQuestChain.SecondAwakening or (>= 100000157 and <= 100000161)
            or (>= 400001003 and <= 400001016) || AeternaField(dungeon);

    // Only the seven normal bosses lack [disable clear reward].
    // They still have [gold card use] 0, just like the other 53 maps.
    internal static bool AeternaNormalBoss(uint dungeon) =>
        dungeon is >= 400001003 and <= 400001009;

    // A separate ground reward is never an ordinary settlement card.
    internal static bool NoResultCard(uint dungeon) =>
        dungeon==SoulRushCN.Dungeon ||
        GriefTowerCN.Handles(dungeon) || // own tower table, no ordinary flip
        NeoDimensionCN.Dungeon(dungeon) ||
        dungeon is SirocoQuestChain.SecondAwakening or 522 or CharStore.WisdomDungeon
            or (>= 100000157 and <= 100000161) or (>= 400001010 and <= 400001016)
            || AeternaField(dungeon) || DarkDimensionCN.CourtyardId(dungeon) || WatcherDungeons.Handles(dungeon);

    // The level-100 scroll can arrive at the same selection button as
    // 12301. Use the existing job, advancement and quest checks before
    // interpreting either 100000325 or 100000175 as the 12313 scene.
    internal static Door? ForSelection(CharRow? row, uint requested)
    {
        // 3188 从 22 级起接取，任务目标是 15 的剧情迷宫 57962。
        // 客户端 DGN 共用入口放行至 22，普通路线和其他任务仍按原表 23 级。
        if (requested == 15 && row is { Level:22 } &&
            CharStore.GetAcceptedQuests(row).Contains(3188u) &&
            !QuestCatalog.EffectiveCompleted(row).Contains(3188u) &&
            QuestCatalog.RequirementsMet(row,3188) &&
            SirocoQuestChain.ForDungeon(15,CharStore.GetAcceptedQuests(row),row) is { Quest:3188 } &&
            Find(15) is { Level:23 } palace)
            return palace with { Level=22 };
        if (requested is 100000325 or EnlightenmentScene.Dungeon &&
            row != null && CharStore.EnlightenmentEligible(row) &&
            Find(EnlightenmentScene.Dungeon) is { } scroll)
            return scroll with { Active = [CharStore.EnlightenmentQuest] };
        // Storm Lane variants use the same start-only cost and designated
        // difficulty as the first WDM 182 route. Other linked maps own their fees.
        // Dedicated single-player challenge ids keep the same WDM checks
        // and the DGN's eight-point entry fee. No ordinary id is remapped.
        // No minimum fatigue tag. Like other start-only routes, a final
        // partial bar is charged up to the eight-point DGN cost.
        if (KurunCN.Is(requested)) return new Door(30,84,3,1,1,-1,[],[],0,8);
        bool startOnly = StormLane.Is(requested) || PalaceAndMines.Is(requested);
        var door = Find(requested) ?? (startOnly ? Linked(requested) : null);
        // These 144 + 14 layouts charge up to eight on entry. None declares
        // [enter without fatigue]. Preserve the final run with 1–7 points.
        return startOnly && door is { StartCost: 8, Fatigue: 0 }
            ? door with { Fatigue = 1 }
            : door;
    }

    // Some maps are linked to the parent in WDM but a child in the maze.
    // The effective quest list filters completed parents and wrong job branches.
    internal static string? Check(GameSession s, Door door, int members, byte difficulty)
    {
        if (s.Selected is not { } row || row.AccountId != s.Account) return "character";
        // A town scene is entered directly, even if the last selection was
        // a different WDM. The DGN and quest constraints still apply below.
        var gate = door.Gate == 0 ? null : At(s.Town, s.Area);
        // Ilrustrea WDM 262-314 all have a specific origin in town 47.
        if (door.Gate is >= 262 and <= 314 && (s.Town != AeternaStory.Town || gate == null))
            return "aeterna-area";
        if (door.Gate!=0 && gate?.Id != door.Gate) return "gate";
        if (row.Level < Math.Max(gate?.Level ?? 0, door.Level)) return "level";
        if (door.Party > 0 && members > door.Party) return "party";
        if (door.Fatigue > 0 && !GmPanelRates.FreeFatigue && CharStore.GetFatigue(row) < door.Fatigue) return "fatigue";
        if (door.FixedDifficulty < 0 && (door.DifficultyMask & (1 << difficulty)) == 0)
            return "difficulty";
        var done = QuestCatalog.EffectiveCompleted(row).ToHashSet();
        if (gate is { Finished: > 0 } && !done.Contains(gate.Finished) &&
            (gate.Alternative == 0 || !done.Contains(gate.Alternative))) return "area-quest";
        if (door.Finished.Length != 0 && !door.Finished.Any(done.Contains)) return "pass";
        if (door.LockQuest != 0 && !done.Contains(door.LockQuest)) return "lock-quest";
        if (door.Active.Length != 0)
        {
            var active = QuestCatalog.EffectiveAccepted(row, CharStore.GetAcceptedQuests(row));
            if (!door.Active.Any(q => active.Contains(q) && QuestCatalog.RequirementsMet(row,q)))
                return "active-quest";
        }
        return null;
    }
}

public sealed partial class GameServer
{
    // Rebuild from the selected row before the client constructs its buttons.
    // No synthetic quest ids, no writes, no guessed bytes in N27.
    private async Task SyncStoryGateAsync(Stream stream, GameSession s)
    {
        // SkyCastle already sent N561, N342 and N21 for 40/7.
        if (s.Town == 40 && s.Area == 7) return;
        if (s.Phase != "Town" || s.SpecialRunKind != 0 || s.Selected is not { } row ||
            row.AccountId != s.Account || StoryEntry.At(s.Town, s.Area) is not { } gate) return;
        var accepted = CharStore.GetAcceptedQuests(row);
        var active = QuestCatalog.EffectiveAccepted(row, accepted);
        s.AcceptedQuests = accepted;
        await SendQuestSnapshotAsync(stream, s, row, Packets.ActiveQuestList(active, row),
            "story-gate561", "story-gate342");
        await SendAsync(stream, s, 0, 21, Packets.QuestList(row.Level,
            QuestCatalog.Available(row, Activities)), "story-gate21");
        _log.Write($"DIAG story-gate gate={gate.Id} area={s.Town}/{s.Area} level={row.Level} active=[{string.Join(",",active)}]");
    }
}
