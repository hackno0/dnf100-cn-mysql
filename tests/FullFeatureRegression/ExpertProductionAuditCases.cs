using System.Collections.Concurrent;
using System.Diagnostics;
using System.Reflection;
using System.Text.Json;
using System.Text.Json.Nodes;
using FreshRoot;
using MySqlConnector;

internal static class ExpertProductionAuditCases
{
    internal static void Run(AppConfig cfg,CharStore store,FileLog log,string output,GameServer game,
        ConcurrentDictionary<int,GameSession> online,Action<string,Action> test,Action<bool,string> check,
        Func<GameSession,ushort,byte[],Task> dispatch,Func<GameSession,List<(byte Class,ushort Op,byte[] Body)>> frames)
    {
        string suffix=Guid.NewGuid().ToString("N")[..8];var roles=new Dictionary<int,GameSession>();var coverage=new List<object>();
        var commit=typeof(CharStore).GetMethod("CommitCharacterState",BindingFlags.NonPublic|BindingFlags.Instance,null,[typeof(CharRow),typeof(string)],null)!;
        var formulas=new[]{"Recipes","DragonBeads"}.SelectMany(name=>(Dictionary<int,ExpertJobs.Formula>)typeof(ExpertJobs).GetField(name,BindingFlags.NonPublic|BindingFlags.Static)!.GetValue(null)!).OrderBy(p=>p.Key).ToArray();
        void Seed(GameSession s,Action<JsonObject> edit){var r=JsonNode.Parse(s.Selected!.StateJson)!.AsObject();edit(r);s.Selected=(CharRow)commit.Invoke(store,[s.Selected,r.ToJsonString()])!;}
        void Send(GameSession s,ushort op,byte[] body){((MemoryStream)s.Stream!).SetLength(0);dispatch(s,op,body).GetAwaiter().GetResult();}
        bool Ack(GameSession s,ushort op)=>frames(s).Last(f=>f.Class==1&&f.Op==op).Body[0]==1;
        int Add(GameSession s,long item,int count=1){var a=store.AddInventoryItem(s.Account!,s.Selected!.Id,item,count);s.Selected=a.Row??throw new InvalidOperationException("Unable to prepare original recipe input "+item);return a.Slot;}
        long Held(GameSession s,long item)=>CharStore.GetInventory(s.Selected!).Where(i=>i.ItemId==item).Sum(i=>i.Count);
        GameSession Role(int job)
        {
            if(roles.TryGetValue(job,out var s))return s;
            string account="prod"+job+suffix;store.CreateAccount(account,"synthetic-production-only");var row=store.CreateCharacter(account,"制"+job+suffix,0,0,0)!;row=store.SetLevel(account,row.Id,100)!;
            s=new GameSession{Authed=true,Account=account,Selected=row,Stream=new MemoryStream(),Phase="Town",Town=40,Area=0,GamePort=10019};roles[job]=s;online.TryAdd(row.Id,s);Add(s,3037,100);
            ushort quest=(ushort)ExpertJobs.Paths.Single(p=>p.Id==job).Quests[0];
            var accept=new byte[4];accept[0]=31;BitConverter.GetBytes(quest).CopyTo(accept,2);Send(s,31,accept);
            var finish=new byte[6];finish[0]=34;BitConverter.GetBytes(quest).CopyTo(finish,2);BitConverter.GetBytes(ushort.MaxValue).CopyTo(finish,4);Send(s,34,finish);
            check(Ack(s,34)&&ExpertJobs.Current(s.Selected!)==job,"production role enrolls through its real original profession quest "+quest);
            Seed(s,r=>{r["expert_job"]!["level"]=11;r["expert_job"]!["exp"]=1195;if(job==1)r["expert_job"]!["machine_level"]=11;});return s;
        }
        void Clean(GameSession s)=>Seed(s,r=>{
            r["inventory"]=new JsonArray();r["gold"]=10000000;
            foreach(string k in new[]{"equipment_craft","durability","unsealed","inventory_locks","sort_lock"})r.Remove(k);
        });
        static byte[] Use(int slot,int item){var b=new byte[15];BitConverter.GetBytes((ushort)slot).CopyTo(b,0);BitConverter.GetBytes((uint)item).CopyTo(b,7);return b;}
        static byte[] Produce(int recipe,int count=3,ushort catalyst=ushort.MaxValue)=>[..BitConverter.GetBytes(recipe),..BitConverter.GetBytes((ushort)count),..BitConverter.GetBytes(catalyst)];
        void Inputs(GameSession s,ExpertJobs.Formula rule,int count=3)
        {
            for(int n=0;n<rule.Inputs.Length;n+=2)if(rule.Inputs[n]>0)Add(s,rule.Inputs[n],rule.Inputs[n+1]*count);
        }
        void Unchanged(GameSession s,ushort op,byte[] body,string label)
        {
            var before=s.Selected!;Send(s,op,body);check(!Ack(s,op)&&s.Selected!.StateJson==before.StateJson&&store.FindCharacter(before.Id)!.StateJson==before.StateJson,label);
        }
        void Fault(string sql)
        {
            string db=new MySqlConnectionStringBuilder(MySqlNativeStorage.Connection(cfg)).Database;
            var info=new ProcessStartInfo("docker"){UseShellExecute=false,CreateNoWindow=true,RedirectStandardInput=true,RedirectStandardOutput=true,RedirectStandardError=true};
            foreach(string part in new[]{"exec","-i","dnf100-stage1-mysql","sh","-c","MYSQL_PWD=\"$MYSQL_ROOT_PASSWORD\" exec mysql -uroot "+db})info.ArgumentList.Add(part);
            using var p=Process.Start(info)!;p.StandardInput.WriteLine(sql);p.StandardInput.Close();p.StandardOutput.ReadToEnd();p.StandardError.ReadToEnd();
            if(!p.WaitForExit(20000)||p.ExitCode!=0)throw new InvalidOperationException("Owned production fault setup failed");
        }
        try
        {
            test("every declared original profession formula can learn and craft its real batch through C44 and C238",()=>{
                foreach(var (recipe,rule) in formulas)
                {
                    var s=Role(rule.Job);Clean(s);bool learned=ExpertJobs.State(s.Selected)!["recipes"]!.AsArray().Any(v=>v!.GetValue<int>()==recipe);
                    if(!learned)
                    {
                        int source=Add(s,recipe);Send(s,44,Use(source,recipe));
                        check(Ack(s,44)&&Held(s,recipe)==0&&ExpertJobs.State(s.Selected)!["recipes"]!.AsArray().Any(v=>v!.GetValue<int>()==recipe),$"original recipe {recipe} consumes its real scroll and becomes learned");
                    }
                    Inputs(s,rule);int gold=CharStore.GetGold(s.Selected!);Send(s,238,Produce(recipe));
                    byte[] reply=frames(s).Last(f=>f.Class==1&&f.Op==238).Body;
                    check(reply.Length==19&&reply[0]==1&&reply[1]==1&&BitConverter.ToUInt32(reply,2)==rule.Product&&BitConverter.ToUInt32(reply,6)==3*rule.Count&&
                        BitConverter.ToUInt32(reply,10)==3&&BitConverter.ToUInt32(reply,14)==0,$"original recipe {recipe} publishes exactly three successful crafts and its actual item count");
                    check(CharStore.GetInventory(s.Selected!).Sum(i=>i.Count)==3L*rule.Count&&Held(s,rule.Product)==3L*rule.Count&&
                        CharStore.GetGold(s.Selected!)==gold-Enumerable.Range(0,rule.Inputs.Length/2).Where(n=>rule.Inputs[n*2]==0).Sum(n=>rule.Inputs[n*2+1])*3,
                        $"original recipe {recipe} consumes only its original material costs and grants all products");
                    check(new CharStore(cfg,log,output).FindCharacter(s.Selected!.Id)!.StateJson==s.Selected.StateJson,$"original recipe {recipe} complete production survives MySQL reopening");
                    Unchanged(s,238,Produce(recipe),$"original recipe {recipe} cannot produce another batch from consumed materials");
                    coverage.Add(new{recipe,job=rule.Job,rank=rule.Rank,product=rule.Product,quantity=3*rule.Count,learnedBefore=learned});
                }
                File.WriteAllText(Path.Combine(output,"original-production-coverage.json"),JsonSerializer.Serialize(coverage,new JsonSerializerOptions{WriteIndented=true}));
            });
            test("native production retains locked materials quantity catalyst and learning restrictions",()=>{
                var s=Role(2);Clean(s);const int recipe=2600149;ExpertJobs.FormulaFor(recipe,out var rule);Inputs(s,rule);
                int slot=CharStore.GetInventory(s.Selected!).First().Slot;Seed(s,r=>r["inventory_locks"]=new JsonObject{[slot.ToString()]=true});Unchanged(s,238,Produce(recipe),"a locked actual input prevents the whole batch");
                Seed(s,r=>r.Remove("inventory_locks"));Unchanged(s,238,Produce(recipe,0),"zero batch cannot consume or grant anything");Unchanged(s,238,Produce(recipe,3,0),"unsupported catalyst cannot silently act as a normal batch");
                int source=Add(s,2600141);Unchanged(s,44,Use(source,2600141),"an alchemist cannot learn the other profession's scroll");
                Seed(s,r=>r["expert_job"]!["level"]=1);int higher=Add(s,2600140);Unchanged(s,44,Use(higher,2600140),"a low-rank alchemist keeps a higher-rank recipe scroll");
            });
            test("learning and production failures preserve the exact original sources for a recovered native retry",()=>{
                var s=Role(2);Clean(s);Seed(s,r=>r["expert_job"]!["recipes"]=new JsonArray(2600149));const int recipe=2600150;int source=Add(s,recipe);
                Fault("CREATE TRIGGER audit_recipe_reject BEFORE UPDATE ON cn100_world FOR EACH ROW SIGNAL SQLSTATE '45000' SET MESSAGE_TEXT='synthetic recipe failure';");
                try{Unchanged(s,44,Use(source,recipe),"SQL failure cannot consume an unlearned scroll");}
                finally{Fault("DROP TRIGGER IF EXISTS audit_recipe_reject;");}
                Send(s,44,Use(source,recipe));check(Ack(s,44)&&Held(s,recipe)==0,"the same scroll learns once after MySQL recovery");ExpertJobs.FormulaFor(recipe,out var rule);Inputs(s,rule);var before=s.Selected!;
                Fault("CREATE TRIGGER audit_produce_reject BEFORE UPDATE ON cn100_world FOR EACH ROW SIGNAL SQLSTATE '45000' SET MESSAGE_TEXT='synthetic production failure';");
                try{Unchanged(s,238,Produce(recipe),"SQL failure cannot consume input costs or grant a product");}
                finally{Fault("DROP TRIGGER IF EXISTS audit_produce_reject;");}
                check(new CharStore(cfg,log,output).FindCharacter(before.Id)!.StateJson==before.StateJson,"a fresh reader sees no partial production after failure");
                Send(s,238,Produce(recipe));check(Ack(s,238)&&Held(s,rule.Product)==3*rule.Count,"the unchanged real batch completes after MySQL recovery");
            });
            test("concurrent recipe learning and production keep one source snapshot as one durable operation",()=>{
                var s=Role(2);Clean(s);Seed(s,r=>{r["expert_job"]!["level"]=11;r["expert_job"]!["recipes"]=new JsonArray(2600149);});
                const int recipe=2600152;int slot=Add(s,recipe);var before=s.Selected!;
                var learns=Enumerable.Range(0,2).Select(n=>Task.Run(()=>store.LearnRecipe(before,(ushort)slot,recipe))).ToArray();Task.WaitAll(learns);
                check(learns.Count(t=>t.Result!=null)==1,"one physical scroll accepts one concurrent learning plan");s.Selected=store.FindCharacter(before.Id)!;
                check(Held(s,recipe)==0&&ExpertJobs.State(s.Selected)!["recipes"]!.AsArray().Count(v=>v!.GetValue<int>()==recipe)==1,"concurrent learning removes one scroll and grants one recipe");
                ExpertJobs.FormulaFor(recipe,out var rule);Inputs(s,rule,6);before=s.Selected!;
                var batches=Enumerable.Range(0,2).Select(n=>Task.Run(()=>store.ProduceExpertItem(before,recipe,3,ushort.MaxValue))).ToArray();Task.WaitAll(batches);
                check(batches.Count(t=>t.Result!=null)==1,"one original source snapshot accepts exactly one production plan");s.Selected=store.FindCharacter(before.Id)!;
                check(Held(s,rule.Product)==3*rule.Count&&Enumerable.Range(0,rule.Inputs.Length/2).All(n=>rule.Inputs[n*2]==0||Held(s,rule.Inputs[n*2])==3*rule.Inputs[n*2+1]),
                    "concurrent production preserves the unspent second batch of original materials");
                check(new CharStore(cfg,log,output).FindCharacter(before.Id)!.StateJson==s.Selected.StateJson,"a reopened reader sees the single learned recipe and production result");
            });
        }
        finally{foreach(var s in roles.Values)online.TryRemove(s.Selected!.Id,out _);}
    }
}
