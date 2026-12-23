using System;
using System.Collections.Generic;

namespace FreshRoot;

public sealed partial class CharStore
{
    // A first job change can lower a skill cap. Only return the lost ranks,
    // never the free rank from the base job or a future contract allowance.
    private static long ApplyBranchLimits(int job, byte grow, int level,
        Dictionary<int,(int Level,int Slot)> skills,
        Dictionary<int,(int Level,int Slot)> shared,
        Dictionary<int,(int Level,int Slot)> floors, long spent, bool discount, bool legacy)
    {
        byte branch = (byte)(grow & 15);
        int awakening = FixedSkillLevels.Awakening(job,grow);
        var targets = new Dictionary<int,int>();
        bool Protected(int id) => id==FixedSkillLevels.BasicAttack || id==awakening || ExpertJobs.IsSkill(id);
        foreach (var (id,value) in skills)
        {
            if (Protected(id)) continue;
            var current = SkillBranches.Get(job,id,grow);
            if (current == null) continue;
            int cap = Math.Max(current.GrowMax0,floors.GetValueOrDefault(id).Level);
            if (value.Level <= cap && value.Level > 0) continue;
            var before = SkillBranches.Get(job,id,0);
            if (before == null || before.GrowMax0 <= cap ||
                value.Level > Math.Max(shared.GetValueOrDefault(id).Level,SkillCatalog.Cap(before,level+5))) continue;
            // Only a base-career limit change belongs here. Awakening changes
            // and contract expiry have their own rules and effective ranks.
            if (branch != grow && SkillBranches.Get(job,id,branch)?.GrowMax0 != current.GrowMax0) continue;
            if (value.Level > cap || (value.Level==0 && cap==0)) targets[id] = cap;
        }
        if (targets.Count==0) return spent;

        // Remove a dependent rank only if it just lost its prerequisite.
        // In particular, TP is derived from the remaining skills, not SP.
        bool changed;
        do
        {
            changed = false;
            foreach (var (id,value) in skills)
            {
                int floor = floors.GetValueOrDefault(id).Level;
                if (Protected(id) || targets.GetValueOrDefault(id,value.Level) <= floor) continue;
                var def = SkillBranches.Get(job,id,grow);
                if (def == null || value.Level > byte.MaxValue) continue;
                for (int i=0;i+1<def.Prereq.Length;i+=2)
                {
                    int pre=def.Prereq[i], required=def.Prereq[i+1];
                    if (!targets.TryGetValue(pre,out int remaining) || remaining>=required ||
                        skills[pre].Level<required) continue;
                    targets[id]=floor;
                    changed=true;
                    break;
                }
            }
        } while (changed);

        long refund=0;
        foreach (var (id,target) in targets)
        {
            var def = SkillBranches.Get(job,id,0);
            if (def == null || def.UsesTp) continue;
            int free = Math.Max(shared.GetValueOrDefault(id).Level,target);
            for (int rank=free+1;rank<=skills[id].Level;rank++)
                refund+=AwakeningSp.Cost(discount,job,id,def,rank);
        }
        if (refund > spent) return spent;
        if (legacy && refund > 0)
        {
            // Old saved characters have no transition record. Require a complete
            // match, including retained skills, before changing a paid rank.
            long accounted=0;
            foreach (var (id,value) in skills)
            {
                if (ExpertJobs.IsSkill(id)) continue;
                var def=SkillBranches.Get(job,id,grow);
                if (def==null || value.Level>byte.MaxValue) return spent;
                if (def.UsesTp) continue;
                int free=Math.Max(shared.GetValueOrDefault(id).Level,floors.GetValueOrDefault(id).Level);
                for (int rank=free+1;rank<=value.Level;rank++)
                    accounted+=AwakeningSp.Cost(discount,job,id,def,rank);
            }
            if (accounted!=spent) return spent;
        }
        foreach (var (id,target) in targets)
        {
            if (target == 0) skills.Remove(id);
            else skills[id]=(target,skills[id].Slot);
        }
        return spent-refund;
    }
}
