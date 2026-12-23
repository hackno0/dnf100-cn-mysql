using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace FreshRoot;

public static partial class EpicQuests
{
    public sealed record HuntTarget(int Dungeon, int Monster, int Count, int Difficulty = -1,
        int Kind = 1, int Area = -1, uint[] Dungeons = null, bool BossOnly = false);
    public sealed record HuntDef(uint Quest, HuntTarget[] Targets);
    public sealed record QuestClearDef(uint Quest, int SubType, uint[] Required);
    public sealed record SubMapClearDef(uint Parent, uint SubQuest, uint MapId);
    private sealed record Meta(
        Dictionary<string, int[]> Ranges,
        uint[] NpcRanges,
        HuntDef[] Hunts,
        QuestClearDef[] QuestClears,
        uint[] SimpleTriggers,
        SubMapClearDef[]? SubMapClears = null,
        ObjectiveData Objectives = null);

    private static readonly Lazy<Meta> Data = new(() =>
    {
        var asm = typeof(EpicQuests).Assembly;
        using var input = asm.GetManifestResourceStream("FreshRoot.epic-quests-meta.json")!;
        return JsonSerializer.Deserialize<Meta>(input)!;
    });

    private static readonly Lazy<Dictionary<uint, int[]>> RangeMap = new(() =>
        Data.Value.Ranges.ToDictionary(kv => uint.Parse(kv.Key), kv => kv.Value));
    private static readonly Lazy<HashSet<uint>> NpcRangeSet = new(() => Data.Value.NpcRanges.ToHashSet());
    private static readonly Lazy<Dictionary<uint, HuntDef>> HuntMap = new(() =>
    {
        var hunts = Data.Value.Hunts.ToDictionary(h => h.Quest);
        // Lost Land 13602 is a passive object, never a monster encounter.
        hunts.TryAdd(13602, new(13602, [new(4000, 37080, 1, Difficulty: -1, Kind: 3)]));
        // 12476 has -1 as the target field, but [dungeon info] fixes
        // the only valid tower. Dummy.obj is kind 3, not an enemy.
        hunts.TryAdd(12476, new(12476, [new(100002473,109079575,1,Kind:3)]));
        // The two targets advance only from a committed run, never from C39 alone.
        hunts.TryAdd(Ekern.Daily,new(Ekern.Daily,
            [new(5097,53764,3,Kind:3),new(5098,107001865,1,BossOnly:true)]));
        return hunts;
    });
    private static readonly Lazy<Dictionary<uint, QuestClearDef>> QuestClearMap = new(() => Data.Value.QuestClears.ToDictionary(q => q.Quest));
    private static readonly Lazy<HashSet<uint>> SimpleSet = new(() => Data.Value.SimpleTriggers.ToHashSet());
    private static readonly Lazy<SubMapClearDef[]> SubMapClearList = new(() => Data.Value.SubMapClears ?? Array.Empty<SubMapClearDef>());

    public static uint[] RequiredSubs(uint parentQuest) =>
        QuestClearMap.Value.TryGetValue(parentQuest, out var def) ? def.Required : Array.Empty<uint>();

    private static readonly Lazy<Dictionary<uint, uint>> SubToParentMap = new(() =>
    {
        var map = new Dictionary<uint, uint>();
        foreach (var qc in Data.Value.QuestClears)
            foreach (uint sub in qc.Required)
                map[sub] = qc.Quest;
        return map;
    });

    public static bool IsSubOfCompletedParent(uint questId, HashSet<uint> completed) =>
        SubToParentMap.Value.TryGetValue(questId, out uint parent) && completed.Contains(parent);

    public static uint ParentOf(uint questId) => SubToParentMap.Value.GetValueOrDefault(questId);

    // The type-2 story lines list successive [sub] objectives, each
    // pointing back to the same [main quest]. For example 3687 grants the
    // part consumed at 3688. 3146, 3347 and 3627 begin with a scene event.
    public static bool NeedsAllSteps(uint parent) =>
        QuestClearMap.Value.TryGetValue(parent, out var def) && def.SubType == 2;

