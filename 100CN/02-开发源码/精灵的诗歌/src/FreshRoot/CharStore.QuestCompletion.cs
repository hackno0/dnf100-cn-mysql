using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json.Nodes;

namespace FreshRoot;

public sealed partial class CharStore
{
    // The client uses the same counter for the active list, objective updates
    // and the final hand-in. A map flag must not override a collection or kill.
    internal static uint QuestRemaining(CharRow row, uint id)
    {
        if (id is >=6400 and <=6403)
            return row is { Level: >=95 } && GetAcceptedQuests(row).Contains(id) &&
                QuestCatalog.RequirementsMet(row,id) && DazzlementCN.Read(row).Tasks.Contains(id) ? 0u : 1u;
        if (SiroccoTrials.Handles(id)) return SiroccoTrials.Remaining(row,id);
        if (TitleBook.Handles(id)) return TitleBook.Remaining(row, id);
        if (id is 10024 or 10026) return EpicProductionCN.Remaining(row,id);
        if (PetProgress.Steps.ContainsKey(id)) return PetProgress.Remaining(row, id);
        if (ExpertJobs.Route(id) != null) return ExpertJobs.Remaining(row, id);
        if (id == EnlightenmentQuest) return EnlightenmentReady(row) ? 0u : 1u;
        if (id == 12476 && (row.Level < 100 || !QuestCatalog.RequirementsMet(row,id))) return 1u;
        // The permanent airship pass is never a hand-in cost. Retain both
        // steps across reconnects and only count the actual C34 hand-in.
        if (id == BoardAirshipQuest)
            return row.Level >= 96 && GetCompletedQuests(row).Contains(12121u) &&
                UsedAirshipItem(row) && WisdomReady(row,id) ? 0u : 1u;
        // C33 has no victory or rank evidence. All training objectives read
        // the saved single-player result, never the ordinary scene-ready flag.
        if (SoulTournament.Match(id))
        {
            int goal=SoulTournament.SeriesGoal(id);
            if (!SoulTournament.EligibleLesson(row,id)) return (uint)Math.Max(1,goal);
            if (goal>0) return (uint)(goal-SeriesWins(row,id));
            if (id is 4742 or 4744)
            {
                int grade=JsonNode.Parse(row.StateJson)?["solo_duel_grade"]?.GetValue<int>() ?? 0;
                return grade >= (id==4742 ? 1 : 2) ? 0u : 1u;
            }
            if (id==4745) return ReservedMedals(row)+QuestCollectionDrops.Held(row,2)>=30 ? 0u : 1u;
            return DrillWon(row,id) ? 0u : 1u;
        }
        if (QuestCatalog.ReadyOnAccept(id)) return GetAcceptedQuests(row).Contains(id) ? 0u : 1u;
        if (AwakeningDialogue.Handles(id)) return AwakeningDialogue.Remaining(row, id);
        if (NpcQuests.Handles(id)) return NpcQuests.Remaining(row, id);
        if (QuestCollectionDrops.Handles(id)) return QuestCollectionDrops.Remaining(row, id);
        if (id==20737) return row==null || row.Level<30 ? 5u : (uint)(5-WeddingWins(row));
        if (EpicQuests.IsHunt(id)) return EpicQuests.HuntRemaining(row, id);
        if (EpicQuests.ClearObjective(id) is {} clear) return EpicQuests.ClearRemaining(row, clear);
        if (EpicQuests.IsQuestClear(id)) return EpicQuests.QuestClearReady(row, id) ? 0u : 1u;
        if (id == SirocoStory.Quest) return SirocoStoryReady(row) ? 0u : 1u;
        return WisdomReady(row, id) ? 0u : 1u;
    }

    // All changes are planned on a private copy. A full bag, insufficient
    // funds, or a stale character must leave both the quest and costs intact.
    internal sealed record QuestCompletion(CharRow Row, uint Experience, int TreeLeaves=0,int SanctuaryMarks=0);
    internal QuestCompletion FinishRegularQuest(CharRow row, uint id, ushort choice,bool handIn=false)
        => FinishQuestWithCapacity(row, id, choice, handIn, out _);

