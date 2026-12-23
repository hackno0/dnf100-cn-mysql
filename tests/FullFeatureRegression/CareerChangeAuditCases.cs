using System.Collections.Concurrent;
using System.Diagnostics;
using System.Reflection;
using System.Text.Json;
using System.Text.Json.Nodes;
using FreshRoot;
using MySqlConnector;

internal static class CareerChangeAuditCases
{
    internal static void Run(AppConfig cfg,CharStore store,FileLog log,string output,GameServer game,
        ConcurrentDictionary<int,GameSession> online,Action<string,Action> test,Action<bool,string> check,
        Func<GameSession,ushort,byte[],Task> dispatch,Func<GameSession,List<(byte Class,ushort Op,byte[] Body)>> frames)
    {
        string suffix=Guid.NewGuid().ToString("N")[..7];int serial=0;var created=new List<GameSession>();var coverage=new List<object>();
        var commit=typeof(CharStore).GetMethod("CommitCharacterState",BindingFlags.NonPublic|BindingFlags.Instance,null,[typeof(CharRow),typeof(string)],null)!;
        void Seed(GameSession s,Action<JsonObject> edit){var r=JsonNode.Parse(s.Selected!.StateJson)!.AsObject();edit(r);s.Selected=(CharRow)commit.Invoke(store,[s.Selected,r.ToJsonString()])!;}
        GameSession Role(int job=0,int branch=1,int stage=0,int level=69)
        {
            string tag=(serial++).ToString("X"),account="career"+tag+suffix;store.CreateAccount(account,"synthetic-career-only");
            var row=store.CreateCharacter(account,"职"+tag+suffix,job,0,(byte)branch)!;row=store.SetLevel(account,row.Id,level)!;row=store.SetGold(account,row.Id,10000000)!;
            var s=new GameSession{Authed=true,Account=account,Selected=row,Stream=new MemoryStream(),Phase="Town",Town=40,Area=0,GamePort=10019};created.Add(s);online.TryAdd(row.Id,s);
            byte grow=(byte)(branch|(stage<<4));Seed(s,r=>{r["grow_type"]=grow;r["equipment"]=new JsonArray();r["skills"]=JsonSerializer.SerializeToNode(SkillBranches.Initial(grow,level,job));});return s;
        }
        void Send(GameSession s,ushort op,byte[] body){((MemoryStream)s.Stream!).SetLength(0);dispatch(s,op,body).GetAwaiter().GetResult();}
        static byte[] Change(int branch){var b=new byte[15];b[13]=(byte)branch;b[14]=1;return b;}
        byte[] Reply(GameSession s)=>frames(s).Last(f=>f.Class==1&&f.Op==777).Body;
        int Changes(GameSession s)=>JsonNode.Parse(s.Selected!.StateJson)?["low_level_career_changes"]?.GetValue<int>()??0;
        void Reject(GameSession s,byte[] body,string label){var old=s.Selected!;Send(s,777,body);check(Reply(s)[0]==0&&s.Selected!.StateJson==old.StateJson&&store.FindCharacter(old.Id)!.StateJson==old.StateJson,label);}
        int Candidate(CharRow row)
        {
            var skills=CharStore.GetSkills(row);byte grow=CharStore.GetGrowType(row);
            return Enumerable.Range(1,2000).FirstOrDefault(id=>{
                var def=SkillBranches.Get(row.Job,id,grow);
                if(def==null||def.UsesTp||SkillCatalog.Cap(def,row.Level)<=skills.GetValueOrDefault(id).Level||
                    id==FixedSkillLevels.BasicAttack||id==FixedSkillLevels.Awakening(row.Job,grow)||ExpertJobs.IsSkill(id))return false;
                for(int n=0;n+1<def.Prereq.Length;n+=2)if(skills.GetValueOrDefault(def.Prereq[n]).Level<def.Prereq[n+1])return false;
                return true;
            });
        }
        void Learn(GameSession s,int id){var b=new byte[7];b[1]=1;BitConverter.GetBytes((ushort)id).CopyTo(b,2);b[5]=1;Send(s,29,b);}
        void Fault(string sql)
        {
            string database=new MySqlConnectionStringBuilder(MySqlNativeStorage.Connection(cfg)).Database;
            var info=new ProcessStartInfo("docker"){UseShellExecute=false,CreateNoWindow=true,RedirectStandardInput=true,RedirectStandardOutput=true,RedirectStandardError=true};
            foreach(string part in new[]{"exec","-i","dnf100-stage1-mysql","sh","-c","MYSQL_PWD=\"$MYSQL_ROOT_PASSWORD\" exec mysql -uroot "+database})info.ArgumentList.Add(part);
            using var p=Process.Start(info)!;p.StandardInput.WriteLine(sql);p.StandardInput.Close();p.StandardOutput.ReadToEnd();p.StandardError.ReadToEnd();
            if(!p.WaitForExit(20000)||p.ExitCode!=0)throw new InvalidOperationException("Owned career fault setup failed");
        }
        try
        {
            test("every eligible native career can change and reset purchased SP before and after first awakening",()=>{
                for(int job=0;job<16;job++)
                {
                    if(job is 9 or 10)continue;
                    int[] branches=Enumerable.Range(1,5).Where(b=>SkillBranches.HasBranch(job,b)).ToArray();
                    for(int n=0;n<branches.Length;n++)foreach(int stage in new[]{0,1})
                    {
                        int source=branches[n],target=branches[(n+1)%branches.Length];
                        if(stage==1&&(AwakeningProfiles.Get(job,source,1)==null||AwakeningProfiles.Get(job,target,1)==null))continue;
                        var s=Role(job,source,stage);int skill=Candidate(s.Selected!);check(skill>0,$"native career {job}/{source}/{stage} has a real trainable rank");
                        Learn(s,skill);check(CharStore.GetSpSpent(s.Selected!)>0,$"native career {job}/{source}/{stage} actually buys skill points first");
                        int gold=CharStore.GetGold(s.Selected!);Send(s,777,Change(target));byte[] ack=Reply(s);byte grow=(byte)(target|(stage<<4));
                        check(ack.SequenceEqual(new byte[]{1,0,0,0,0,1})&&CharStore.GetGrowType(s.Selected!)==grow,$"native career {job}/{source}/{stage} changes and closes its original confirmation");
                        var expected=SkillBranches.Initial(grow,s.Selected!.Level,job).ToDictionary(v=>v[0],v=>v[1]);var actual=CharStore.GetSkills(s.Selected!);
                        check(actual.Count==expected.Count&&actual.All(k=>expected.GetValueOrDefault(k.Key,-1)==k.Value.Level)&&
                            actual.Values.Select(v=>v.Slot).Distinct().Count()==actual.Count&&CharStore.GetSpSpent(s.Selected)==0,
                            $"native career {job}/{source}/{stage} has exactly the new free floors and no retained purchased SP");
                        check(Changes(s)==1&&CharStore.GetGold(s.Selected)==gold&&new CharStore(cfg,log,output).FindCharacter(s.Selected.Id)!.StateJson==s.Selected.StateJson,
                            $"native career {job}/{source}/{stage} first change is free and durable with awakening retained");
                        coverage.Add(new{job,source,target,stage,skill});online.TryRemove(s.Selected.Id,out _);
                    }
                }
                File.WriteAllText(Path.Combine(output,"native-career-change-coverage.json"),JsonSerializer.Serialize(coverage,new JsonSerializerOptions{WriteIndented=true}));
            });
            test("the original career fee sequence and its capped final price are charged once per actual change",()=>{
                var s=Role(level:17);int[] prices=[0,100113,133484,177979,237305,316406,421875,562500,750000,1000000,1000000];int gold=CharStore.GetGold(s.Selected!);
                for(int n=0;n<prices.Length;n++)
                {
                    Send(s,777,Change(n%2==0?2:1));gold-=prices[n];check(Reply(s)[0]==1&&Changes(s)==n+1&&CharStore.GetGold(s.Selected!)==gold,$"actual native career change {n+1} charges its original price");
                }
                check(new CharStore(cfg,log,output).FindCharacter(s.Selected!.Id)!.StateJson==s.Selected.StateJson,"the paid career count and gold sequence survive reopening");
                Reject(s,Change(CharStore.GetGrowType(s.Selected)&15),"selecting the existing career cannot increment or charge again");
            });
            test("native career changes retain level location branch and affordability restrictions",()=>{
                var s=Role(level:70);Reject(s,Change(2),"a level-70 role cannot use the low-level career window");
                s=Role();Reject(s,Change(6),"an unavailable sixth branch cannot be selected");s.Phase="Dungeon";Reject(s,Change(2),"a real dungeon phase cannot spend on a career change");s.Phase="Town";
                Seed(s,r=>{r["low_level_career_changes"]=1;r["gold"]=100112;});Reject(s,Change(2),"one gold below the exact second-change fee preserves the old career");
                var current=s;var stale=new GameSession{Authed=true,Account=s.Account,Selected=s.Selected,Stream=new MemoryStream(),Phase="Town",Town=40,Area=0,GamePort=10019};Reject(stale,Change(2),"a retired connection cannot mutate the online career");
                check(online[s.Selected!.Id]==current,"rejected stale career request retains the current online binding");
                foreach(int job in new[]{9,10}){s=Role(job,0);Reject(s,Change(1),$"original independent job {job} cannot use ordinary career replacement");}
            });
            test("a career payment rejected by MySQL leaves the exact paid source available for one retry",()=>{
                var s=Role();Send(s,777,Change(2));var before=s.Selected!;byte[] body=Change(1);
                Fault("CREATE TRIGGER audit_career_reject BEFORE UPDATE ON cn100_world FOR EACH ROW SIGNAL SQLSTATE '45000' SET MESSAGE_TEXT='synthetic career failure';");
                try{Reject(s,body,"last-ledger SQL failure preserves the source skills fee and career counter");}
                finally{Fault("DROP TRIGGER IF EXISTS audit_career_reject;");}
                check(new CharStore(cfg,log,output).FindCharacter(before.Id)!.StateJson==before.StateJson,"failed payment leaves no partial career in a new MySQL reader");
                Send(s,777,body);check(Reply(s)[0]==1&&Changes(s)==2&&CharStore.GetGold(s.Selected!)==CharStore.GetGold(before)-100113,"the unchanged native request pays one correct fee after SQL recovery");
            });
            test("concurrent changes against one original career snapshot commit only one fee and skill reset",()=>{
                var s=Role();Send(s,777,Change(2));var before=s.Selected!;
                var tasks=Enumerable.Range(0,2).Select(index=>Task.Run(()=>store.ChangeLowLevelCareer(before,1,out _))).ToArray();Task.WaitAll(tasks);
                check(tasks.Count(t=>t.Result!=null)==1,"one career source accepts exactly one concurrent compare-and-save");s.Selected=store.FindCharacter(before.Id)!;
                check(Changes(s)==2&&CharStore.GetGrowType(s.Selected)==1&&CharStore.GetGold(s.Selected)==CharStore.GetGold(before)-100113,"the committed native career records one counter and one payment");
            });
        }
        finally{foreach(var s in created)online.TryRemove(s.Selected!.Id,out _);}
    }
}
