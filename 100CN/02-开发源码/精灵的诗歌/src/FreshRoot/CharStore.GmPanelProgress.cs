#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading.Tasks;
namespace FreshRoot;

public static partial class QuestCatalog
{
    internal static (object[] Rows,HashSet<uint> Allowed) PanelList(CharRow row,ActivityControl switches)
    {
        var active=CharStore.GetAcceptedQuests(row).ToHashSet();
        var done=EffectiveCompleted(row).ToHashSet();
        var plan=Compute(row,switches,false,0);
        var allow=plan.Ids.ToHashSet();
        var rows=plan.Rows.Select(q=>{
            var def=ById.Value[q.Id];
            int state=done.Contains(q.Id)?2:active.Contains(q.Id)?1:0;
            return (object)new{q.Id,q.Min,q.Max,q.Grade,q.Event,state,why=allow.Contains(q.Id)?"":q.Reason,
                prev=def.Previous,left=state==1?CharStore.QuestRemaining(row,q.Id):0};
        }).ToArray();
        return (rows,allow);
    }
}

public sealed partial class CharStore
{
    private static object PanelQuests(CharRow row,ActivityControl switches)=>new{list=QuestCatalog.PanelList(DatedQuests(row),switches).Rows};

    private object PanelQuestWrite(CharRow row,JsonElement edit,ActivityControl switches)
    {
        uint[] ids=edit.GetProperty("ids").EnumerateArray().Select(e=>e.GetUInt32()).ToArray();
        if(ids.Length is <1 or >64||ids.Distinct().Count()!=ids.Length)throw new InvalidDataException("请选择 1 至 64 个不同的任务。");
        string action=edit.ActionName();
        var working=DatedQuests(row);
        var initial=GetAcceptedQuests(working);
        var allowed=QuestCatalog.PanelList(working,switches).Allowed;
        foreach(var id in ids)
        {
            var list=GetAcceptedQuests(working);
            if(!allowed.Contains(id)||!QuestCatalog.CanAccept(working,id,switches)||NeoDimensionCN.QuestBit(id)!=0)
                throw new InvalidDataException($"任务 #{id} 前置未满足或需在游戏内处理，整批未改。");
            if(action=="accept")
            {
                if(list.Contains(id)||list.Count>=100)throw new InvalidDataException($"任务 #{id} 已接取或任务栏没有空位。");
                list.Add(id);
                EpicQuests.AddNextSteps(list,GetCompletedQuests(working));
                working=working with{StateJson=WithAcceptedQuests(working.StateJson,list)};
            }
            else if(action=="complete")
            {
                var children=EpicQuests.RequiredSubs(id);
                var done=QuestCatalog.EffectiveCompleted(working).ToHashSet();
                if(children.Length!=0&&(EpicQuests.NeedsAllSteps(id)?!children.All(done.Contains):!children.Any(done.Contains)))
                    throw new InvalidDataException($"请先处理 #{id} 的子任务。");
                working=working with{StateJson=LevelQuestState(working,[id]).ToJsonString()};
            }
            else if(action=="ready"&&initial.Contains(id))
            {
                var root=JsonNode.Parse(working.StateJson)!.AsObject();
                if(QuestRemaining(working,id)==0)throw new InvalidDataException($"任务 #{id} 已可交付。");
                string key=id.ToString();
                if(EpicQuests.ClearObjective(id) is {} clear&&clear.Raid==0)
                    (root["quest_clear_counts"]??=new JsonObject())[key]=clear.Count;
                else if(NpcQuests.Handles(id))
                    (root["npc_quest_ready"]??=new JsonObject())[key]=true;
                else if(WisdomQuest(id))
                    (root["wisdom_map_ready"]??=new JsonObject())[key]=true;
                working=working with{StateJson=root.ToJsonString()};
                if(QuestRemaining(working,id)!=0)throw new InvalidDataException($"任务 #{id} 仍需实物或专用流程，整批未改。");
            }
            else throw new InvalidDataException("请先接取需要标记的任务。");
        }
        if(action=="accept")
        {
            var next=GetAcceptedQuests(working);
            if(!GetAcceptedQuests(row).SequenceEqual(initial))throw new InvalidDataException("已跨日，请先进入角色刷新任务。");
            if(CommitQuestList(row,next)==null)throw new InvalidDataException("接取需额外空间或角色条件，整批未改。");
            return new{message=$"已接取 {ids.Length} 个任务。"};
        }
        return PanelSave(row,working.StateJson,"等级范围任务");
    }