    public static uint NextStep(uint parent, ICollection<uint> completed) =>
        NeedsAllSteps(parent) ? RequiredSubs(parent).FirstOrDefault(q => !completed.Contains(q)) : 0;

    public static bool CanUseStep(uint id, ICollection<uint> active, ICollection<uint> completed)
    {
        uint parent = ParentOf(id);
        if (parent == 0) return true;
        return !completed.Contains(parent) && active.Contains(parent)
            && (!NeedsAllSteps(parent) || NextStep(parent, completed) == id);
    }

    public static bool AddNextSteps(List<uint> active, ICollection<uint> completed)
    {
        bool changed = false;
        // 8736 has seven parallel steps. Restore only missing, unfinished
        // children on acceptance and re-selection. 8743 retains raid clears.
        if (active.Contains(8736u) && !completed.Contains(8736u))
        {
            foreach (uint trial in RequiredSubs(8736))
            {
                if (active.Contains(trial) || completed.Contains(trial)) continue;
                active.Add(trial);
                changed = true;
            }
        }
        foreach (uint parent in active.Where(NeedsAllSteps).ToArray())
        {
            if (completed.Contains(parent)) continue;
            uint step = NextStep(parent, completed);
            if (step == 0 || active.Contains(step)) continue;
            active.Add(step);
            changed = true;
        }
        return changed;
    }

    public static bool IsMapStep(uint id) => SubMapClearList.Value.Any(d => d.SubQuest == id);

    public static uint MapStep(uint mapId, uint chainQuest, List<uint> active, List<uint> completed)
    {
        foreach (var step in SubMapClearList.Value)
        {
            if (step.MapId != mapId || completed.Contains(step.SubQuest) || completed.Contains(step.Parent)) continue;
            if (chainQuest != step.Parent && chainQuest != step.SubQuest) continue;
            if (!active.Contains(step.Parent) && !active.Contains(step.SubQuest)) continue;
            if (CanUseStep(step.SubQuest, active, completed)) return step.SubQuest;
        }
        return 0;
    }

    public static int[]? Range(uint quest) => RangeMap.Value.GetValueOrDefault(quest);
    public static bool IsNpcRange(uint quest) => NpcRangeSet.Value.Contains(quest);
    public static bool IsSimpleTrigger(uint quest) => SimpleSet.Value.Contains(quest);
    public static bool IsHunt(uint quest) => HuntMap.Value.ContainsKey(quest);
    public static HuntDef? GetHunt(uint quest) => HuntMap.Value.GetValueOrDefault(quest);
    public static bool IsQuestClear(uint quest) => quest == 355 || QuestClearMap.Value.ContainsKey(quest);

    public static bool QuestClearReady(CharRow? row, uint quest)
    {
        // 355 [multi condition direct check] reads the actual completion of
        // 2674. It does not turn the TP quest into a child of Albert's quest.
        if (quest == 355) return row != null && CharStore.GetCompletedQuests(row).Contains(2674u);
        if (row == null || !QuestClearMap.Value.TryGetValue(quest, out var def) || def.Required.Length == 0) return false;
        var completed = QuestCatalog.EffectiveCompleted(row).ToHashSet();
        return def.Required.All(completed.Contains);
    }

    public static int[] GetHuntCounts(CharRow? row, uint quest)
    {
        if (row == null || !HuntMap.Value.TryGetValue(quest, out var def)) return Array.Empty<int>();
        var counts = new int[def.Targets.Length];
        // Keep progress from saves that tracked only the Ghostblade quest.
        if (quest == 5154 && counts.Length == 1 && CharStore.GhostHuntReady(row))
            counts[0] = def.Targets[0].Count;
        try
        {
            var arr = JsonNode.Parse(row.StateJson)?["epic_hunt_counts"]?[quest.ToString()] as JsonArray;
            if (arr != null)
            {
                for (int i = 0; i < counts.Length && i < arr.Count; i++)
                    counts[i] = Math.Max(counts[i], arr[i]?.GetValue<int>() ?? 0);
            }
        }
        catch { }
        return counts;
    }

