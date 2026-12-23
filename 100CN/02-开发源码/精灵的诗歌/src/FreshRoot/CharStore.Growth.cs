using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace FreshRoot;

public sealed partial class CharStore
{
    private static Dictionary<int,(int Level,int Slot)> StartingSkills(int job, byte grow, int level) =>
        SkillBranches.Initial(grow,level,job).ToDictionary(r => r[0], r => (r[1],r[2]));

    private static Dictionary<int,(int Level,int Slot)> StoredSkills(JsonElement root)
    {
        var result = new Dictionary<int,(int Level,int Slot)>();
        if (!root.TryGetProperty("skills",out var entries) || entries.ValueKind != JsonValueKind.Array)
            return result;
        foreach (var e in entries.EnumerateArray())
        {
            if (e.ValueKind != JsonValueKind.Array || e.GetArrayLength() != 3 ||
                e[0].ValueKind != JsonValueKind.Number || !e[0].TryGetInt32(out int id) || id <= 0 ||
                e[1].ValueKind != JsonValueKind.Number || !e[1].TryGetInt32(out int rank) || rank < 0 ||
                e[2].ValueKind != JsonValueKind.Number || !e[2].TryGetInt32(out int slot) || slot < 0) continue;
            result[id] = (rank,slot);
        }
        return result;
    }

    private static void WriteSkills(JsonObject root, IReadOnlyDictionary<int,(int Level,int Slot)> skills, long spent)
    {
        var rows = new JsonArray();
        foreach (var (id,skill) in skills.OrderBy(k => k.Key))
            rows.Add(new JsonArray(id,skill.Level,skill.Slot));
        root["skills"] = rows;
        root["sp_spent"] = Math.Max(0L,spent);
    }

    // A branch may give a free rank at level 5, 10 or 15 even if the player
    // chose that branch at creation. A single EXP award may span all three.
    private static void GrantGrowthSkills(JsonObject root, int job, byte before, int oldLevel, byte grow, int level)
    {
        if (!SkillBranches.HasBranch(job,grow & 15)) return;
        using var doc = JsonDocument.Parse(root.ToJsonString());
        var skills = StoredSkills(doc.RootElement);
        long spent = root["sp_spent"]?.GetValue<long>() ?? 0;
        if (skills.Count == 0)
        {
            WriteSkills(root,StartingSkills(job,grow,level),spent);
            return;
        }

        // Already paid for a rank which the new branch now grants for free?
        // Refund just the overlap. Higher ranks and the previous slot survive.
        var previous = StartingSkills(job,before,oldLevel);
        bool discount = root["completed_quests"] is JsonArray quests &&
            quests.Any(q => q?.GetValue<uint>() is 6413 or EnlightenmentQuest);
        var floors = StartingSkills(job,grow,level);
        if (before == 0 && grow is > 0 and < 16)
            spent = ApplyBranchLimits(job,grow,level,skills,previous,floors,spent,discount,false);
        foreach (var (id,floor) in floors)
        {
            if (!skills.TryGetValue(id,out var known)) continue;
            int start = previous.GetValueOrDefault(id).Level;
            int end = Math.Min(known.Level,floor.Level);
            if (start >= end || SkillBranches.Get(job,id,before) is not { UsesTp:false } def) continue;
            for (int rank=start+1;rank<=end;rank++) spent-=AwakeningSp.Cost(discount,job,id,def,rank);
        }
        SkillBranches.Grant(skills,grow,level,job);
        WriteSkills(root,skills,spent);
    }