    private object PanelTeam(CharRow row)
    {
        var a=GetAdventureProfile(row.AccountId);
        var ledger=ReadArad(AdventureData(row.AccountId))??throw new InvalidDataException("佣兵记录读取失败，已保留原数据。");
        var campaign=ledger.Campaign;
        return new{a.Name,a.Since,a.LoginDays,a.CharacterCount,a.Progress.Level,a.Progress.Experience,a.Progress.Capsule,
            a.Progress.Points,a.Progress.Coins,a.Progress.Glory,a.Record,
            members=a.Members.Select(c=>new{c.Name,c.Id,c.Level,c.Job,grow=GetGrowType(c)}),
            mercenaries=ledger.Roster.Mercenaries.Select(u=>new{u.Id,u.Job,u.Grow,u.Grade,u.Exp,u.RewardLevel,
                rest=campaign.RestUntil.GetValueOrDefault(u.Id),count=campaign.RestCount.GetValueOrDefault(u.Id)}),
            ledger.Roster.Presets,ledger.Current,campaign.Formation,campaign.Runs,campaign.Cleared,campaign.Claims};
    }

    private static readonly (string Key,string Label)[] PanelRaid=[
        ("prey","普雷"),("cosmofiend","超时空漩涡"),("sirocco_raid","希洛克"),("ozma","奥兹玛")];
    private static JsonObject PanelCounters(CharRow row,out bool busy)
    {
        var now=DateTimeOffset.UtcNow;
        var state=NormalizeDungeonCountsState(row.StateJson,now,out _);
        var root=JsonNode.Parse(NormalizeSiroccoChallengeState(state,now,out var challenge))!.AsObject();
        // A completed operation keeps its identity for exact saved-card
        // retries. Its day/week/fatigue admission fields close at settlement.
        bool Open(string prefix)=>new[]{"day","week","fatigue"}.Any(field=>root[prefix+field]!=null);
        busy=challenge.Open||root["special_entry_kind"]!=null||Open("exile_entry_")||Open("blackcrow_entry_");
        return root;
    }
    private object PanelChallenge(CharRow row)
    {
        var root=PanelCounters(row,out bool busy);
        var special=WeeklySpecialCounts(row);
        return new{busy,raids=PanelRaid.Select(x=>new{x.Label,daily=ReadCount(root,x.Key+"_daily"),weekly=ReadCount(root,x.Key+"_weekly")}),
            hard=root["sirocco_hard_clear_week"]?.ToString()==PreyWeek(DateTimeOffset.UtcNow),
            counts=CountsGm.Select(x=>new{label=x.Title,value=ReadCount(root,x.Key),x.Limit}),
            daily=special.Daily,weekly=special.Weekly,run=ReadCount(root,"sirocochallenge_daily"),week=ReadCount(root,"sirocochallenge_weekly")};
    }
    private object PanelChallengeWrite(CharRow row,JsonElement edit)
    {
        string group=edit.ActionName();
        if(group is not ("raids" or "week" or "daily" or "all"))throw new InvalidDataException("请选择刷新分组。");
        var root=PanelCounters(row,out bool busy);
        if(busy)throw new InvalidDataException("还有保留中的副本，请先结算或放弃后重试。");
        bool raids=group is "all" or "raids",week=group is "week" or "all",daily=group is "daily" or "all";
        if(raids)
        {
            foreach(var x in PanelRaid){root[x.Key+"_daily"]=0;root[x.Key+"_weekly"]=0;}
            root.Remove("sirocco_hard_clear_week");
        }
        if(week)
        {
            root["sirocochallenge_daily"]=0;root["sirocochallenge_weekly"]=0;
            root.Remove("sirocochallenge_cleared");
        }
        foreach(var c in CountsGm)
        {
            bool bonus=c.Key=="oculus_abyss_reward_daily"||c.Key.StartsWith("blackcrow_daily_",StringComparison.Ordinal);
            if(bonus?daily:week)root[c.Key]=0;
        }
        int day=AdventureServiceDay();
        var values=WeeklyDailyCounts(row,day);
        if(daily)for(int i=0;i<values.Length;i++)if(i!=RevelationColumn)values[i]=0;
        if(week)values[RevelationColumn]=0;
        if(week||daily)SetRevelationDaily(root,day,values);
        if(week)
        {
            var account=RevelationLedger(AdventureData(row.AccountId),day);
            if(account.RevelationEntries>0||account.RevelationRewards>0)
            {
                root["gm_weekly_refresh"]=Guid.NewGuid().ToString("N");
                if(CommitTeamAndCharacter(row,account with{RevelationEntries=0,RevelationRewards=0},root.ToJsonString(),row.Level)==null)
                    throw new InvalidDataException("次数同步失败。");
                return new{message="已刷新所选次数，含账号共享的启示之夜。"};
            }
        }
        return SaveGm(row,root,"已刷新所选次数，保留历史成就和未领记录。");
    }

