using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json.Nodes;

namespace FreshRoot;

public static partial class EpicQuests
{
    public sealed record ClearDef(uint Quest, int[] Dungeons, int Count, int Percent = 0,
        bool OncePerDay = false, int Raid = 0, int MinChaos = -1)
    {
        public bool AppliesTo(uint dungeon, int difficulty)
        {
            for (int i = 0; i + 1 < Dungeons.Length; i += 2)
                if (Dungeons[i] == dungeon && difficulty >= Dungeons[i + 1]) return true;
            return false;
        }
    }

    // The quest rows name both phases. Only count the final settlement
    // with the first phase of the same mode present in the same run.
    internal readonly record struct RaidResult(int Raid, int Chaos = 0)
    {
        internal static RaidResult From(GameSession s)
        {
            if (s.SpecialRunKind==SiroccoDungeons.Kind && s.Sirocco?.CompletedAt(s.DungeonId)==true)
                return new(6);
            if (s.SpecialRunKind==8 && s.DungeonId==100000612 && s.Ozma?.CompletedAt(s.DungeonId)==true)
                return new(7,s.Ozma.ChaosLevel);
            return default;
        }
    }

    public sealed record Entry(uint Dungeon, int Min, int Difficulty, int Fatigue, int[] Cost,
        SirocoQuestChain.Layout[] Mazes);
    private sealed record AutoDef(uint Quest, uint[] Dungeons);
    private sealed record ObjectiveData(ClearDef[] DungeonClears, Entry[] Entries, uint[] Named,
        uint[] Locked, uint[] Dailies, AutoDef[] AutoAccept, uint[][] DailyGroups);

    private static ObjectiveData Objectives => Data.Value.Objectives;
    private static readonly Lazy<Dictionary<uint, ClearDef>> Clears =
        new(() => Objectives.DungeonClears.ToDictionary(c => c.Quest));
    private static readonly Lazy<Dictionary<uint, ClearDef>> PetClears = new(() =>
        PetProgress.Steps.Where(p => p.Value.Dungeon > 0)
            .ToDictionary(p => p.Key,p => new ClearDef(p.Key,[p.Value.Dungeon,-1],1)));
    public static ClearDef ClearObjective(uint id) =>
        id==8886 ? new ClearDef(8886,[(int)DestinyCN.Dungeon,-1],1) :
        Clears.Value.GetValueOrDefault(id) ?? PetClears.Value.GetValueOrDefault(id);
    public static Entry DungeonEntry(uint dungeon) =>
        Objectives.Entries.FirstOrDefault(e => e.Dungeon == dungeon) ?? Circulation.Find(dungeon) ?? Ekern.Find(dungeon) ??
        OrdinaryHunts.Routes.GetValueOrDefault(dungeon);
    public static bool CannotAbandon(uint id) => Objectives.Locked.Contains(id);
    public static bool IsDaily(uint id) => Objectives.Dailies.Contains(id) || QuestCatalog.DailyGrade(id);

    public static bool MatchesTarget(HuntTarget t, uint dungeon, int difficulty, uint code, int kind, bool boss)
    {
        if (t.Kind != kind || difficulty < t.Difficulty || (t.Dungeon >= 0 && t.Dungeon != dungeon)) return false;
        if (t.Dungeons != null && !t.Dungeons.Contains(dungeon)) return false;
        if (t.BossOnly && !boss) return false;
        if (t.Area >= 0 && (!BladeSongDungeons.IsActivityDungeon(dungeon)
            || BladeSongDungeons.Find(dungeon).Area + 320 != t.Area)) return false;
        return t.Monster switch
        {
            -1 or -5 => true,
            -2 => Objectives.Named.Contains(code),
            -3 => boss,
            _ => t.Monster == code
        };
    }

    public static uint ClearRemaining(CharRow row, ClearDef def)
    {
        int count = JsonNode.Parse(row.StateJson)?["quest_clear_counts"]?[def.Quest.ToString()]?.GetValue<int>() ?? 0;
        return (uint)(def.Count - Math.Clamp(count, 0, def.Count));
    }

    // Keep the first group, as in the original ordered lookup. Membership is
    // static, while acceptance and completion are checked for the current row.
    private static readonly Lazy<Dictionary<uint,uint[]>> DailyByQuest = new(() =>
    {
        var map = new Dictionary<uint,uint[]>();
        foreach (var group in Objectives.DailyGroups)
            foreach (var id in group) map.TryAdd(id, group);
        return map;
    });

