using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace FreshRoot;

public static partial class QuestCatalog
{
    // Display names copied from the original 100 distribution's 任务名称.js.
    private static readonly Lazy<Dictionary<uint,string>> GmNames=new(()=> {
        var assembly=typeof(QuestCatalog).Assembly;
        using var stream=assembly.GetManifestResourceStream("FreshRoot.gm-quest-names.json")!;
        return JsonSerializer.Deserialize<Dictionary<uint,string>>(stream)!;
    });
    internal static string ManagerToken(CharRow row,ActivityControl activities)=>CharStore.GmToken(new {
        operation="task-edit",row.Id,row.AccountId,row.StateJson,revision=activities.Read().Revision,
        day=CharStore.FatigueDay(DateTimeOffset.UtcNow)
    });
    internal static object ManagerList(CharRow row,ActivityControl activities,JsonElement query)
    {
        string search=query.TryGetProperty("search",out var s)&&s.ValueKind==JsonValueKind.String?s.GetString()!.Trim():"";
        if(search.Length>80)throw new InvalidDataException("任务搜索最多 80 字。");
        string filter=query.TryGetProperty("state",out var f)?f.GetString()??"all":"all";
        string grade=query.TryGetProperty("grade",out var g)?g.GetString()??"":"";
        if(filter is not ("all" or "active" or "completed" or "available" or "locked"))throw new InvalidDataException("未知任务状态筛选。");
        int page=query.TryGetProperty("page",out var p)&&p.TryGetInt32(out var n)?Math.Clamp(n,1,2000):1;
        var done=EffectiveCompleted(row).ToHashSet();var active=CharStore.GetAcceptedQuests(row).ToHashSet();
        var available=Available(row,activities).ToHashSet();
        var rows=Quests.Value.Select(q=>new {
            id=q.Id,name=GmNames.Value.GetValueOrDefault(q.Id,$"任务 #{q.Id}"),
            grade=q.Grade.Replace("`","").Replace("[","").Replace("]",""),min=q.Min,max=q.Max,
            state=done.Contains(q.Id)?"completed":active.Contains(q.Id)?"active":available.Contains(q.Id)?"available":"locked",
            shared=Shared(q.Id),eligible=CharacterEligible(row,q.Id),previous=q.Previous,
            canComplete=CharacterEligible(row,q.Id)&&!Shared(q.Id)&&q.Event==0&&!q.EventOnly&&
                q.Awakening==0&&q.Grade is not ("`[realization]`" or "`[system]`" or "`[invisible]`")&&
                q.Id!=999&&q.Chain is not (10 or 20)&&!PetProgress.Evolves(q.Id)
        }).OrderBy(x=>x.min).ThenBy(x=>x.id).ToArray();
        var filtered=rows.Where(x=>(filter=="all"||x.state==filter)&&(grade==""||x.grade==grade)&&
            (search==""||x.id.ToString().Contains(search,StringComparison.Ordinal)||x.name.Contains(search,StringComparison.OrdinalIgnoreCase))).ToArray();
        int pages=Math.Max(1,(filtered.Length+49)/50);page=Math.Min(page,pages);
        return new {token=ManagerToken(row,activities),page,pages,total=filtered.Length,pageSize=50,
            activeCount=active.Count,completedCount=done.Count,grades=rows.Select(x=>x.grade).Distinct().Order().ToArray(),
            rows=filtered.Skip((page-1)*50).Take(50)};
    }