    // explain_43: over-level ranks are returned on the login after contract
    // expiration. Do not treat an absent contract record as an expired one.
    internal CharRow ReconcileGrowthAtSelection(CharRow row)
    {
        byte grow = GetGrowType(row);
        if (!SkillBranches.HasBranch(row.Job,grow & 15)) return row;
        using var doc = JsonDocument.Parse(row.StateJson);
        var previous = StoredSkills(doc.RootElement);
        var floors = StartingSkills(row.Job,grow,row.Level);
        var skills = previous.Count == 0
            ? new Dictionary<int,(int Level,int Slot)>(floors)
            : new Dictionary<int,(int Level,int Slot)>(previous);
        SkillBranches.Grant(skills,grow,row.Level,row.Job);
        bool discount = AwakeningSp.Enabled(row);
        long spent = discount ? AwakeningSp.Reprice(row) : GetSpSpent(row);
        if ((grow & 15) != 0)
            spent = ApplyBranchLimits(row.Job,grow,row.Level,skills,StartingSkills(row.Job,0,row.Level),
                floors,spent,discount,true);
        long expires = PremiumExpirations(row.AccountId).GetValueOrDefault((byte)27);
        if (expires > 0 && expires <= DateTimeOffset.UtcNow.ToUnixTimeSeconds())
        {
            var contracted = new Dictionary<int,(int Level,int Slot)>(skills);
            var trimmed = new HashSet<int>();
            int awakening = FixedSkillLevels.Awakening(row.Job,grow);
            if (awakening > 0 && contracted.ContainsKey(awakening)) trimmed.Add(awakening);
            void Trim(int id, SkillCatalog.Def def, int target)
            {
                var current = skills[id];
                if (target >= current.Level) return;
                if (!def.UsesTp)
                    for (int r=target+1;r<=current.Level;r++) spent -= AwakeningSp.Cost(discount,row.Job,id,def,r);
                if (target == 0) skills.Remove(id);
                else skills[id] = (target,current.Slot);
                trimmed.Add(id);
            }
            foreach (var (id,value) in contracted)
            {
                if (id == FixedSkillLevels.BasicAttack || id == awakening || ExpertJobs.IsSkill(id)) continue;
                var def = SkillBranches.Get(row.Job,id,grow);
                if (def == null || value.Level > SkillCatalog.Cap(def,row.Level+5)) continue;
                Trim(id,def,Math.Max(floors.GetValueOrDefault(id).Level,SkillCatalog.Cap(def,row.Level)));
            }
            // Limit cascading refunds to prerequisites lost in this operation.
            int count;
            do
            {
                count = trimmed.Count;
                if (count == 0) break;
                foreach (var id in skills.Keys.ToArray())
                {
                    if (id == FixedSkillLevels.BasicAttack || id == awakening || ExpertJobs.IsSkill(id)) continue;
                    var def = SkillBranches.Get(row.Job,id,grow);
                    if (def == null) continue;
                    for (int i=0;i+1<def.Prereq.Length;i+=2)
                    {
                        int pre = def.Prereq[i], rank = def.Prereq[i+1];
                        if (!trimmed.Contains(pre) ||
                            FixedSkillLevels.Rank(pre,skills.GetValueOrDefault(pre).Level,awakening,row.Level,false) >= rank ||
                            FixedSkillLevels.Rank(pre,contracted.GetValueOrDefault(pre).Level,awakening,row.Level,true) < rank) continue;
                        Trim(id,def,floors.GetValueOrDefault(id).Level);
                        break;
                    }
                }
            } while (count != trimmed.Count);
        }

        // Older clients marked removal from a shortcut with 255. It is a
        // command marker, not a common storage position for multiple skills.
        var slots = skills.Values.Select(v=>v.Slot).ToHashSet();
        foreach (var (id,v) in skills.Where(p=>p.Value.Slot==255).OrderBy(p=>p.Key).ToArray())
        {
            int next = SkillCatalog.FreeListSlot(slots);
            if (next < 0) break;
            skills[id] = (v.Level,next);
            slots.Add(next);
        }
        bool sameSkills = spent == GetSpSpent(row) && skills.Count == previous.Count &&
            skills.All(p=>previous.TryGetValue(p.Key,out var v) && v==p.Value);
        if (doc.RootElement.TryGetProperty("expert_job",out _))
        {
            var root=JsonNode.Parse(row.StateJson)!.AsObject();
            if (ExpertJobs.RefreshRank(root,row.Level))
            {
                if (!sameSkills && skills.Count<=byte.MaxValue) WriteSkills(root,skills,spent);
                return CommitCharacterState(row,root.ToJsonString()) ?? row;
            }
        }
        if (sameSkills) return row;
        return CommitSkillPlan(row,skills,Math.Max(0,spent)) ?? row;
    }
}