    public static bool DailyAvailable(uint quest, ICollection<uint> active, ICollection<uint> completed)
    {
        if (!DailyByQuest.Value.TryGetValue(quest,out var group) || active.Contains(quest)) return true;
        foreach (var id in group)
            if (active.Contains(id) || completed.Contains(id)) return false;
        return true;
    }

    internal static void PrepareEntryIndexes()
    {
        _ = RangeMap.Value;
        _ = SubToParentMap.Value;
        _ = DailyByQuest.Value;
    }

    internal static bool AssignedOnEntry(uint quest) => DailyByQuest.Value.ContainsKey(quest);

    // Auto missions name their dungeon in the quest itself. District
    // missions use autoacceptquest.etc, and the daily draw has its own pool.
    internal static List<uint> OnEntry(CharRow row, uint dungeon, int difficulty, ActivityControl activities)
    {
        var pending = new List<uint>();
        var active = CharStore.GetAcceptedQuests(row);
        bool Allowed(uint quest) => !active.Contains(quest) &&
            QuestCatalog.CanAccept(row, quest, activities, dungeonEntry: true) &&
            BladeSongRestrictions.CanAcceptQuest(row, quest);
        if (Ekern.Is(dungeon) && Allowed(Ekern.Daily)) pending.Add(Ekern.Daily);
        foreach (var clear in Objectives.DungeonClears)
            if (clear.AppliesTo(dungeon, difficulty) && QuestCatalog.IsAutoMission(clear.Quest) && Allowed(clear.Quest))
                pending.Add(clear.Quest);
        foreach (var def in Objectives.AutoAccept)
        {
            if (def.Dungeons.Contains(dungeon) && Allowed(def.Quest))
                pending.Add(def.Quest);
        }
        if (dungeon == 7322)
        {
            foreach (var group in Objectives.DailyGroups)
            {
                if (group.Any(active.Contains)) continue;
                var choices = group.Where(Allowed).ToArray();
                if (choices.Length > 0) pending.Add(choices[Random.Shared.Next(choices.Length)]);
            }
        }
        return pending;
    }
}

public sealed partial class CharStore
{
    internal CharRow RecordSettlementProgress(GameSession s,long wedding=0)
    {
        if (RaidProgressSaved(s))
        {
            // Pet growth still uses the fatigue actually spent through the end of the room.
            var pet=PetProgress.Grow(s.Selected,s.Selected.StateJson,s.EntryPetSerial,s.PetFatiguePaid);
            return pet==s.Selected.StateJson ? s.Selected : CommitCharacterState(s.Selected,pet);
        }
        return RecordQuestAndTitleClear(s.Selected,s.DungeonId,s.DungeonDifficulty,EpicQuests.RaidResult.From(s),
            s.EntryPetSerial,s.PetFatiguePaid,s.RaidTitles?.Finish(s),wedding);
    }

    internal CharRow RecordQuestClear(CharRow row, uint dungeon, int difficulty, EpicQuests.RaidResult result,
        uint petSerial, int petFatigue) =>
        RecordQuestAndTitleClear(row, dungeon, difficulty, result, petSerial, petFatigue, null);

    private CharRow RecordQuestAndTitleClear(CharRow row, uint dungeon, int difficulty, EpicQuests.RaidResult result,
        uint petSerial, int petFatigue, RaidTitleProgress.Credit? credit,long wedding=0)
    {
        var state=PlanQuestAndTitleClear(row,dungeon,difficulty,result,credit,petSerial);
        if (wedding>0) state=PlanWeddingClear(row,state,wedding);
        var settled=PetProgress.Grow(row,state,petSerial,petFatigue);
        return settled==row.StateJson ? row : CommitCharacterState(row,settled);
    }

