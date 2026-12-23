using System;
using System.Linq;
using System.Collections.Generic;
namespace FreshRoot;

internal static partial class AwakeningSp
{
    // The new scroll quest explicitly cascades 6413. Neither level nor
    // awakening stage alone is proof of the skill discount.
    internal static bool Enabled(CharRow row) =>
        CharStore.GetCompletedQuests(row).Any(id => id is 6413 or CharStore.EnlightenmentQuest);

    internal static int Cost(bool enabled, int job, int id, SkillCatalog.Def def, int rank)
    {
        int price = SkillCatalog.Cost(def,rank);
        return enabled && !def.UsesTp ? Math.Max(0,price - Reduction(job,id,rank)) : price;
    }

    // Reprice only when the recorded balance matches all paid ranks at full
    // price. A discounted, partial or unrecognized ledger cannot be credited twice.
    internal static long Reprice(CharRow row)
    {
        long spent = CharStore.GetSpSpent(row);
        if (spent == 0) return 0;
        byte grow = CharStore.GetGrowType(row);
        var floors = SkillBranches.Initial(grow,row.Level,row.Job).ToDictionary(s=>s[0],s=>s[1]);
        long full = 0, reduced = 0;
        foreach (var (id,skill) in CharStore.GetSkills(row))
        {
            if (ExpertJobs.IsSkill(id)) continue;
            var def = SkillBranches.Get(row.Job,id,grow);
            if (def == null || skill.Level > byte.MaxValue) return spent;
            if (def.UsesTp) continue;
            for (int rank = floors.GetValueOrDefault(id)+1; rank<=skill.Level; rank++)
            {
                full += SkillCatalog.Cost(def,rank);
                reduced += Cost(true,row.Job,id,def,rank);
            }
        }
        return full == spent ? reduced : spent;
    }
}