    private static object PanelMaps(CharRow row)
    {
        var done=QuestCatalog.EffectiveCompleted(row).ToHashSet();
        var active=GetAcceptedQuests(row);
        return new{maps=StoryEntry.PanelIds.Distinct().Select(id=>(id,door:StoryEntry.ForSelection(row,id)))
            .Where(x=>x.door!=null).Select(x=>{
            var id=x.id;
            var door=x.door!;
            var entry=EpicQuests.DungeonEntry(id);
            return new{id,door.Level,door.Gate,door.FixedDifficulty,door.DifficultyMask,door.StartCost,door.Fatigue,door.Active,
                required=door.Finished.Any(done.Contains)?Array.Empty<uint>():door.Finished,locked=done.Contains(door.LockQuest)?0:door.LockQuest,
                activeOk=door.Active.Length==0||door.Active.Any(active.Contains),
                mazes=entry?.Mazes?.Select(m=>new{m.Maze,m.First,m.Boss,rooms=m.Rooms?.Length??0})};
        }).ToArray()};
    }
}

internal static partial class StoryEntry
{
    // Index of the explicit Door entries in StoryEntry.Pvf.cs. All values are resolved at page load.
    internal static readonly uint[] PanelIds=[
        AwakeningTrial.Dungeon,
        3,5,6,7,8,9,12,13,14,15,17,21,
        22,23,24,25,26,27,31,32,33,34,35,36,
        40,41,42,43,45,46,50,51,52,53,61,70,
        71,72,74,75,76,77,78,80,81,82,83,84,
        85,86,87,88,89,90,91,92,93,94,96,101,
        102,103,104,140,141,144,145,146,148,150,151,152,
        153,154,156,157,158,159,160,161,162,163,164,165,
        190,191,192,193,194,195,227,233,235,236,238,239,
        240,242,310,311,312,313,314,317,515,516,517,520,
        522,530,1000,1005,1006,1007,5054,5055,5056,5057,5058,5059,
        5060,5061,5062,5064,5065,5097,5098,5100,5107,5109,5110,5111,
        5112,5113,5114,5346,5406,5407,5408,5409,5410,5430,5431,5432,
        5433,5434,5435,7123,7144,7146,7147,7148,7149,7150,7151,7152,
        7153,7154,7155,7156,7157,7158,7159,7160,7161,7162,7163,7164,
        7191,7322,7527,7530,7533,7539,7542,9595,9597,9599,9600,9601,
        9602,9603,9604,9605,9606,9609,9610,9611,9612,9613,9614,9615,
        9616,9617,9618,9619,9650,100000002,100000003,100000004,100000005,100000006,100000146,100000147,
        100000148,100000149,100000150,100000151,100000153,100000154,100000155,100000156,100000157,100000158,100000159,100000160,
        100000161,100000163,100000164,100000165,100000175,100000176,100000177,100000178,100000179,100000180,100000181,100000195,
        100000196,100000197,100000199,100000209,100000210,100000211,100000212,100000214,100000215,100000286,100000287,100000325,
        100000326,100000327,100000328,100000329,100000336,100000337,100000338,100000339,100000491,100000492,100000493,100000494,
        100000495,100000496,100000497,100000498,100000499,100000500,100000522,100000523,100000524,100000525,100000555,100000556,
        100000557,100000558,100000559,100000618,100000619,100000620,100000621,100000622,100000623,100000624,100000625,100000626,
        100000627,100000628,100000629,100000655,100002474,100002475,100002476,100002477,100002478,100002479,100002480,100002481,
        100002482,100002483,100002484,100002485,100002486,100002487,100002488,100002489,100002511,100002512,100002576,291100268,
        291100293,291100308,291100309,291100317,291100318,291100319,291100321,291100331,291100332,291100335,291100371,291100373,
        291100374,291100420,291100421,291100422,291100423,291100424,291100425,291100426,291100427,291100428,291100429,291100430,
        291100431,291100432,291100433,291100434,291100435,400000897,400000916,400001383,400001384,400001385,
    ];
}
