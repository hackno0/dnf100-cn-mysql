using System.Collections.Concurrent;
using System.Diagnostics;
using System.Reflection;
using System.Text.Json;
using System.Text.Json.Nodes;
using FreshRoot;
using MySqlConnector;

internal static class FirstAwakeningStoryAuditCases
{
    internal static void Run(AppConfig cfg,CharStore store,FileLog log,string output,GameServer game,
        ConcurrentDictionary<int,GameSession> online,Action<string,Action> test,Action<bool,string> check,
        Func<GameSession,ushort,byte[],Task> dispatch,Func<GameSession,List<(byte Class,ushort Op,byte[] Body)>> frames)
    {
        using var raw=typeof(AwakeningProfiles).Assembly.GetManifestResourceStream("FreshRoot.awakening-profiles.json")!;var allProfiles=JsonSerializer.Deserialize<AwakeningProfiles.Profile[]>(raw)!;
        var profiles=allProfiles.Where(p=>p.Stage==1&&p.Job is not (9 or 10)&&p.Routes is {Length:>0}).ToArray();
        string suffix=Guid.NewGuid().ToString("N")[..7];int number=0;var created=new List<GameSession>();var observations=new List<object>();
        var commit=typeof(CharStore).GetMethod("CommitCharacterState",BindingFlags.NonPublic|BindingFlags.Instance,null,[typeof(CharRow),typeof(string)],null)!;
        GameSession Role(AwakeningProfiles.Profile p)
        {
            string tag=(number++).ToString("X"),account="firststory"+tag+suffix;store.CreateAccount(account,"synthetic-native-first-story");var row=store.CreateCharacter(account,"一"+tag+suffix,p.Job,0,(byte)p.Branch)!;row=store.SetLevel(account,row.Id,50)!;
            var root=JsonNode.Parse(row.StateJson)!.AsObject();root["completed_quests"]=p.Job is 9 or 10?new JsonArray(3427):new JsonArray(3332,3356);root["accepted_quests"]=new JsonArray();row=(CharRow)commit.Invoke(store,[row,root.ToJsonString()])!;
            var s=new GameSession{Authed=true,Account=account,Selected=row,Stream=new MemoryStream(),Phase="Town",Town=39,Area=5,GamePort=10019};online.TryAdd(row.Id,s);created.Add(s);return s;
        }
        void Send(GameSession s,ushort op,byte[] body){((MemoryStream)s.Stream!).SetLength(0);dispatch(s,op,body).GetAwaiter().GetResult();}
        void Quest(GameSession s,ushort op,uint id){var b=new byte[op==31?4:6];b[0]=(byte)op;BitConverter.GetBytes((ushort)id).CopyTo(b,2);if(op==34)BitConverter.GetBytes(ushort.MaxValue).CopyTo(b,4);Send(s,op,b);}
        bool Ack(GameSession s,ushort op)=>frames(s).Last(f=>f.Class==1&&f.Op==op).Body[0]==1;
        void Fault(string sql){string db=new MySqlConnectionStringBuilder(MySqlNativeStorage.Connection(cfg)).Database;var p=new ProcessStartInfo("docker"){UseShellExecute=false,CreateNoWindow=true,RedirectStandardInput=true,RedirectStandardOutput=true,RedirectStandardError=true};
            foreach(string a in new[]{"exec","-i","dnf100-stage1-mysql","sh","-c","MYSQL_PWD=\"$MYSQL_ROOT_PASSWORD\" exec mysql -uroot "+db})p.ArgumentList.Add(a);
            using var child=Process.Start(p)!;child.StandardInput.WriteLine(sql);child.StandardInput.Close();child.StandardOutput.ReadToEnd();child.StandardError.ReadToEnd();if(!child.WaitForExit(20000)||child.ExitCode!=0)throw new InvalidOperationException("Owned first-awakening story fault setup failed");}
        void Complete(AwakeningProfiles.Profile p,bool fault=false)
        {
            var s=Role(p);uint quest=p.Routes.Where(r=>r.Length==1).Select(r=>r[0]).First(q=>QuestCatalog.CharacterEligible(s.Selected!,q)&&QuestCatalog.CanAccept(s.Selected!,q,store.ActivitySwitches));
            Quest(s,31,quest);check(Ack(s,31)&&CharStore.GetAcceptedQuests(s.Selected!).Contains(quest),$"first career {p.Job}/{p.Branch} actually accepts its own original story variant {quest}");
            var before=s.Selected!;Quest(s,34,quest);check(!Ack(s,34)&&s.Selected!.StateJson==before.StateJson,$"first story {quest} cannot hand in before its actual original room objective");
            var select=new byte[25];BitConverter.GetBytes(7123u).CopyTo(select,0);Send(s,16,select);check(Ack(s,16)&&s.Phase=="DungeonSelect"&&s.ActiveDungeonRoute?.Quest==quest,$"first story {quest} selects its matching original variant rather than another career's maze");Send(s,37,[]);
            var run=StoryBattleAudit.Traverse(game,s,dispatch,true);check(run.State is "completed" or "objective"&&s.Phase=="Town"&&CharStore.QuestRemaining(s.Selected!,quest)==0,$"first story {quest} completes its actual original doors layers and enemy objective");
            if(fault)
            {
                before=s.Selected!;Fault("CREATE TRIGGER audit_first_story_reject BEFORE UPDATE ON cn100_world FOR EACH ROW SIGNAL SQLSTATE '45000' SET MESSAGE_TEXT='synthetic first awakening story failure';");
                try{Quest(s,34,quest);check(!Ack(s,34)&&s.Selected!.StateJson==before.StateJson&&new CharStore(cfg,log,output).FindCharacter(before.Id)!.StateJson==before.StateJson,"last-ledger first-awakening rejection retains the actual completed scene and original unawakened skills");}
                finally{Fault("DROP TRIGGER IF EXISTS audit_first_story_reject;");}
            }
            Quest(s,34,quest);check(Ack(s,34)&&CharStore.GetCompletedQuests(s.Selected!).Contains(quest)&&CharStore.GetGrowType(s.Selected!)==(p.Branch|16),$"first story {quest} actually grants the matching first awakening");
            check(p.Skills.All(skill=>CharStore.GetSkills(s.Selected!).GetValueOrDefault(skill[0]).Level>=skill[1]),$"first story {quest} actually grants its original free awakening skills");
            string paid=s.Selected!.StateJson;Quest(s,34,quest);check(!Ack(s,34)&&store.FindCharacter(s.Selected!.Id)!.StateJson==paid&&new CharStore(cfg,log,output).FindCharacter(s.Selected.Id)!.StateJson==paid,$"first story {quest} cannot repeat its stage or reward and persists across reopening");
            observations.Add(new{p.Job,p.Branch,quest,fault,run.Rooms,run.Kills});File.WriteAllText(Path.Combine(output,"first-awakening-story-coverage.json"),JsonSerializer.Serialize(observations,new JsonSerializerOptions{WriteIndented=true}));online.TryRemove(s.Selected.Id,out _);
        }
        try
        {
            test("every ordinary original first-awakening career completes its own actual Northmyre story variant",()=>{check(profiles.Length==61,"sixty-one ordinary first-awakening careers declare the Northmyre maze; the two independent jobs use their own NPC realization routes");foreach(var p in profiles)Complete(p);});
            test("a real completed first-awakening story retries its original hand-in after SQL recovery",()=>Complete(profiles[0],true));
            test("both independent native jobs apply their original realization NPC quest and skills in a synthetic town context",()=>{
                foreach(var p in allProfiles.Where(p=>p.Stage==1&&p.Job is 9 or 10&&p.Routes is {Length:>0}))
                {
                    var s=Role(p);uint quest=p.Routes.SelectMany(r=>r).First(q=>QuestCatalog.CanAccept(s.Selected!,q,store.ActivitySwitches));
                    Quest(s,31,quest);check(Ack(s,31)&&CharStore.GetAcceptedQuests(s.Selected!).Contains(quest),$"independent native job {p.Job} actually accepts its own realization {quest}");
                    // The supplied QST explicitly names NPC127. Its town
                    // placement is absent from the favor-location catalog;
                    // do not promote this store/dispatch test to map proof.
                    check(NpcQuests.Destination(quest)==127,$"independent native realization {quest} retains its original QST destination127");s.Town=12;s.Area=0;
                    Quest(s,33,quest);check(Ack(s,33)&&CharStore.QuestRemaining(s.Selected!,quest)==0,$"independent native realization {quest} records its actual original dialogue command in the synthetic context");
                    Quest(s,34,quest);check(Ack(s,34)&&CharStore.GetGrowType(s.Selected!)==16&&p.Skills.All(skill=>CharStore.GetSkills(s.Selected!).GetValueOrDefault(skill[0]).Level>=skill[1]),$"independent native job {p.Job} actually awakens on its own zero-branch route and receives original skills");
                    string paid=s.Selected!.StateJson;Quest(s,34,quest);check(!Ack(s,34)&&store.FindCharacter(s.Selected.Id)!.StateJson==paid&&new CharStore(cfg,log,output).FindCharacter(s.Selected.Id)!.StateJson==paid,$"independent native realization {quest} repeats safely and retains its exact persisted stage");
                    observations.Add(new{p.Job,p.Branch,quest,npc=NpcQuests.Destination(quest),s.Town,s.Area,originalMapPlacementVerified=false});online.TryRemove(s.Selected.Id,out _);
                }
                File.WriteAllText(Path.Combine(output,"first-awakening-story-coverage.json"),JsonSerializer.Serialize(observations,new JsonSerializerOptions{WriteIndented=true}));
            });
        }
        finally{foreach(var s in created)online.TryRemove(s.Selected!.Id,out _);}
    }
}