    public static uint HuntRemaining(CharRow? row, uint quest)
    {
        if (row == null || !HuntMap.Value.TryGetValue(quest, out var def)) return 1u;
        var counts = GetHuntCounts(row, quest);
        long rem = 0;
        for (int i = 0; i < def.Targets.Length; i++)
            rem += Math.Max(0, def.Targets[i].Count - counts[i]);
        return (uint)Math.Min(uint.MaxValue, rem);
    }
}

public sealed partial class CharStore
{
    public (CharRow? Row, bool Changed) RecordEpicHuntKill(CharRow? expected, uint dungeonId, uint monsterCode, int difficulty, int kind, bool boss) =>
        RecordEpicHuntKill(expected,dungeonId,monsterCode,difficulty,kind,boss,0);

#nullable enable annotations
    internal (CharRow? Row, bool Changed) RecordEpicHuntKill(CharRow? expected, uint dungeonId,
        uint monsterCode, int difficulty, int kind, bool boss, uint onlyQuest)
#nullable restore annotations
    {
        if (expected == null) return (null, false);
        var accepted = GetAcceptedQuests(expected);
        HashSet<uint>? completed = null;
        JsonObject? root = null;
        JsonObject? huntsObj = null;
        bool changed = false;

        foreach (uint qid in accepted)
        {
            if (qid==Ekern.Daily) continue;
            if (onlyQuest != 0 && onlyQuest != qid) continue;
            var def = EpicQuests.GetHunt(qid);
            if (def == null) continue;
            completed ??= GetCompletedQuests(expected).ToHashSet();
            if (completed.Contains(qid) || !EpicQuests.CanUseStep(qid, accepted, completed)) continue;
            if (qid==17004 && (!boss || monsterCode==0 || Sanctuary.Target(dungeonId)!=monsterCode ||
                !QuestCatalog.RequirementsMet(expected,qid))) continue;
            if (!QuestCatalog.CharacterEligible(expected, qid)) continue;

            int[]? counts = null;
            bool questChanged = false;
            for (int i = 0; i < def.Targets.Length; i++)
            {
                var t = def.Targets[i];
                if (!EpicQuests.MatchesTarget(t, dungeonId, difficulty, monsterCode, kind, boss)) continue;
                counts ??= EpicQuests.GetHuntCounts(expected, qid);
                if (counts[i] >= t.Count) continue;
                counts[i]++;
                questChanged = true;
            }
            if (questChanged)
            {
                root ??= JsonNode.Parse(expected.StateJson)!.AsObject();
                if (huntsObj == null)
                {
                    huntsObj = root["epic_hunt_counts"] as JsonObject;
                    if (huntsObj == null) root["epic_hunt_counts"] = huntsObj = new JsonObject();
                }
                huntsObj[qid.ToString()] = new JsonArray(counts.Select(c => (JsonNode)c).ToArray());
                changed = true;
            }
        }

        if (!changed || root == null) return (expected, false);
        if (Sanctuary.Target(dungeonId)==monsterCode && boss && monsterCode!=0 &&
            accepted.Contains(17004u) && !completed.Contains(17004u))
            return (CommitSanctuaryHunt(expected,root.ToJsonString(),dungeonId),true);
        return (CommitCharacterState(expected, root.ToJsonString()), true);
    }

    public CharRow? ResetEpicHunt(CharRow? expected, uint quest)
    {
        if (expected == null) return null;
        var root = JsonNode.Parse(expected.StateJson)!.AsObject();
        if ((root["epic_hunt_counts"] as JsonObject)?.Remove(quest.ToString()) != true) return expected;
        return CommitCharacterState(expected, root.ToJsonString());
    }

}