    private static string PlanQuestAndTitleClear(CharRow row,uint dungeon,int difficulty,
        EpicQuests.RaidResult result,RaidTitleProgress.Credit? credit,uint petSerial)
    {
        var active = GetAcceptedQuests(row);
        var done = GetCompletedQuests(row).ToHashSet();
        JsonObject root = null;
        string today = FatigueDay(DateTimeOffset.UtcNow);
        foreach (uint id in active.Distinct())
        {
            var def = EpicQuests.ClearObjective(id);
            if (def == null || !def.AppliesTo(dungeon, difficulty) || done.Contains(id)
                || !QuestCatalog.CharacterEligible(row, id) || !EpicQuests.CanUseStep(id, active, done)) continue;
            if (PetProgress.Steps.ContainsKey(id) && PetProgress.Equipped(row)?.Serial != petSerial) continue;
            if (def.Raid != 0 && (def.Raid != result.Raid || result.Chaos < def.MinChaos ||
                !QuestCatalog.RequirementsMet(row,id==8743 ? 8736u : id))) continue;
            int remaining = (int)EpicQuests.ClearRemaining(row, def);
            if (remaining == 0) continue;
            if (def.OncePerDay)
            {
                var state = root ?? JsonNode.Parse(row.StateJson).AsObject();
                string day = state["quest_last_clear_day"]?[id.ToString()]?.GetValue<string>();
                if (string.CompareOrdinal(day, today) >= 0) continue;
                root = state;
                if (root["quest_last_clear_day"] == null) root["quest_last_clear_day"] = new JsonObject();
                root["quest_last_clear_day"][id.ToString()] = today;
            }
            root ??= JsonNode.Parse(row.StateJson).AsObject();
            if (root["quest_clear_counts"] == null) root["quest_clear_counts"] = new JsonObject();
            root["quest_clear_counts"][id.ToString()] = def.Count - remaining + 1;
        }
        if (credit != null)
        {
            var candidate = root ?? JsonNode.Parse(row.StateJson).AsObject();
            if (credit.Apply(row, dungeon, candidate)) root = candidate;
        }
        return root?.ToJsonString() ?? row.StateJson;
    }

    internal CharRow AbandonRegularQuest(CharRow row, uint id)
    {
        var active = GetAcceptedQuests(row);
        if (!active.Contains(id) || EpicQuests.CannotAbandon(id)) return null;
        var clear = new HashSet<uint> { id };
        if (EpicQuests.NeedsAllSteps(id)) clear.UnionWith(EpicQuests.RequiredSubs(id));
        if (EpicQuests.NeedsAllSteps(EpicQuests.ParentOf(id))) return null;
        // Keep earned trial progress, but never leave children active after
        // the parent was given up. Restoring 8736 re-attaches unfinished steps.
        if (id == SiroccoTrials.Parent)
            active.RemoveAll(q => EpicQuests.ParentOf(q) == SiroccoTrials.Parent);
        active.RemoveAll(clear.Contains);
        var root = JsonNode.Parse(WithAcceptedQuests(row.StateJson, active)).AsObject();
        foreach (uint q in clear)
        {
            foreach (string field in new[] { "npc_quest_ready", "epic_hunt_counts", "wisdom_map_ready",
                "quest_hunt_ready", "quest_clear_counts", "story_map_ready" })
                (root[field] as JsonObject)?.Remove(q.ToString());
        }
        if (FactionQuests.Handles(id) && FactionQuests.Choice(row) == id && !GetCompletedQuests(row).Contains(id))
            root.Remove("faction_choice");
        if (id == BoardAirshipQuest) root.Remove("quest_airship_used");
        if (id is >=6400 and <=6403 && root["tower_dazzlement"]!=null)
        {
            var tower=DazzlementCN.Read(row);
            if(tower.Tasks.Remove(id))
                root["tower_dazzlement"]=System.Text.Json.JsonSerializer.SerializeToNode(tower);
        }
        if (ExpertJobs.IsFinal(id)) (root["expert_job"] as JsonObject)?.Remove("practice");
        if (PetProgress.Steps.ContainsKey(id)) (root["pet_quest_serial"] as JsonObject)?.Remove(id.ToString());
        var state=root.ToJsonString();
        if (id==5654)
        {
            var bag=GetInventory(row);
            int gold=GetGold(row);
            if (bag.Any(i=>i.ItemId==4365))
            {
                if (!ConsumeQuestItems(row,bag,[4365,1],ref gold)) return null;
                state=WithInventory(state,bag);
            }
        }
        return CommitCharacterState(row,state);
    }

    // For older states, an earlier recorded fatigue day also dates the
    // completed list. Keep undated history until the next known reset.
    private static bool ResetDailyQuests(JsonObject root, string today)
    {
        string last = root["quest_daily_day"]?.GetValue<string>();
        if (last != null && string.CompareOrdinal(last, today) >= 0) return false;
        if (last == null)
        {
            if (root["completed_quests"] is not JsonArray existing ||
                !existing.Any(q => q is JsonValue v && v.TryGetValue<uint>(out uint id) && EpicQuests.IsDaily(id)))
                return false;
            last = root["fatigue_day"]?.GetValue<string>();
            if (last != null && string.CompareOrdinal(last, today) >= 0) return false;
        }
        root["quest_daily_day"] = today;
        if (last == null || root["completed_quests"] is not JsonArray completed) return true;
        for (int i = completed.Count - 1; i >= 0; i--)
            if (completed[i] is JsonValue v && v.TryGetValue<uint>(out uint id) && EpicQuests.IsDaily(id))
                completed.RemoveAt(i);
        return true;
    }