    internal QuestCompletion FinishQuestWithCapacity(CharRow row, uint id, ushort choice, bool handIn,
        out int missingEquipmentSlots)
    {
        missingEquipmentSlots = 0;
        if (!QuestCatalog.Shared(id)) return PlanAndCommitQuest(row, id, choice, out missingEquipmentSlots, handIn:handIn);
        lock (_gate)
        {
            var owner = FindCharacter(row.Id);
            if (owner == null || owner.AccountId != row.AccountId || owner.StateJson != row.StateJson ||
                !GetAcceptedQuests(row).Contains(id)) return null;
            var shared = AccountCompletedQuests(row);
            if (shared.Contains(id))
            {
                var synced = SyncAccountQuests(row);
                return GetCompletedQuests(synced).Contains(id) ? new QuestCompletion(synced, 0) : null;
            }
            if (id == 9759 && !shared.Contains(9758u)) return null;
            return PlanAndCommitQuest(row, id, choice, out missingEquipmentSlots, handIn:handIn);
        }
    }

    internal QuestCompletion FinishMapStep(CharRow row, uint map, uint chain)
    {
        uint step = EpicQuests.MapStep(map, chain, GetAcceptedQuests(row), GetCompletedQuests(row));
        return step == 0 ? null : PlanAndCommitQuest(row, step, ushort.MaxValue, out _, mapStep: true);
    }

    // These three single-object subquests have no hand-in or selectable reward.
    // Advance to the next step and save the completion in the same write.
    internal QuestCompletion FinishObjectStep(CharRow row, uint quest, uint dungeon, int difficulty, uint code)
    {
        if (quest is not (3157 or 3425 or 3682) || EpicQuests.ParentOf(quest) == 0 ||
            EpicQuests.GetHunt(quest)?.Targets is not [{ Kind: 3, Count: 1 } target] ||
            !EpicQuests.MatchesTarget(target, dungeon, difficulty, code, 3, false)) return null;
        return PlanAndCommitQuest(row, quest, ushort.MaxValue, out _, objectStep: true);
    }

