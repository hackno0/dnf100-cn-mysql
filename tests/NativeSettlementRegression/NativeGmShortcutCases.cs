using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using FreshRoot;

internal static class NativeGmShortcutCases
{
    internal static void Run(AppConfig cfg,FileLog log,string root,Func<CharStore> reload,
        Action<string,Action> test,Action<bool,string> check,Action<string> fault)
    {
        var store=reload();
        if(!store.CreateAccount("gmshort100","synthetic-only-password"))throw new InvalidOperationException("Need fresh synthetic GM account.");
        var created=store.CreateCharacter("gmshort100","后台测试",0,0,1)!;
        store.SetLevel(created.AccountId,created.Id,100);
        var gm=new GmApplication(store,new GameServer(cfg,store,log),log,root);
        CharRow Row()=>store.FindCharacter(created.Id)!;
        void Reopen(){store=reload();gm=new GmApplication(store,new GameServer(cfg,store,log),log,root);}
        JsonElement Call(string op,object payload)=>JsonSerializer.SerializeToElement(gm.Dispatch(op,JsonSerializer.SerializeToElement(payload)).GetAwaiter().GetResult(),new JsonSerializerOptions(JsonSerializerDefaults.Web));
        void Rejected(Action action,string name){bool rejected=false;try{action();}catch{rejected=true;}check(rejected,name);}
        void Seed(Action<JsonObject> change) {
            var storage=new MySqlNativeStorage(cfg);
            var world=JsonNode.Parse(storage.CommittedSnapshot)!.AsObject();
            var character=world["Characters"]!.AsArray().Single(x=>x!["Id"]!.GetValue<int>()==created.Id)!;
            var state=JsonNode.Parse(character["StateJson"]!.GetValue<string>())!.AsObject();
            change(state);character["StateJson"]=state.ToJsonString();
            storage.Save(Encoding.UTF8.GetBytes(world.ToJsonString()));Reopen();
        }
        JsonElement Panel()=>Call("gm-panel",new{characterId=created.Id,panel="careers"});
        void Career(JsonElement view,object edit)=>Call("gm-panel-edit",new{characterId=created.Id,panel="careers",token=view.GetProperty("token").GetString(),edit});
        string TaskToken()=>Call("task-list",new{characterId=created.Id}).GetProperty("token").GetString()!;

        test("GM native task ticket catalog has only working 100 rules",()=>{
            var catalog=Call("quest-ticket-list",new{}).EnumerateArray().ToArray();
            check(catalog.Length==CompletionTickets.Active.Count,"all native active tickets are listed");
            check(catalog.Any(x=>x.GetProperty("itemId").GetInt64()==10318999&&x.GetProperty("name").GetString()!.Contains("一次觉醒")),"first awakening name matches its rule");
            Rejected(()=>Call("quest-ticket-send",new{characterId=created.Id,accountId="wrong-owner",itemId=10318999,count=1}),"ticket owner mismatch refused");
            Rejected(()=>Call("quest-ticket-send",new{characterId=created.Id,itemId=1,count=1}),"unlisted ticket refused");
            Rejected(()=>Call("quest-ticket-send",new{characterId=created.Id,itemId=10318999,count=100}),"ticket count is bounded");
        });
        string[] counters=["oculus_daily","oculus_weekly","oculus_reward_weekly","oculus_abyss_reward_daily",
            "fiend_daily","fiend_weekly","exile_daily","exile_weekly","exile_boss_reward_weekly","exile_card_weekly",
            "blackcrow_daily","blackcrow_weekly","blackcrow_reward_weekly","blackcrow_final_daily","blackcrow_daily_522",
            "blackcrow_daily_523","blackcrow_daily_524","blackcrow_daily_525","prey_daily","prey_weekly",
            "cosmofiend_daily","cosmofiend_weekly","sirocco_raid_daily","sirocco_raid_weekly","ozma_daily","ozma_weekly",
            "sirocochallenge_daily","sirocochallenge_weekly"];
        void Used() => Seed(state=>{
            var now=DateTimeOffset.UtcNow;
            state["dungeon_counts_day"]=CharStore.DungeonCountsDay(now);state["dungeon_counts_week"]=CharStore.DungeonCountsWeek(now);
            state["prey_week"]=CharStore.PreyWeek(now);state["sirocco_hard_clear_week"]=CharStore.PreyWeek(now);
            state["sirocochallenge_day"]=CharStore.DungeonCountsDay(now);state["sirocochallenge_week"]=CharStore.DungeonCountsWeek(now);
            foreach(string key in counters)state[key]=1;
            state["dungeon_reward_receipts"]=new JsonObject{["pickup:keep"]=true};
            state["quest_reward_receipts"]=new JsonObject{["6404"]=true};
        });
        test("GM restores all four native raids and special counters in one durable save",()=>{
            Used();
            Call("gm-count-reset",new{characterId=created.Id});
            var state=JsonNode.Parse(reload().FindCharacter(created.Id)!.StateJson)!;
            check(counters.All(key=>state[key]!.GetValue<int>()==0),"all 28 entry and reward counters restored");
            check(state["sirocco_hard_clear_week"]==null,"hard weekly completion mark restored");
            check(state["dungeon_reward_receipts"]!["pickup:keep"]!.GetValue<bool>(),"loot receipt retained");
            check(state["quest_reward_receipts"]!["6404"]!.GetValue<bool>(),"quest reward receipt retained");
        });
        test("GM counter reset refuses retained runs and rolls back MySQL write failure",()=>{
            Used();Seed(state=>state["special_entry_kind"]=1);var busy=Row().StateJson;
            Rejected(()=>Call("gm-count-reset",new{characterId=created.Id}),"retained run reset rejected");
            check(reload().FindCharacter(created.Id)!.StateJson==busy,"busy rejection preserves state");
            Seed(state=>state.Remove("special_entry_kind"));var before=Row().StateJson;
            fault("CREATE TRIGGER gm_shortcut_reject BEFORE UPDATE ON cn100_characters FOR EACH ROW SIGNAL SQLSTATE '45000' SET MESSAGE_TEXT='synthetic GM failure'");
            try{Rejected(()=>Call("gm-count-reset",new{characterId=created.Id}),"database rejection is surfaced");}
            finally{fault("DROP TRIGGER gm_shortcut_reject");}
            check(Row().StateJson==before&&reload().FindCharacter(created.Id)!.StateJson==before,"failed reset changes neither memory nor committed data");
            Call("gm-count-reset",new{characterId=created.Id});
        });
        test("GM career edits enforce level, full conversion, stale view and equipment rules",()=>{
            var initial=Panel();
            Career(initial,new{action="set",job=0,branch=1,stage=1});
            check(CharStore.GetGrowType(Row())==17,"native branch and awakening saved");
            check(CharStore.GetSkills(Row()).Count>0&&CharStore.GetSpSpent(Row())==0,"native career skill plan initialized");
            Rejected(()=>Career(initial,new{action="set",job=0,branch=2,stage=1}),"stale career token refused");
            Rejected(()=>Career(Panel(),new{action="set",job=4,branch=2,stage=2}),"cross-base career requires equipment removal");
            Seed(state=>{state["equipment"]=new JsonArray();state["accepted_quests"]=new JsonArray();});
            Career(Panel(),new{action="set",job=4,branch=2,stage=2});
            check(Row().Job==4&&CharStore.GetGrowType(Row())==34,"base job and two-awakening branch agree after reload");
            check(reload().FindCharacter(created.Id)!.Job==4,"base job durable in MySQL row");
            check(CharStore.GetSkills(Row()).All(x=>ExpertJobs.IsSkill(x.Key)||SkillBranches.Get(4,x.Key,34)!=null),"all stored skills belong to target job");
            var history=Call("gm-history",new{characterId=created.Id}).GetProperty("items")[0].GetProperty("id").GetString();
            Call("gm-undo",new{characterId=created.Id,snapshot=history});
            check(Row().Job==0&&CharStore.GetGrowType(Row())==17,"career history restores prior job and skills");
            store.SetLevel(Row().AccountId,Row().Id,1);Reopen();
            Rejected(()=>Career(Panel(),new{action="set",job=0,branch=1,stage=3}),"underlevel awakening refused");
            store.SetLevel(Row().AccountId,Row().Id,100);Reopen();
        });
        test("GM task search, completion, clear and undo preserve unrelated state",()=>{
            var found=Call("task-list",new{characterId=created.Id,search="希洛克"});
            check(found.GetProperty("total").GetInt32()>0,"Chinese native task search works");
            check(found.GetProperty("rows").EnumerateArray().All(x=>x.GetProperty("name").GetString()!.Contains("希洛克")),"search returns matching display names");
            Seed(state=>{
                state["accepted_quests"]=JsonSerializer.SerializeToNode(new uint[]{3145});
                state["completed_quests"]=JsonSerializer.SerializeToNode(new uint[]{8935,12312});
                state["quest_clear_counts"]=new JsonObject{["3145"]=1};
            });
            var before=Row();string token=TaskToken();
            Rejected(()=>Call("task-edit",new{characterId=created.Id,token,action="reset",confirmName="wrong-name"}),"clear requires exact role name");
            Call("task-edit",new{characterId=created.Id,token,action="reset",confirmName=Row().Name});
            check(CharStore.GetAcceptedQuests(Row()).Count==0,"active list cleared");
            check(CharStore.GetCompletedQuests(Row()).All(QuestCatalog.Shared),"character-local completed marks cleared");
            var after=JsonNode.Parse(Row().StateJson)!;
            check(after["quest_clear_counts"]==null,"objective progress cleared with quest list");
            check(after["quest_reward_receipts"]!["6404"]!.GetValue<bool>(),"paid reward receipt preserved");
            check(CharStore.GetGold(Row())==CharStore.GetGold(before)&&CharStore.GetGrowType(Row())==CharStore.GetGrowType(before),"wallet and profession preserved");
            Rejected(()=>Call("task-edit",new{characterId=created.Id,token,action="complete",ids=new uint[]{8935}}),"stale task token refused");
            var history=Call("gm-history",new{characterId=created.Id}).GetProperty("items")[0].GetProperty("id").GetString();
            Call("gm-undo",new{characterId=created.Id,snapshot=history});
            check(CharStore.GetAcceptedQuests(Row()).SequenceEqual(CharStore.GetAcceptedQuests(before))&&
                CharStore.GetCompletedQuests(Row()).SequenceEqual(CharStore.GetCompletedQuests(before)),"task clear can be undone");
            Call("task-edit",new{characterId=created.Id,token=TaskToken(),action="uncomplete",ids=new uint[]{8935}});
            check(!CharStore.GetCompletedQuests(Row()).Contains(8935u),"specific completion mark removed");
            Call("task-edit",new{characterId=created.Id,token=TaskToken(),action="complete",ids=new uint[]{8935}});
            check(CharStore.GetCompletedQuests(reload().FindCharacter(created.Id)!).Contains(8935u),"specific task completion durable");
        });
        test("GM task chain commits its prerequisites together and rejects an invalid batch",()=>{
            Seed(state=>{state["completed_quests"]=new JsonArray();state["accepted_quests"]=new JsonArray();});
            Call("task-edit",new{characterId=created.Id,token=TaskToken(),action="chain",ids=new uint[]{4873}});
            check(CharStore.GetCompletedQuests(Row()).Contains(3145u)&&CharStore.GetCompletedQuests(Row()).Contains(4873u),"native parent and selected task complete together");
            var before=Row().StateJson;
            Rejected(()=>Call("task-edit",new{characterId=created.Id,token=TaskToken(),action="complete",ids=new uint[]{2903,999}}),"special career task rejects whole batch");
            check(Row().StateJson==before&&reload().FindCharacter(created.Id)!.StateJson==before,"invalid task batch has no partial marks");
        });
    }
}
