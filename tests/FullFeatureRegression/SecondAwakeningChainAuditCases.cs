using System.Collections.Concurrent;
using System.Diagnostics;
using System.Reflection;
using System.Text.Json;
using System.Text.Json.Nodes;
using FreshRoot;
using MySqlConnector;

internal static class SecondAwakeningChainAuditCases
{
    internal static void Run(AppConfig cfg,CharStore store,FileLog log,string output,GameServer game,
        ConcurrentDictionary<int,GameSession> online,Action<string,Action> test,Action<bool,string> check,
        Func<GameSession,ushort,byte[],Task> dispatch,Func<GameSession,List<(byte Class,ushort Op,byte[] Body)>> frames)
    {
        string suffix=Guid.NewGuid().ToString("N")[..7];int number=0;var created=new List<GameSession>();var observations=new List<object>();
        using var raw=typeof(AwakeningProfiles).Assembly.GetManifestResourceStream("FreshRoot.awakening-profiles.json")!;
        var profiles=JsonSerializer.Deserialize<AwakeningProfiles.Profile[]>(raw)!.Where(p=>p.Stage==2&&p.Routes is {Length:>0}).ToArray();
        var commit=typeof(CharStore).GetMethod("CommitCharacterState",BindingFlags.NonPublic|BindingFlags.Instance,null,[typeof(CharRow),typeof(string)],null)!;
        GameSession Role(AwakeningProfiles.Profile p)
        {
            string tag=(number++).ToString("X"),account="secondchain"+tag+suffix;store.CreateAccount(account,"synthetic-native-second-chain");var row=store.CreateCharacter(account,"链"+tag+suffix,p.Job,0,(byte)p.Branch)!;row=store.SetLevel(account,row.Id,75)!;
            byte grow=(byte)(p.Branch|16);var root=JsonNode.Parse(row.StateJson)!.AsObject();root["grow_type"]=grow;root["completed_quests"]=new JsonArray(3616,3622);root["accepted_quests"]=new JsonArray();root["skills"]=JsonSerializer.SerializeToNode(SkillBranches.Initial(grow,75,p.Job));
            row=(CharRow)commit.Invoke(store,[row,root.ToJsonString()])!;var s=new GameSession{Authed=true,Account=account,Selected=row,Stream=new MemoryStream(),Phase="Town",Town=11,Area=0,GamePort=10019};created.Add(s);online.TryAdd(row.Id,s);return s;
        }
        void Send(GameSession s,ushort op,byte[] body){((MemoryStream)s.Stream!).SetLength(0);dispatch(s,op,body).GetAwaiter().GetResult();}
        void Quest(GameSession s,ushort op,uint quest){var b=new byte[op==31?4:6];b[0]=(byte)op;BitConverter.GetBytes((ushort)quest).CopyTo(b,2);if(op==34)BitConverter.GetBytes(ushort.MaxValue).CopyTo(b,4);Send(s,op,b);}
        bool Ack(GameSession s,ushort op)=>frames(s).Last(f=>f.Class==1&&f.Op==op).Body[0]==1;
        void Select(GameSession s,uint dungeon){var body=new byte[25];BitConverter.GetBytes(dungeon).CopyTo(body,0);Send(s,16,body);check(Ack(s,16)&&s.Phase=="DungeonSelect",$"native second-awakening dungeon {dungeon} actually admits the accepted original step");Send(s,37,[]);check(s.Phase=="Dungeon","the accepted original second-awakening scene actually loads");}
        void Death(GameSession s,uint actor){var b=new byte[38];BitConverter.GetBytes(actor).CopyTo(b,0);Send(s,39,b);}
        void Fault(string sql){string db=new MySqlConnectionStringBuilder(MySqlNativeStorage.Connection(cfg)).Database;var p=new ProcessStartInfo("docker"){UseShellExecute=false,CreateNoWindow=true,RedirectStandardInput=true,RedirectStandardOutput=true,RedirectStandardError=true};
            foreach(string a in new[]{"exec","-i","dnf100-stage1-mysql","sh","-c","MYSQL_PWD=\"$MYSQL_ROOT_PASSWORD\" exec mysql -uroot "+db})p.ArgumentList.Add(a);
            using var child=Process.Start(p)!;child.StandardInput.WriteLine(sql);child.StandardInput.Close();child.StandardOutput.ReadToEnd();child.StandardError.ReadToEnd();if(!child.WaitForExit(20000)||child.ExitCode!=0)throw new InvalidOperationException("Owned second-chain fault setup failed");}
        void Complete(AwakeningProfiles.Profile profile,bool faults=false)
        {
            var s=Role(profile);uint[] chain=profile.Routes[0];int tournaments=0,kills=0;
            foreach(uint id in chain)
            {
                s.Town=11;s.Area=0;Quest(s,31,id);check(Ack(s,31)&&CharStore.GetAcceptedQuests(s.Selected!).Contains(id),$"original second chain {profile.Job}/{profile.Branch} accepts next step {id} after only actual earlier hand-ins");
                if(NpcQuests.Handles(id)){Quest(s,33,id);check(Ack(s,33),$"original second chain {profile.Job}/{profile.Branch} meets its real destination for {id}");}
                else if(QuestCollectionDrops.Get(id) is {} cost)
                {
                    var before=s.Selected!;Quest(s,34,id);check(!Ack(s,34)&&s.Selected!.StateJson==before.StateJson,$"original second chain {id} retains the quest before its actual materials exist");
                    for(int n=0;n<cost.Requirements.Length;n+=2){var add=store.AddInventoryItem(s.Account!,s.Selected!.Id,cost.Requirements[n],cost.Requirements[n+1]);s.Selected=add.Row??throw new InvalidOperationException("Cannot prepare the original second-awakening material");}
                }
                else
                {
                    uint tournament=new uint[]{123,124}.FirstOrDefault(d=>SoulTournament.EligibleStep(s.Selected!,SoulTournament.Find(d))==id);
                    if(tournament!=0)
                    {
                        s.Area=2;Select(s,tournament);check(s.SoulTournament?.Quest==id,$"actual awakening tournament {tournament} belongs to accepted step {id}");
                        for(uint actor=401;actor<=403;actor++){Death(s,actor);kills++;}
                        if(faults&&tournaments==0)
                        {
                            var before=s.Selected!;Fault("CREATE TRIGGER audit_second_bracket_reject BEFORE UPDATE ON cn100_world FOR EACH ROW SIGNAL SQLSTATE '45000' SET MESSAGE_TEXT='synthetic second bracket failure';");
                            try{Death(s,404);check(s.Selected!.StateJson==before.StateJson&&!s.SettlementPublished&&CharStore.QuestRemaining(s.Selected,id)!=0,"a failed actual fourth opponent save cannot complete the awakening bracket or grant its material");}
                            finally{Fault("DROP TRIGGER IF EXISTS audit_second_bracket_reject;");}
                        }
                        Death(s,404);kills++;check(s.SoulTournament!.Crowned&&s.SettlementPublished&&CharStore.QuestRemaining(s.Selected!,id)==0,$"original awakening tournament {id} needs all four actual opponents and saves its real win");
                        string paid=s.Selected!.StateJson;Death(s,404);check(store.FindCharacter(s.Selected.Id)!.StateJson==paid,$"duplicate final opponent for {id} cannot issue another original tournament material");
                        Send(s,42,[]);check(s.Phase=="Town",$"original awakening tournament {id} returns to its actual town");tournaments++;
                    }
                    else
                    {
                        var route=SirocoQuestChain.Layouts.Value.Single(r=>r.Quest==id&&r.Dungeon==5100);
                        // The original final-trial WDM belongs to Time Gate17,
                        // independently of Siran and the two Shonan brackets.
                        s.Town=12;s.Area=0;Select(s,route.Dungeon);
                        var observation=StoryBattleAudit.Traverse(game,s,dispatch,true);check(observation.State is "completed" or "objective",$"original awakening final trial {id} traverses its actual four-room route and returns");kills+=observation.Kills;
                    }
                }
                check(CharStore.QuestRemaining(s.Selected!,id)==0,$"original second-awakening objective {id} is really ready before hand-in");
                if(faults&&id==chain[^1])
                {
                    var before=s.Selected!;Fault("CREATE TRIGGER audit_second_final_reject BEFORE UPDATE ON cn100_world FOR EACH ROW SIGNAL SQLSTATE '45000' SET MESSAGE_TEXT='synthetic second final failure';");
                    try{Quest(s,34,id);check(!Ack(s,34)&&s.Selected!.StateJson==before.StateJson&&new CharStore(cfg,log,output).FindCharacter(before.Id)!.StateJson==before.StateJson,"failed final awakening hand-in keeps the real first-awakened career trial progress skills and wallet");}
                    finally{Fault("DROP TRIGGER IF EXISTS audit_second_final_reject;");}
                }
                Quest(s,34,id);check(Ack(s,34)&&CharStore.GetCompletedQuests(s.Selected!).Contains(id),$"original second chain {profile.Job}/{profile.Branch} actually hands in {id}");
            }
            check(CharStore.GetGrowType(s.Selected!)==(profile.Branch|32)&&profile.Skills.All(skill=>CharStore.GetSkills(s.Selected!).GetValueOrDefault(skill[0]).Level>=skill[1]),$"original second chain {profile.Job}/{profile.Branch} grants its real second-awakened career and original skill floors");
            check(new CharStore(cfg,log,output).FindCharacter(s.Selected!.Id)!.StateJson==s.Selected.StateJson,$"full original second chain {profile.Job}/{profile.Branch} survives MySQL reopening");
            observations.Add(new{profile.Job,profile.Branch,quests=chain,tournaments,kills,faults});File.WriteAllText(Path.Combine(output,"second-awakening-chain-coverage.json"),JsonSerializer.Serialize(observations,new JsonSerializerOptions{WriteIndented=true}));online.TryRemove(s.Selected.Id,out _);
        }
        try
        {
            test("every declared original second-awakening route completes actual NPC material tournament and final trial steps",()=>{check(profiles.Length==63,"exactly sixty-three original second-awakening profiles declare their native routes");foreach(var profile in profiles)Complete(profile);});
            test("original bracket and final awakening SQL failures recover through their unchanged native requests",()=>Complete(profiles[0],true));
        }
        finally{foreach(var s in created)online.TryRemove(s.Selected!.Id,out _);}
    }
}