    private QuestCompletion PlanAndCommitQuest(CharRow row, uint id, ushort choice, out int missingEquipmentSlots,
        bool mapStep = false, bool objectStep = false,bool handIn=false)
    {
        missingEquipmentSlots = 0;
        var active = GetAcceptedQuests(row);
        var completed = GetCompletedQuests(row);
        // Older rows may retain an active objective already closed by
        // its main quest. Do not run a second hand-in for the side step.
        if (id is 12372 or 12373) QuestCatalog.IncludeLucilleClosures(completed);
        // Old accepted [seeking] entries must not consume the six titles
        // or issue another copy of a section's postal reward.
        if (TitleBook.PostalOnly(id)) return null;
        if (completed.Contains(id) || !QuestCatalog.CharacterEligible(row, id)
            || !EpicQuests.CanUseStep(id, active, completed) || mapStep != EpicQuests.IsMapStep(id)
            || (!active.Contains(id) && !(mapStep && active.Contains(EpicQuests.ParentOf(id)))))
            return null;

        if ((QuestCatalog.NorthmyreChoice(id) || TitleBook.Handles(id) || id is 6170 or 6229 or 6239) &&
            !QuestCatalog.RequirementsMet(row,id)) return null;
        if (id is 2941 or 2942 && (row.Level<90 || !QuestCatalog.RequirementsMet(row,id)))
            return null;
        if ((id == SiroccoTrials.Parent || SiroccoTrials.Handles(id)) &&
            (row.Level < 100 || !QuestCatalog.RequirementsMet(row,SiroccoTrials.Parent))) return null;
        if (EpicQuests.ClearObjective(id) is {Raid: >0} &&
            !QuestCatalog.RequirementsMet(row,id==8743 ? 8736u : id)) return null;
        var expert = ExpertJobs.Route(id);
        if (expert != null && (!QuestCatalog.RequirementsMet(row, id) ||
            active.Any(q => ExpertJobs.Route(q) is { } other && other.Id != expert.Id))) return null;
        bool petStep = PetProgress.Steps.ContainsKey(id);
        if (petStep && !QuestCatalog.RequirementsMet(row,id)) return null;
        // A normal hand-in must agree with the active quest counter. Only the
        // verified room/object callbacks above can finish a step directly.
        if (!mapStep && !objectStep && QuestRemaining(row, id) != 0) return null;

        var inventory = GetInventory(row);
        var costs = PetProgress.Cost(id) ?? ExpertJobs.Cost(id) ?? (NpcQuests.Handles(id) ? NpcQuests.Items(id)
            : QuestCollectionDrops.Get(id)?.Requirements ?? Array.Empty<int>());
        if (id==4745)
        {
            if (costs is not [2,30]) return null;
            int owed=30-ReservedMedals(row);
            costs=owed==0 ? Array.Empty<int>() : new[]{2,owed};
        }
        int gold = GetGold(row);
        if (!ConsumeQuestItems(row, inventory, costs, ref gold)) return null;

        var reward = QuestRewards.Resolve(row, id, choice);
        if (!reward.HasValue) return null;
        var (exp, coins, items) = reward.Value;
        // CN100 [sub reward] names the manual. Pay once at the regular
        // hand-in, so giving up and repeating a fight cannot duplicate it.
        if (id==2674 && !items.Any(x=>x.Item==10158452))
            items.Add((10158452L,1L));
        if (TitleBook.Handles(id) && (costs.Length != 0 || !TitleBook.CorrectReward(id, items))) return null;
        exp = GrowthContractExp(row, exp, quest:true);
        if (coins > int.MaxValue - gold) return null;
        gold += (int)coins;
        string state = row.StateJson;
        if (id == 6404 && JsonNode.Parse(state)?["quest_reward_receipts"]?["6404"]?.GetValue<bool>() == true)
            items.Clear();
        if (costs.Length != 0)
        {
            var consumed = JsonNode.Parse(state)!.AsObject();
            foreach (var old in GetInventory(row))
                if (!inventory.Any(item => item.Slot == old.Slot) &&
                    !ClearBagPosition(consumed, row, old.Slot, false)) return null;
            state = consumed.ToJsonString();
        }
        // Both village conversations grant the same account material. Keep
        // the receipt even if the character that completed them is retired.
        int leaves=0,marks=0;
        if (!PostgresUp && WorldTreeStory.Handles(id))
        {
            if (items.Count!=1 || items[0].Item!=WorldTreeStory.Reward || items[0].Count!=7) return null;
            leaves=(int)items[0].Count;
            items.Clear();
        }
        if (Sanctuary.Quest(id))
        {
            if (PostgresUp || !QuestCatalog.RequirementsMet(row,id)) return null;
            if (Sanctuary.ScenarioQuest(id))
            {
                // CommitQuestAndAdventure stores the account receipt and
                // the full stack together. Never create an extra bag copy.
                if (items.Count!=1 || items[0].Item!=Sanctuary.Mark || items[0].Count!=100) return null;
                marks=(int)items[0].Count;
                items.Clear();
            }
            else if (id==17004 && (items.Count!=1 || items[0].Item!=490026346 || items[0].Count!=1)) return null;
        }
        if (!TryAddQuestItems(row, inventory, items, ref state, out missingEquipmentSlots)) return null;

        if (PetProgress.Evolves(id))
        {
            // [normaly repeat] is per pet. The new form stops this offer,
            // while another pet of the starting species can still evolve.
            state = PetProgress.Evolve(row,state,id);
            if (state == null) return null;
        }
        else completed.Add(id);
        uint scene = LevelStory.SceneFlag(id);
        if (scene != 0 && !completed.Contains(scene)) completed.Add(scene);
        if (id is 12384 or 12401)
        {
            QuestCatalog.IncludeLucilleClosures(completed);
            active.RemoveAll(q => q == 12372u || (q == 12373u && id == 12384u));
        }
        // A completed parent closes the other options without falsely
        // recording every alternative as a completed quest.
        active.RemoveAll(q => q == id || q == scene || EpicQuests.RequiredSubs(id).Contains(q));
        EpicQuests.AddNextSteps(active, completed);
        if (costs.Length != 0 || items.Count != 0) state = WithInventory(state, inventory);
        if (gold != GetGold(row)) state = WithGold(state, gold);
        state = WithCompletedQuests(WithAcceptedQuests(state, active), completed);
        var root = JsonNode.Parse(state)!.AsObject();
        foreach (string key in new[] { "npc_quest_ready", "epic_hunt_counts", "quest_hunt_ready", "wisdom_map_ready", "quest_clear_counts", "quest_last_clear_day" })
        {
            if (root[key] is not JsonObject progress) continue;
            progress.Remove(id.ToString());
            if (id is 12384 or 12401) progress.Remove("12372");
            if (id == 12384) progress.Remove("12373");
        }
        if (id == SirocoStory.Quest) (root["story_map_ready"] as JsonObject)?.Remove(id.ToString());
        if (EpicQuests.IsDaily(id)) root["quest_daily_day"] = FatigueDay(DateTimeOffset.UtcNow);
        if (id == BoardAirshipQuest) root.Remove("quest_airship_used");
        if (SoulTournament.Drill(id)) (root["solo_duel_drills"] as JsonObject)?.Remove(id.ToString());
        if (id==4745) root.Remove("duel_4745");
        if (id==2674) root["solo_duel_tp"]=2; // single-player rule, not a PVF quantity
        if (TitleBook.Handles(id) && !TitleBook.PlanSectionMail(root,id,completed)) return null;
        MarkGuideReward(root, id);
        if (id is 12122 or 12143)
            (root["challenge_handins"] ??= new JsonObject())[id.ToString()] = true;
        if (ExpertJobs.IsStart(id)) ExpertJobs.Grant(root, expert);
        if (expert is { Tool: >0 } && id==expert.Quests[1] &&
            items.Any(i=>i.Item==expert.Tool && i.Count==1) && root["expert_job"] is JsonObject lesson)
        {
            var prior=GetInventory(row);
            var added=inventory.Where(i=>i.ItemId==expert.Tool && i.Count==1 &&
                !prior.Any(old=>old.Slot==i.Slot)).ToArray();
            if (added.Length==1) lesson[LessonToolSlot]=added[0].Slot;
        }
        if (ExpertJobs.IsFinal(id)) (root["expert_job"] as JsonObject)?.Remove("practice");
        if (petStep) (root["pet_quest_serial"] as JsonObject)?.Remove(id.ToString());

        int slotBit = QuestCatalog.EquipSlotBit(id);
        if (slotBit != 0) root["ex_equip_slot_stat"] = GetEquipSlotStat(row) | slotBit;
        int awakening = QuestCatalog.Awakening(id);
        int grow = GetGrowType(row);
        if (awakening > 0 && (grow >> 4) < awakening)
        {
            if ((grow >> 4) + 1 != awakening) return null;
            grow = (grow & 15) | (awakening << 4);
            // Apply the new stage at the old level once. Any EXP below
            // grants only the ranks unlocked by the subsequent level-up.
            GrantGrowthSkills(root,row.Job,GetGrowType(row),row.Level,(byte)grow,row.Level);
            root["grow_type"] = grow;
        }

        state = root.ToJsonString();
        int level = row.Level;
        if (exp > 0 && level < 100)
        {
            var gain = AddExpToState(state, exp);
            level = gain.Level;
            state = WithExpAndLevel(state, gain.TotalExp, level);
        }

        // Apply campaign catch-up only on the transition that unlocked it.
        if (EpicQuests.ParentOf(id) == 0 && EpicQuests.ClearObjective(id) is not { Percent: > 0 }
            && (exp != 0 || coins != 0 || items.Count != 0) && level < 100)
        {
            var planned = row with { StateJson = state, Level = level };
            int next = QuestCatalog.NextStoryLevel(planned,id);
            if (next > level)
            {
                ulong threshold = TotalExpForLevel(next);
                ulong current = GetExp(planned);
                if (threshold > current)
                {
                    exp = (uint)Math.Min(uint.MaxValue, (ulong)exp + threshold - current);
                    level = next;
                    state = WithExpAndLevel(state, threshold, level);
                }
            }
        }
        if (ExpertJobs.IsStart(id))
        {
            var advanced = row with { StateJson = state, Level = level };
            var skills = GetSkills(advanced);
            ExpertJobs.LearnSkill(row, expert, skills);
            if (skills.Count > byte.MaxValue) return null;
            state = WithSkillsAndSpSpent(state, skills, GetSpSpent(advanced));
        }
        // One explicit hand-in, including repeatable quests. A map transition,
        // an automatic sub-step and an account sync have no hand-in here.
        var saved = CommitWithPassFact(row,13,handIn ? 1 : 0,
            ()=>CommitQuestAndAdventure(row,state,level,exp,id,leaves));
        return saved == null ? null : new QuestCompletion(saved, row.Level >= 100 ? 0u : exp,leaves,marks);
    }

