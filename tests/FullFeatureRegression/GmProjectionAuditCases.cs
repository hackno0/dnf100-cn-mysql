using System.Text.Json;
using FreshRoot;

internal static class GmProjectionAuditCases
{
    internal static void Run(AppConfig cfg,CharStore store,FileLog log,string output,GameServer game,
        Action<string,Action> test,Action<bool,string> check)
    {
        string suffix=Guid.NewGuid().ToString("N")[..8],account="gmview"+suffix;
        store.CreateAccount(account,"synthetic-gm-projection-only");var row=store.CreateCharacter(account,"职"+suffix,0,0,1)!;
        row=store.SetLevel(account,row.Id,100)!;var gm=new GmApplication(store,game,log,output);
        static JsonElement Call(GmApplication app,string op,object payload)=>JsonSerializer.SerializeToElement(
            app.Dispatch(op,JsonSerializer.SerializeToElement(payload)).GetAwaiter().GetResult(),new JsonSerializerOptions(JsonSerializerDefaults.Web));
        JsonElement Summary(GmApplication app)=>Call(app,"characters",new{}).EnumerateArray().Single(entry=>entry.GetProperty("characterId").GetInt32()==row.Id);
        test("GM character selection describes the actual persisted original profession",()=>{
            var selected=Summary(gm);var detail=Call(gm,"gm-panel",new{characterId=row.Id,panel="careers"}).GetProperty("data");
            check(selected.GetProperty("growType").GetInt32()==1,"native sword soul is listed as branch one rather than an unadvanced base profession");
            check(selected.GetProperty("growType").GetInt32()==detail.GetProperty("grow").GetInt32()&&selected.GetProperty("job").GetInt32()==detail.GetProperty("job").GetInt32(),
                "the real character list and native career panel describe the same profession");
            check(selected.GetProperty("name").GetString()==row.Name&&selected.GetProperty("level").GetInt32()==100,
                "role selection keeps the actual name and level with its profession");
        });
        test("GM awakening and stale edits preserve the current selection summary across MySQL reopen",()=>{
            var panel=Call(gm,"gm-panel",new{characterId=row.Id,panel="careers"});
            var edit=new{characterId=row.Id,panel="careers",token=panel.GetProperty("token").GetString(),edit=new{action="set",job=0,branch=1,stage=2}};
            Call(gm,"gm-panel-edit",edit);var saved=store.FindCharacter(row.Id)!;
            check(CharStore.GetGrowType(saved)==33&&Summary(gm).GetProperty("growType").GetInt32()==33,
                "a real second-awakening GM edit updates the selected profession summary immediately");
            var reopened=new CharStore(cfg,log,output);var after=new GmApplication(reopened,new GameServer(cfg,reopened,log),log,output);
            check(Summary(after).GetProperty("growType").GetInt32()==33&&reopened.FindCharacter(row.Id)!.StateJson==saved.StateJson,
                "actual MySQL reopening retains the awakening and its selection summary");
            bool rejected=false;try{Call(gm,"gm-panel-edit",edit);}catch(InvalidDataException){rejected=true;}
            check(rejected&&store.FindCharacter(row.Id)!.StateJson==saved.StateJson&&Summary(gm).GetProperty("growType").GetInt32()==33,
                "the earlier career confirmation cannot revert a later profession summary");
        });
    }
}
