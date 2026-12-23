using System.Collections.Concurrent;
using System.Diagnostics;
using System.Reflection;
using System.Text.Json;
using System.Text.Json.Nodes;
using FreshRoot;
using MySqlConnector;

internal static class SecondAwakeningIntroAuditCases
{
    internal static void Run(AppConfig cfg,CharStore store,FileLog log,string output,GameServer game,
        ConcurrentDictionary<int,GameSession> online,Action<string,Action> test,Action<bool,string> check,
        Func<GameSession,ushort,byte[],Task> dispatch,Func<GameSession,List<(byte Class,ushort Op,byte[] Body)>> frames)
    {
        string suffix=Guid.NewGuid().ToString("N")[..7];int number=0;var created=new List<GameSession>();var observed=new List<object>();
        using var raw=typeof(QuestCatalog).Assembly.GetManifestResourceStream("FreshRoot.quest-catalog.json")!;using var json=JsonDocument.Parse(raw);
        var all=json.RootElement.EnumerateArray().ToDictionary(q=>q.GetProperty("Id").GetUInt32(),q=>q.Clone());
        using var npcs=typeof(NpcQuests).Assembly.GetManifestResourceStream("FreshRoot.npc-quests.json")!;
        var quests=JsonSerializer.Deserialize<NpcQuests.Definition[]>(npcs)!.Where(q=>q.Data is [126]&&all[q.Id].GetProperty("Chain").GetInt32()==3).OrderBy(q=>q.Id).ToArray();
        var commit=typeof(CharStore).GetMethod("CommitCharacterState",BindingFlags.NonPublic|BindingFlags.Instance,null,[typeof(CharRow),typeof(string)],null)!;
        void Prior(uint id,HashSet<uint> done,HashSet<uint> seen)
        {
            if(!seen.Add(id)||!all.TryGetValue(id,out var q))return;
            foreach(var previous in q.GetProperty("Previous").EnumerateArray()){uint p=previous.GetUInt32();Prior(p,done,seen);done.Add(p);}
        }
        GameSession Role(uint quest)
        {
            var flags=new HashSet<uint>{3616};Prior(quest,flags,[]);flags.Remove(quest);
            int job=-1,branch=-1;CharRow? candidate=null;
            var model=store.ListAllCharacters().First();
            for(int j=0;j<16&&candidate==null;j++)for(int b=0;b<=5;b++)
            {
                if(j is 9 or 10?b!=0:b==0||!SkillBranches.HasBranch(j,b))continue;
                var r=JsonNode.Parse(model.StateJson)!.AsObject();r["grow_type"]=b|16;r["job"]=j;r["level"]=75;r["completed_quests"]=JsonSerializer.SerializeToNode(flags);r["accepted_quests"]=new JsonArray();
                var planned=model with{Level=75,Job=j,StateJson=r.ToJsonString()};if(QuestCatalog.CharacterEligible(planned,quest)&&QuestCatalog.CanAccept(planned,quest,store.ActivitySwitches)){job=j;branch=b;candidate=planned;break;}
            }
            if(candidate==null)throw new InvalidOperationException("No native profession can accept the original second-awakening introduction "+quest);
            string label=(number++).ToString("X"),account="secondintro"+label+suffix;store.CreateAccount(account,"synthetic-second-awakening-intro");var row=store.CreateCharacter(account,"二"+label+suffix,job,0,(byte)branch)!;row=store.SetLevel(account,row.Id,75)!;
            var root=JsonNode.Parse(row.StateJson)!.AsObject();root["grow_type"]=branch|16;root["completed_quests"]=JsonSerializer.SerializeToNode(flags);root["accepted_quests"]=new JsonArray();root["skills"]=JsonSerializer.SerializeToNode(SkillBranches.Initial((byte)(branch|16),75,job));
            row=(CharRow)commit.Invoke(store,[row,root.ToJsonString()])!;var s=new GameSession{Authed=true,Account=account,Selected=row,Stream=new MemoryStream(),Phase="Town",Town=75,Area=0,GamePort=10019};created.Add(s);online.TryAdd(row.Id,s);return s;
        }
        void Send(GameSession s,ushort op,uint quest){var b=new byte[op==31?4:6];b[0]=(byte)op;BitConverter.GetBytes((ushort)quest).CopyTo(b,2);if(op==34)BitConverter.GetBytes(ushort.MaxValue).CopyTo(b,4);((MemoryStream)s.Stream!).SetLength(0);dispatch(s,op,b).GetAwaiter().GetResult();}
        bool Ack(GameSession s,ushort op)=>frames(s).Last(f=>f.Class==1&&f.Op==op).Body[0]==1;
        void Fault(string sql){string db=new MySqlConnectionStringBuilder(MySqlNativeStorage.Connection(cfg)).Database;var p=new ProcessStartInfo("docker"){UseShellExecute=false,CreateNoWindow=true,RedirectStandardInput=true,RedirectStandardOutput=true,RedirectStandardError=true};
            foreach(string a in new[]{"exec","-i","dnf100-stage1-mysql","sh","-c","MYSQL_PWD=\"$MYSQL_ROOT_PASSWORD\" exec mysql -uroot "+db})p.ArgumentList.Add(a);
            using var child=Process.Start(p)!;child.StandardInput.WriteLine(sql);child.StandardInput.Close();child.StandardOutput.ReadToEnd();child.StandardError.ReadToEnd();if(!child.WaitForExit(20000)||child.ExitCode!=0)throw new InvalidOperationException("Owned second-intro fault setup failed");}
        try
        {
            test("all original second-awakening introductions accept and hand in at Siran's real Shonan gym",()=>{
                check(quests.Length==63,"the original NPC and career catalog has exactly sixty-three Siran introductions");
                foreach(var q in quests)
                {
                    var s=Role(q.Id);Send(s,31,q.Id);check(Ack(s,31)&&CharStore.GetAcceptedQuests(s.Selected!).Contains(q.Id),$"original career {s.Selected!.Job}/{CharStore.GetGrowType(s.Selected)&15} actually accepts introduction {q.Id}");
                    var before=s.Selected!;Send(s,33,q.Id);check(!Ack(s,33)&&s.Selected!.StateJson==before.StateJson,$"original introduction {q.Id} cannot meet Siran in the similarly named replay town75");
                    s.Town=11;s.Area=1;Send(s,33,q.Id);check(!Ack(s,33)&&s.Selected!.StateJson==before.StateJson,$"original introduction {q.Id} does not meet the gym NPC in Shonan's workshop area");
                    s.Area=0;Send(s,33,q.Id);check(Ack(s,33)&&CharStore.QuestRemaining(s.Selected!,q.Id)==0,$"original introduction {q.Id} records the actual gym NPC at town11 area0");
                    var ready=s.Selected!;var reward=QuestRewards.Resolve(ready,q.Id,ushort.MaxValue)!.Value;Send(s,34,q.Id);
                    check(Ack(s,34)&&CharStore.GetCompletedQuests(s.Selected!).Contains(q.Id)&&CharStore.GetGold(s.Selected!)==CharStore.GetGold(ready)+reward.Gold,$"original introduction {q.Id} actually pays its original hand-in once");
                    string paid=s.Selected!.StateJson;Send(s,34,q.Id);check(!Ack(s,34)&&store.FindCharacter(s.Selected.Id)!.StateJson==paid&&new CharStore(cfg,log,output).FindCharacter(s.Selected.Id)!.StateJson==paid,
                        $"original introduction {q.Id} repeats safely and persists exact profession quest and reward state");
                    observed.Add(new{quest=q.Id,job=s.Selected.Job,grow=CharStore.GetGrowType(s.Selected),town=11,area=0});online.TryRemove(s.Selected.Id,out _);
                }
                File.WriteAllText(Path.Combine(output,"second-awakening-intro-coverage.json"),JsonSerializer.Serialize(observed,new JsonSerializerOptions{WriteIndented=true}));
            });
            test("a failed Siran dialogue save retains the real accepted introduction for its recovered native retry",()=>{
                uint quest=quests[0].Id;var s=Role(quest);Send(s,31,quest);s.Town=11;s.Area=0;var before=s.Selected!;
                Fault("CREATE TRIGGER audit_second_intro_reject BEFORE UPDATE ON cn100_world FOR EACH ROW SIGNAL SQLSTATE '45000' SET MESSAGE_TEXT='synthetic Siran introduction failure';");
                try{Send(s,33,quest);check(!Ack(s,33)&&s.Selected!.StateJson==before.StateJson&&new CharStore(cfg,log,output).FindCharacter(before.Id)!.StateJson==before.StateJson,"last-ledger dialogue failure retains the exact accepted original introduction");}
                finally{Fault("DROP TRIGGER IF EXISTS audit_second_intro_reject;");}
                Send(s,33,quest);check(Ack(s,33)&&CharStore.QuestRemaining(s.Selected!,quest)==0,"the unchanged real gym dialogue retries after MySQL recovery");Send(s,34,quest);check(Ack(s,34),"the recovered original introduction can actually hand in");
            });
        }
        finally{foreach(var s in created)online.TryRemove(s.Selected!.Id,out _);}
    }
}