    private static bool ConsumeQuestItems(CharRow row, List<(int Slot, long ItemId, long Count)> inventory,
        int[] costs, ref int gold)
    {
        if ((costs.Length & 1) != 0) return false;
        for (int i = 0; i < costs.Length; i += 2)
        {
            int id = costs[i], remaining = costs[i + 1];
            if (id < 0 || remaining <= 0) return false;
            if (id == 0)
            {
                if (gold < remaining) return false;
                gold -= remaining;
                continue;
            }
            for (int j = inventory.Count - 1; j >= 0 && remaining > 0; j--)
            {
                var item = inventory[j];
                if (item.ItemId != id || LockedInBag(row,item.Slot)) continue;
                int used = (int)Math.Min(item.Count, remaining);
                remaining -= used;
                if (used == item.Count) inventory.RemoveAt(j);
                else inventory[j] = (item.Slot, id, item.Count - used);
            }
            if (remaining != 0) return false;
        }
        return true;
    }

    private static bool AddQuestItems(CharRow row, List<(int Slot, long ItemId, long Count)> inventory,
        List<(long Item, long Count)> rewards, ref string state)
        => TryAddQuestItems(row, inventory, rewards, ref state, out _);

    private static bool TryAddQuestItems(CharRow row, List<(int Slot, long ItemId, long Count)> inventory,
        List<(long Item, long Count)> rewards, ref string state, out int missingEquipmentSlots)
    {
        missingEquipmentSlots = 0;
        if (rewards.Count == 0) return true;
        static bool Gear(long id) => QuestRewards.IsEquipment(id) || EquipmentMetadata.WornSlot(id) >= 0;
        for (int i = 0; i < rewards.Count; i++)
        {
            var (item, count) = rewards[i];
            bool gear = Gear(item);
            if (!PlaceInBag(row, inventory, item, count, out var receipt, gear: gear))
            {
                // The local inventory already includes the part that fitted. Only count
                // remaining single pieces, including both copies of a paired weapon.
                if (gear && rewards.Skip(i).All(x => x.Count == 1 && Gear(x.Item)))
                {
                    var occupied = inventory.Select(x => x.Slot).ToHashSet();
                    var root = JsonNode.Parse(row.StateJson)!.AsObject();
                    if (occupied.Count == inventory.Count &&
                        Enumerable.Range(9, 32 + GetExpansionExtraSlots(row))
                            .All(slot => occupied.Contains(slot) || LockedForCraft(root, slot)))
                        missingEquipmentSlots = rewards.Count - i;
                }
                return false;
            }
            if (LockedInBag(row,receipt.Slot)) return false;
        }
        var received = WriteReceivedItems(row, state, inventory);
        if (received == null) return false;
        state = received;
        return true;
    }
}