    internal static uint[] ManagerCompletion(CharRow row,IReadOnlyList<uint> selected,bool chain)
    {
        var result=new HashSet<uint>();var visiting=new HashSet<uint>();
        var done=EffectiveCompleted(row).ToHashSet();
        void Visit(uint id)
        {
            if(done.Contains(id)||result.Contains(id))return;
            if(!ById.Value.TryGetValue(id,out var q)||!CharacterEligible(row,id)||Shared(id)||q.Event!=0||q.EventOnly||
                q.Awakening>0||q.Grade is "`[realization]`" or "`[system]`" or "`[invisible]`"||
                id==999||q.Chain is 10 or 20||PetProgress.Evolves(id))
                throw new InvalidDataException($"任务 #{id} 需使用专用转职/账号/活动流程，整批未改。");
            if(!visiting.Add(id))throw new InvalidDataException("任务链存在循环，请逐项处理。");
            if(chain) {
                if(q.OtherPrevious is {Length:>0})throw new InvalidDataException($"任务 #{id} 有多条前置路线，请先指定路线。");
                foreach(uint previous in q.Previous)Visit(previous);
                var children=EpicQuests.RequiredSubs(id);
                if(children.Length>0&&!EpicQuests.NeedsAllSteps(id))throw new InvalidDataException($"任务 #{id} 需要选择子任务，请逐项处理。");
                foreach(uint child in children)Visit(child);
            }
            if(q.Excluded.Any(x=>done.Contains(x)||result.Contains(x))||result.Any(x=>ById.Value[x].Excluded.Contains(id)))
                throw new InvalidDataException($"任务 #{id} 与已完成分支互斥，整批未改。");
            visiting.Remove(id);result.Add(id);
            if(result.Count>2000)throw new InvalidDataException("任务链超过 2000 项，请分批处理。");
        }
        foreach(uint id in selected)Visit(id);
        return result.Order().ToArray();
    }
}

public sealed partial class CharStore
{
    internal object GmManageTasks(CharRow row,JsonElement payload,ActivityControl activities)
    {
        lock(_gate) {
            if(FindCharacter(row.Id)!=row||payload.Required("token")!=QuestCatalog.ManagerToken(row,activities))
                throw new InvalidDataException("任务或角色已变化，请刷新后重试。");
            string action=payload.ActionName();
            var root=JsonNode.Parse(row.StateJson)!.AsObject();
            var active=GetAcceptedQuests(row);var done=GetCompletedQuests(row);
            var fields=new[]{"npc_quest_ready","epic_hunt_counts","quest_hunt_ready","wisdom_map_ready","quest_clear_counts",
                "quest_last_clear_day","story_map_ready","solo_duel_drills","pet_quest_serial"};
            if(action is "reset" or "clear-active") {
                if(!payload.TryGetProperty("confirmName",out var name)||name.GetString()!=row.Name)
                    throw new InvalidDataException("请填写当前角色名确认清空。");
                foreach(string field in fields)root.Remove(field);
                root.Remove("quest_airship_used");
                root["accepted_quests"]=new JsonArray();
                if(action=="reset") {
                    root["completed_quests"]=JsonSerializer.SerializeToNode(done.Where(QuestCatalog.Shared));
                    root.Remove("faction_choice");root.Remove("gm_level_receipt");
                }
                return PanelSave(row,root.ToJsonString(),action=="reset"?"清空角色任务":"清空在接任务");
            }
            if(action is not ("complete" or "chain" or "uncomplete"))throw new InvalidDataException("未知任务操作。");
            var ids=payload.GetProperty("ids").EnumerateArray().Select(x=>x.GetUInt32()).ToArray();
            if(ids.Length is <1 or >50||ids.Distinct().Count()!=ids.Length)throw new InvalidDataException("请选择 1 至 50 个不同任务。");
            uint[] edits=action=="uncomplete"?ids:QuestCatalog.ManagerCompletion(row,ids,action=="chain");
            if(edits.Any(QuestCatalog.Shared))throw new InvalidDataException("账号共享任务需使用对应系统，未清除其他角色进度。");
            if(action=="uncomplete")done.RemoveAll(edits.Contains);
            else {done=done.Union(edits).Order().ToList();active.RemoveAll(edits.Contains);}
            foreach(string field in fields)if(root[field] is JsonObject progress)foreach(uint id in edits)progress.Remove(id.ToString());
            root["accepted_quests"]=JsonSerializer.SerializeToNode(active);
            root["completed_quests"]=JsonSerializer.SerializeToNode(done);
            return PanelSave(row,root.ToJsonString(),action=="uncomplete"?"取消任务完成":"测试完成任务");
        }
    }
}
