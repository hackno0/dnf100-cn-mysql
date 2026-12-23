using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace FreshRoot;

internal static class GmCareerCatalog
{
    internal static readonly string[] Jobs = ["鬼剑士（男）","格斗家（女）","神枪手（男）","魔法师（女）","圣职者（男）","神枪手（女）","暗夜使者","格斗家（男）","魔法师（男）","黑暗武士","缔造者","鬼剑士（女）","守护者","魔枪士","圣职者（女）","枪剑士"];
    private static readonly string[][] Branches = [
        ["剑魂","鬼泣","狂战士","阿修罗","剑影"], ["气功师","散打","街霸","柔道家"],
        ["漫游枪手","枪炮师","机械师","弹药专家","合金战士"], ["元素师","召唤师","战斗法师","魔道学者","小魔女"],
        ["圣骑士","蓝拳圣使","驱魔师","复仇者"], ["漫游枪手","枪炮师","机械师","弹药专家"],
        ["刺客","死灵术士","忍者","影舞者"], ["气功师","散打","街霸","柔道家"],
        ["元素爆破师","冰结师","血法师","逐风者","次元行者"], [], [],
        ["驭剑士","暗殿骑士","契魔者","流浪武士","刃影"], ["精灵骑士","混沌魔灵","帕拉丁","龙骑士"],
        ["决战者","征战者","狩猎者","暗枪士"], ["圣骑士","异端审判者","巫女","诱魔者"],
        ["暗刃","特工","战线佣兵","源能专家"]
    ];
    internal static string BranchName(int job,int branch) => branch==0 ? Jobs[job] :
        branch<=Branches[job].Length ? Branches[job][branch-1] : $"分支 {branch}";
    internal static object[] ForLevel(int level) => Enumerable.Range(0,Jobs.Length).Select(job=>(object)new {
        id=job,name=Jobs[job],branches=Enumerable.Range(0,6)
            .Where(branch=>branch==0||job is not (9 or 10)&&SkillBranches.HasBranch(job,branch))
            .Select(branch=>new {id=branch,name=branch==0&&job is not (9 or 10)?"未转职":BranchName(job,branch),
                stages=Enumerable.Range(0,4).Where(stage=>stage==0||
                    AwakeningProfiles.Get(job,branch,stage) is {} profile&&level>=profile.MinLevel)
                .Select(stage=>new {id=stage,name=new[]{"未觉醒","一次觉醒","二次觉醒","三次觉醒"}[stage]})})
    }).ToArray();
}

public sealed partial class CharStore
{
    private object PanelCareersRead(CharRow row) => new {
        job=row.Job,grow=(int)GetGrowType(row),row.Level,jobs=GmCareerCatalog.ForLevel(row.Level),
        sp=AvailableSp(row),tp=AvailableTp(row),spent=GetSpSpent(row),tpBonus=PanelBonus(row,"gm_tp"),
        skills=GetSkills(row).OrderBy(x=>x.Key).Select(x=>new{id=x.Key,level=x.Value.Level,slot=x.Value.Slot})
    };

    private object PanelCareersWrite(CharRow row,JsonElement edit)
    {
        string action=edit.ActionName();
        if(action is "reset" or "sp" or "tp")return PanelProfileWrite(row,edit);
        if(action!="set")throw new InvalidDataException("未知转职操作。");
        int job=edit.Number("job",0,15),branch=edit.Number("branch",0,5),stage=edit.Number("stage",0,3);
        if(job is 9 or 10 ? branch!=0 : branch!=0&&!SkillBranches.HasBranch(job,branch))
            throw new InvalidDataException("该基础职业没有这个转职分支。");
        if(stage>0&&(AwakeningProfiles.Get(job,branch,stage) is not {} profile||row.Level<profile.MinLevel))
            throw new InvalidDataException("角色等级或觉醒阶段条件未满足。");
        byte grow=(byte)(branch|(stage<<4));
        if(job==row.Job&&grow==GetGrowType(row))throw new InvalidDataException("职业与觉醒没有变化。");
        if(PendingGrowthJobMail(row))throw new InvalidDataException("请先领取成长活动的转职奖励。");
        var root=JsonNode.Parse(row.StateJson)!.AsObject();
        Dictionary<int,(int Level,int Slot)> skills;
        if(job==row.Job)skills=CareerSkills(row,grow)??throw new InvalidDataException("技能状态异常，未修改。");
        else {
            if(GetEquipment(row).Any(e=>e.ItemId>0)||GetWornTalismans(row).Any()||
                GetTalismanItems(row).Any(t=>t.Slot is >=320 and <=328))
                throw new InvalidDataException("更换基础职业前，请先卸下全部装备、护石和符文。");
            skills=StartingSkills(job,grow,row.Level);
            var used=skills.Values.Select(x=>x.Slot).ToHashSet();
            foreach(var (id,value) in GetSkills(row).Where(x=>ExpertJobs.IsSkill(x.Key))) {
                int slot=used.Contains(value.Slot)?SkillCatalog.AllocateSlot(used,false):value.Slot;
                if(slot is <0 or >254||!used.Add(slot))throw new InvalidDataException("技能栏没有空间。");
                skills[id]=(value.Level,slot);
            }
        }
        if(skills.Count is 0 or >255)throw new InvalidDataException("该职业没有有效技能方案。");
        root["job"]=job;root["grow_type"]=grow;
        WriteSkills(root,skills,0);
        var after=row with {Job=job,StateJson=root.ToJsonString()};
        if(CareerConflict(row,after) is {} conflict)throw new InvalidDataException(conflict);
        return PanelSave(row,after.StateJson,"职业与觉醒");
    }
}
