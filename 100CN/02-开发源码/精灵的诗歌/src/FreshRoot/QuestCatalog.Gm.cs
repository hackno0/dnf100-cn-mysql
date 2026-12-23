using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;
namespace FreshRoot;
public static partial class QuestCatalog
{
    internal sealed record GmQuest(uint Id,string Grade,int Min,int Max,ushort Event,string Reason,bool Daily);
    internal sealed record Plan(string Token,uint[] Ids,GmQuest[] Rows);
    internal static Plan Preview(CharRow row,ActivityControl switches,bool awaken=false,uint faction=0)
    {
        if(faction!=0&&!FactionQuests.Handles(faction))throw new InvalidDataException("未知分支。");
        var entries=new Dictionary<uint,GmQuest>();
        var ids=new List<uint>();
        var state=row;
        for(int pass=0;pass<5;pass++)
        {
            var stage=Compute(state,switches,awaken,faction);
            foreach(var entry in stage.Rows)
                if(!entries.TryGetValue(entry.Id,out var previous)||previous.Reason!="本次完成")entries[entry.Id]=entry;
            ids.AddRange(stage.Ids);
            if(stage.Ids.Length==0)break;
            var next=CharStore.LevelQuestState(state,stage.Ids);
            var current=state with{StateJson=next.ToJsonString()};
            bool again=CharStore.GetGrowType(current)!=CharStore.GetGrowType(state)||CharStore.HopeUnlocked(current)!=CharStore.HopeUnlocked(state);
            state=current;
            if(!again)break;
        }
        string token=CharStore.GmToken(new{row.Id,row.Name,row.Level,row.StateJson,revision=switches.Read().Revision,ids,awaken,faction,day=CharStore.FatigueDay(DateTimeOffset.UtcNow)});
        return new(token,ids.Distinct().ToArray(),entries.Values.ToArray());
    }
    private static Plan Compute(CharRow row,ActivityControl switches,bool awaken,uint faction)
    {
        int grow=CharStore.GetGrowType(row);
        var active=CharStore.GetAcceptedQuests(row).ToHashSet();
        var done=EffectiveCompleted(row).ToHashSet();
        var books=CharStore.UnlockedStoryBooks(row);
        var events=switches.VisibleEventIds().ToHashSet();
        var reason=new Dictionary<uint,string>();
        var pending=new List<Quest>();
        var added=new List<uint>();
        var all=Quests.Value.OrderByDescending(q=>active.Contains(q.Id)).ThenBy(q=>q.Min).ThenBy(q=>q.Id).ToArray();
        string Skip(Quest q)
        {
            var id=q.Id;
            if(done.Contains(id))return "已完成";
            // 称号簿依赖实绩和领取记录。按等级只标完成会使尚未领取的称号永久失去入口。
            if(q.Grade=="`[title]`")return "称号簿保留实绩与领奖";
            if(row.Level<q.Min||!active.Contains(id)&&row.Level>q.Max)return "不在等级范围";
            if(Sanctuary.Quest(id)||q.Event==2646||q.Event!=0&&!events.Contains(q.Event)||q.EventOnly&&!active.Contains(id))return "活动未开放或未接取";
            if(q.Grade is "\x60[invisible]\x60" or "\x60[system]\x60")return "系统标记";
            // 本版 6423 的 [reward type] 为 [awakening type] 3，正常交付用
            // AwakeningDialogue。未勾选时必须保留 12313 的卷轴和完整四步任务。
            int stage=id==6423 ? 3 : q.Awakening;
            bool selfAwakening=q.Grade=="\x60[realization]\x60" && q.Chain==3 && row.Job is 9 or 10;
            if(stage>0&&(!awaken||stage!=(grow>>4)+1||((grow&15)==0&&row.Job is not (9 or 10)))||
               !awaken&&q.Chain is 3 or 4 || q.Grade=="\x60[realization]\x60"&&!selfAwakening ||
               id==999||q.Chain is 10 or 20||PetProgress.Evolves(id))
                return "请在游戏内完成转职、觉醒或专属选择";
            if(Shared(id))return "账号共用，保留其他角色进度";
            if(!CharacterEligible(row,q,grow)||!BladeSongRestrictions.CanAcceptQuest(row,id)||
               BladeSongRestrictions.IsBladeQuest(id)&&!BladeSongRestrictions.IsBladeSongChar(row))return "职业或角色条件不符";
            if(!FactionQuests.Visible(row,id)||FactionQuests.Handles(id)&&!active.Contains(id)&&FactionQuests.Choice(row)!=id&&id!=faction)
                return "阵营分支需本人选择";
            if(!active.Contains(id)&&EpicQuests.AssignedOnEntry(id))return "等待副本内抽取";
            if(!active.Contains(id)&&!OpenForOffer(q,events,books,true))return "未解锁或非独立任务";
            if(!active.Contains(id)&&(q.Excluded.Any(active.Contains)||NorthmyreChoice(id)&&active.Any(NorthmyreChoice)))return "与已接任务互斥";
            return "";
        }
        foreach(var q in all)
        {
            var why=Skip(q);
            reason[q.Id]=why;
            if(why=="")pending.Add(q);
        }
        var eligible=pending.Select(q=>q.Id).ToHashSet();
        // 只走已确定的路线。未选定的互斥目标、随机日常和跨角色任务都保留在例外清单中。
        bool Accept(Quest q)
        {
            uint id=q.Id;
            if(done.Contains(id)||EpicQuests.IsSubOfCompletedParent(id,done)){reason[id]="已完成上级任务";return false;}
            if(!EpicQuests.DailyAvailable(id,active,done)){reason[id]="本日已占用次数";return false;}
            if(q.Excluded.Any(done.Contains)||NorthmyreChoice(id)&&done.Any(NorthmyreChoice)){reason[id]="已走其他分支";return false;}
            if(!active.Contains(id)&&!RequirementsMet(q,done)){reason[id]="前置条件未满足";return false;}
            if(!active.Contains(id)&&((NorthmyreChoice(id)&&eligible.Count(NorthmyreChoice)>1)||
                q.Excluded.Any(x=>eligible.Contains(x)&&!done.Contains(x)&&ById.Value.TryGetValue(x,out var alt)&&RequirementsMet(alt,done))))
                {reason[id]="互斥分支需本人选择";return false;}
            var parent=EpicQuests.ParentOf(id);
            if(parent!=0&&!active.Contains(parent)){reason[id]="等待上级任务";return false;}
            if(!EpicQuests.CanUseStep(id,active,done)){reason[id]="等待前一步";return false;}
            var children=EpicQuests.RequiredSubs(id);
            if(children.Length>0)
            {
                active.Add(id);
                if(EpicQuests.NeedsAllSteps(id)?!children.All(done.Contains):!children.Any(done.Contains))
                {reason[id]="等待子任务";return false;}
            }
            return true;
        }
        for(int round=0;round<=all.Length&&pending.Count>0;round++)
        {
            var next=new List<Quest>();
            int previous=active.Count;
            int n=added.Count;
            foreach(var q in pending)
            {
                if(!Accept(q)){next.Add(q);continue;}
                active.Remove(q.Id);
                done.Add(q.Id);added.Add(q.Id);reason[q.Id]="本次完成";
                uint scene=LevelStory.SceneFlag(q.Id);
                if(scene!=0)done.Add(scene);
            }
            pending=next;
            if(n==added.Count&&previous==active.Count)break;
        }
        var rows=all.Select(x=>new GmQuest(x.Id,x.Grade.Replace("\x60","").Replace("[","").Replace("]",""),x.Min,x.Max,x.Event,reason[x.Id],EpicQuests.IsDaily(x.Id))).ToArray();
        return new("",added.ToArray(),rows);
    }
}
public sealed partial class CharStore
{
    internal static CharRow DatedQuests(CharRow row)
    {
        var root=JsonNode.Parse(row.StateJson)!.AsObject();
        return ResetDailyQuests(root,FatigueDay(DateTimeOffset.UtcNow))?row with{StateJson=root.ToJsonString()}:row;
    }
    internal object GmCompleteLevel(CharRow original,string token,bool awaken=false,uint faction=0)
    {
        var row=DatedQuests(original);
        var plan=QuestCatalog.Preview(row,ActivitySwitches,awaken,faction);
        var root=JsonNode.Parse(row.StateJson)!.AsObject();
        if(token!=plan.Token)
        {
            if(root["gm_level_receipt"]?.ToString()==token)return new{message="本批任务已经完成，未重复写入。",count=0};
            throw new InvalidDataException("任务条件或角色状态已变化，请刷新范围。");
        }
        if(plan.Ids.Length==0)throw new InvalidDataException("当前没有可标记的任务。");
        root=LevelQuestState(row,plan.Ids);
        root["gm_level_receipt"]=token;
        return SaveGm(original,root,$"已完成 {plan.Ids.Length} 项适用任务，未发放奖励。");
    }
    // 预览和提交复用同一套进度变更。确认后一次落盘，不分多次提交。
    internal static JsonObject LevelQuestState(CharRow row,uint[] ids)
    {
        var root=JsonNode.Parse(row.StateJson)!.AsObject();
        var completed=GetCompletedQuests(row).ToHashSet();
        int slots=GetEquipSlotStat(row);
        foreach(var id in ids)
        {
            completed.Add(id);
            if(id==EnlightenmentQuest)completed.Add(6413u);
            if(FactionQuests.Handles(id))root["faction_choice"]=id;
            if(id is 12384 or 12401)
            {
                var list=completed.ToList();QuestCatalog.IncludeLucilleClosures(list);
                completed.UnionWith(list);
            }
            uint scene=LevelStory.SceneFlag(id);
            if(scene!=0)completed.Add(scene);
            slots|=QuestCatalog.EquipSlotBit(id);
            foreach(string key in new[]{"npc_quest_ready","epic_hunt_counts","quest_hunt_ready","wisdom_map_ready","quest_clear_counts","quest_last_clear_day","story_map_ready","solo_duel_drills"})
                (root[key] as JsonObject)?.Remove(id.ToString());
        }
        var accepted=GetAcceptedQuests(row).Where(x=>!completed.Contains(x)&&!EpicQuests.IsSubOfCompletedParent(x,completed)).ToArray();
        bool discount=ids.Any(id=>id is EnlightenmentQuest or 6413)&&!AwakeningSp.Enabled(row);
        // 先按原费率处理一、二觉学习，再按卷轴的正常顺序折算已投入 SP。
        root["completed_quests"]=discount
            ? JsonSerializer.SerializeToNode(completed.Where(id=>id is not (EnlightenmentQuest or 6413)))
            : JsonSerializer.SerializeToNode(completed);
        root["accepted_quests"]=JsonSerializer.SerializeToNode(accepted);
        if(slots!=GetEquipSlotStat(row))root["ex_equip_slot_stat"]=slots;
        byte grow=GetGrowType(row);
        foreach(var stage in ids.Where(id=>id!=6423).Select(QuestCatalog.Awakening).Where(x=>x>0).Distinct().Order())
        {
            if(stage!=(grow>>4)+1)throw new InvalidDataException("觉醒顺序发生变化，请重新预览。");
            byte next=(byte)((grow&15)|(stage<<4));
            GrantGrowthSkills(root,row.Job,grow,row.Level,next,row.Level);
            root["grow_type"]=grow=next;
        }
        if(discount)
        {
            root["sp_spent"]=AwakeningSp.Reprice(row with{StateJson=root.ToJsonString()});
            root["completed_quests"]=JsonSerializer.SerializeToNode(completed);
        }
        if(ids.Contains(6423u))
            ApplyThirdAwakening(row with{StateJson=root.ToJsonString()},root);
        if(ids.Any(EpicQuests.IsDaily))root["quest_daily_day"]=FatigueDay(DateTimeOffset.UtcNow);
        return root;
    }
}
