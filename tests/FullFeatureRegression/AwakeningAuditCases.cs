using System.Collections.Concurrent;
using System.Reflection;
using System.Text.Json;
using System.Text.Json.Nodes;
using FreshRoot;

internal static class AwakeningAuditCases
{
    internal static void Run(AppConfig cfg,CharStore store,FileLog log,string output,GameServer game,
        ConcurrentDictionary<int,GameSession> online,Action<string,Action> test,Action<bool,string> check,
        Func<GameSession,ushort,byte[],Task> dispatch,
        Func<GameSession,List<(byte Class,ushort Op,byte[] Body)>> frames)
    {
        string suffix=Guid.NewGuid().ToString("N")[..8];var coverage=new List<object>();
        var commit=typeof(CharStore).GetMethod("CommitCharacterState",BindingFlags.Instance|BindingFlags.NonPublic,null,[typeof(CharRow),typeof(string)],null)!;
        CharRow Seed(CharRow row,Action<JsonObject> edit){var root=JsonNode.Parse(row.StateJson)!.AsObject();edit(root);return(CharRow)commit.Invoke(store,[row,root.ToJsonString()])!;}
        GameSession Session(CharRow row)=>new(){Authed=true,Account=row.AccountId,Selected=row,Roster=store.ListCharacters(row.AccountId),Stream=new MemoryStream(),Phase="Town",Town=82,Area=0,GamePort=10019};
        using var resource=typeof(AwakeningProfiles).Assembly.GetManifestResourceStream("FreshRoot.awakening-profiles.json")!;
        var profiles=JsonSerializer.Deserialize<AwakeningProfiles.Profile[]>(resource)!;
        test("all declared awakening stages have valid free skills and native panel limits",()=>{
            foreach(var profile in profiles) {
                byte grow=(byte)(profile.Branch|(profile.Stage<<4));
                var initial=SkillBranches.Initial(grow,100,profile.Job);
                check(initial.Select(row=>row[2]).Distinct().Count()==initial.Length,$"awakening {profile.Job}/{profile.Branch}/{profile.Stage} free skills have unique slots");
                foreach(var floor in profile.Skills) {
                    var def=SkillBranches.Get(profile.Job,floor[0],grow);
                    check(def!=null&&SkillCatalog.Cap(def,100)>=floor[1],$"awakening {profile.Job}/{profile.Branch}/{profile.Stage} declared skill floor fits native cap");
                    check(initial.Any(row=>row[0]==floor[0]&&row[1]>=floor[1]),$"awakening {profile.Job}/{profile.Branch}/{profile.Stage} required free skill actually granted");
                }
            }
        });
        test("every native third-awakening career completes Roy dialogue chain with one scroll",()=>{
            foreach(var profile in profiles.Where(row=>row.Stage==3)) {
                int job=profile.Job,branch=profile.Branch;string account="aw"+job.ToString("X")+branch+suffix;
                store.CreateAccount(account,"synthetic-awakening-only");var row=store.CreateCharacter(account,"觉"+job.ToString("X")+branch+suffix,job,0,(byte)branch)!;
                row=store.SetLevel(account,row.Id,100)!;
                row=Seed(row,root=>{root["grow_type"]=branch|32;root["completed_quests"]=new JsonArray(6413);});
                row=store.AddInventoryItem(account,row.Id,CharStore.EnlightenmentItem,1).Row!;
                var session=Session(row);online.TryAdd(row.Id,session);
                for(ushort quest=6420;quest<=6423;quest++) {
                    session.Selected=Seed(session.Selected!,root=>root["accepted_quests"]=new JsonArray(quest));
                    session.AcceptedQuests.Clear();session.AcceptedQuests.Add(quest);
                    if(quest==6422)session.Selected=store.MarkAwakeningTrialComplete(session.Selected!)!;
                    var dialogue=new byte[6];dialogue[0]=33;BitConverter.GetBytes(quest).CopyTo(dialogue,2);
                    ((MemoryStream)session.Stream!).SetLength(0);dispatch(session,33,dialogue).GetAwaiter().GetResult();
                    check(frames(session).Any(frame=>frame.Class==1&&frame.Op==33&&frame.Body[0]==1),$"career {job}/{branch} quest {quest} native Roy dialogue");
                    var finish=new byte[10];finish[0]=34;BitConverter.GetBytes(quest).CopyTo(finish,2);BitConverter.GetBytes(ushort.MaxValue).CopyTo(finish,4);BitConverter.GetBytes(ushort.MaxValue).CopyTo(finish,8);
                    dispatch(session,34,finish).GetAwaiter().GetResult();
                    check(frames(session).Last(frame=>frame.Class==1&&frame.Op==34).Body[0]==1&&CharStore.GetCompletedQuests(session.Selected!).Contains(quest),$"career {job}/{branch} quest {quest} native hand-in");
                }
                check(CharStore.GetGrowType(session.Selected!)==(byte)(branch|48)&&CharStore.GetInventory(session.Selected!).All(item=>item.ItemId!=CharStore.EnlightenmentItem),$"career {job}/{branch} one scroll consumed and third awakening persisted");
                foreach(var skill in profile.Skills)check(CharStore.GetSkills(session.Selected!).GetValueOrDefault(skill[0]).Level>=skill[1],$"career {job}/{branch} final third-awakening skill grant");
                check(new CharStore(cfg,log,output).FindCharacter(row.Id)!.StateJson==session.Selected!.StateJson,$"career {job}/{branch} full dialogue reward state survives MySQL reopen");
                coverage.Add(new{job,branch,stage=3,steps=4,scrollsConsumed=1});online.TryRemove(row.Id,out _);
            }
            File.WriteAllText(Path.Combine(output,"awakening-career-coverage.json"),JsonSerializer.Serialize(new{profiles=profiles.Length,thirdCareerCount=coverage.Count,coverage},new JsonSerializerOptions{WriteIndented=true}));
        });
        test("replaced connection cannot select a native career branch",()=>{
            string account="awold"+suffix;store.CreateAccount(account,"synthetic-old-branch");var row=store.CreateCharacter(account,"旧职"+suffix,0,0,0)!;
            var current=Session(row);var stale=Session(row);online.TryAdd(row.Id,current);var body=new byte[14];body[13]=1;
            dispatch(stale,1880,body).GetAwaiter().GetResult();check(CharStore.GetGrowType(store.FindCharacter(row.Id)!)==0,"stale game cannot switch the live role's native branch");online.TryRemove(row.Id,out _);
        });
    }
}