    // Entry requirements and the accepted quests share one saved character
    // update. A failed check or a changed character therefore costs nothing.
    internal CharRow PrepareQuestDungeon(CharRow row, uint dungeon, int difficulty, EpicQuests.Entry rule,
        ActivityControl activities, bool privilege=false, bool ringStone=false,int? ordinaryFatigue=null)
    {
        var now=DateTimeOffset.UtcNow;
        var next=PlanQuestDungeon(row,dungeon,difficulty,rule,activities,now,privilege,ringStone);
        // Ordinary solo entry used to commit auto-quests and debit fatigue
        // later, after admission had already proceeded. Validate the positive
        // last-point rule and save both parts in this same transaction.
        if(next!=null && ordinaryFatigue is {} cost)
        {
            if(cost<0 || GmPanelRates.Cost(cost)>0 && GetFatigue(next)<=0)return null;
            next=next with {StateJson=ChargeFatigueInState(next.StateJson,cost,now).State};
        }
        return next==null ? null : next==row ? row : CommitCharacterState(row,next.StateJson);
    }

    // Planning must not save: an ordinary party validates every member before
    // its fatigue, admission materials and auto quests commit together.
    internal CharRow PlanQuestDungeon(CharRow row,uint dungeon,int difficulty,EpicQuests.Entry rule,
        ActivityControl activities,DateTimeOffset now,bool privilege=false,bool ringStone=false)
    {
        if (row == null) return null;
        string state = NormalizeFatigueState(row.StateJson, now);
        var current = row with { StateJson = state };
        if (rule != null && (current.Level < rule.Min ||
            (JsonNode.Parse(state)!["fatigue"]?.GetValue<int>() ?? 0) < GmPanelRates.Cost(rule.Fatigue))) return null;
        if (LukeNormal.Is(dungeon) && (rule==null || rule.Dungeon!=dungeon || difficulty!=2 ||
            !QuestCatalog.EffectiveCompleted(current).Contains(4872u) ||
            LukeNormal.At(current,LukeNormal.Now).Next!=dungeon)) return null;
        var pending = EpicQuests.OnEntry(current, dungeon, difficulty, activities);
        if (dungeon == WisdomDungeon)
        {
            // Never debit stones separately from fatigue and the auto mission.
            if (rule != null || !CanEnterWisdom(current, difficulty, privilege,activities,ringStone)) return null;
            state = PlanGuideCost(current, dungeon, privilege,activities,ringStone);
            if (state == null) return null;
            state = ChargeFatigueInState(state, WisdomFatigue, now).State;
        }
        else if (rule == null && pending.Count == 0)
            return row with {StateJson=state};
        else if (rule != null)
        {
            var active = GetAcceptedQuests(row);
            if (!rule.Mazes.Any(m => m.Quest == 0 || active.Contains(m.Quest) || pending.Contains(m.Quest))) return null;
            if (Ekern.Is(dungeon))
            {
                var next=SpendEkernEntry(current,dungeon,now);
                if (next==null) return null;
                state=next;
            }
            if (dungeon == DaybreakDungeon)
            {
                var next = SpendDaybreakEntry(state,now);
                if (next == null) return null;
                state = next;
            }
            if (rule.Cost.Length > 0 && !GmPanelRates.FreeTickets)
            {
                var inventory = GetInventory(row);
                int gold = GetGold(row);
                int[] entryCost = HarlemEntryCost(row,dungeon,inventory,rule.Cost);
                if (!ConsumeQuestItems(row, inventory, entryCost, ref gold)) return null;
                state = WithInventory(state, inventory);
                if (gold != GetGold(row)) state = WithGold(state, gold);
            }
            state = ChargeFatigueInState(state, rule.Fatigue, now).State;
        }
        if (pending.Count > 0)
            state = WithAcceptedQuests(state, GetAcceptedQuests(row).Union(pending).ToList());
        return row with {StateJson=state};
    }
}
