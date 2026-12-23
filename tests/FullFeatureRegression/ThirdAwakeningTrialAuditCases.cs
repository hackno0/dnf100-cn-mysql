using System.Collections.Concurrent;
using System.Diagnostics;
using System.Reflection;
using System.Text.Json;
using System.Text.Json.Nodes;
using FreshRoot;
using MySqlConnector;

internal static class ThirdAwakeningTrialAuditCases
{
    internal static void Run(AppConfig cfg,CharStore store,FileLog log,string output,GameServer game,
        ConcurrentDictionary<int,GameSession> online,Action<string,Action> test,Action<bool,string> check,
        Func<GameSession,ushort,byte[],Task> dispatch,Func<GameSession,List<(byte Class,ushort Op,byte[] Body)>> frames)
    {
        string suffix=Guid.NewGuid().ToString("N")[..7];int ordinal=0;var created=new List<GameSession>();var observations=new List<object>();
        using var raw=typeof(AwakeningProfiles).Assembly.GetManifestResourceStream("FreshRoot.awakening-profiles.json")!;var profiles=JsonSerializer.Deserialize<AwakeningProfiles.Profile[]>(raw)!.Where(p=>p.Stage==3).ToArray();
        var commit=typeof(CharStore).GetMethod("CommitCharacterState",BindingFlags.NonPublic|BindingFlags.Instance,null,[typeof(CharRow),typeof(string)],null)!;
        var gates=new Dictionary<uint,(uint Town,uint Area)>();for(uint t=0;t<150;t++)for(uint a=0;a<20;a++)if(StoryEntry.At(t,a) is {} gate)gates.TryAdd(gate.Id,(t,a));
        GameSession Role(AwakeningProfiles.Profile p)
        {
            string tag=(ordinal++).ToString("X"),account="thirdtrial"+tag+suffix;store.CreateAccount(account,"synthetic-native-third-trial");var row=store.CreateCharacter(account,"三"+tag+suffix,p.Job,0,(byte)p.Branch)!;row=store.SetLevel(account,row.Id,100)!;byte grow=(byte)(p.Branch|32);
            var root=JsonNode.Parse(row.StateJson)!.AsObject();root["grow_type"]=grow;root["completed_quests"]=new JsonArray(12301,3161);root["accepted_quests"]=new JsonArray();root["skills"]=JsonSerializer.SerializeToNode(SkillBranches.Initial(grow,100,p.Job));row=(CharRow)commit.Invoke(store,[row,root.ToJsonString()])!;
            var s=new GameSession{Authed=true,Account=account,Selected=row,Stream=new MemoryStream(),Phase="Town",Town=82,Area=0,GamePort=10019};online.TryAdd(row.Id,s);created.Add(s);return s;
        }
        void Send(GameSession s,ushort op,byte[] b){((MemoryStream)s.Stream!).SetLength(0);dispatch(s,op,b).GetAwaiter().GetResult();}
        void Quest(GameSession s,ushort op,uint quest)
        {
            var b=new byte[op==31?4:op==34?10:6];b[0]=(byte)op;BitConverter.GetBytes((ushort)quest).CopyTo(b,2);if(op==34){b[4]=b[5]=b[8]=b[9]=255;b[6]=1;}Send(s,op,b);
        }
        bool Ack(GameSession s,ushort op)=>frames(s).Last(f=>f.Class==1&&f.Op==op).Body[0]==1;
        static byte[] Death(uint actor,ushort owner=ushort.MaxValue,byte reason=7){var b=new byte[74];BitConverter.GetBytes(actor).CopyTo(b,0);BitConverter.GetBytes(owner).CopyTo(b,4);b[68]=reason;return b;}
        static byte[] Move(byte x,bool layer=false){var b=new byte[64];b[0]=x;b[10]=(byte)(layer?1:0);return b;}
        void Enter(GameSession s,uint dungeon)
        {
            var door=StoryEntry.ForSelection(s.Selected,dungeon)??StoryEntry.Linked(dungeon)!;var town=door.Gate==0?(Town:38u,Area:1u):gates[door.Gate];s.Town=town.Town;s.Area=town.Area;
            var b=new byte[25];BitConverter.GetBytes(dungeon).CopyTo(b,0);Send(s,16,b);check(Ack(s,16)&&s.Phase=="DungeonSelect",$"original third-awakening selection {dungeon} admits through its actual WDM gate");Send(s,37,[]);check(s.Phase=="Dungeon","original third-awakening first room actually loads");
        }
        long Scrolls(GameSession s)=>CharStore.GetInventory(s.Selected!).Where(i=>i.ItemId==CharStore.EnlightenmentItem).Sum(i=>i.Count);
        void Fault(string sql){string db=new MySqlConnectionStringBuilder(MySqlNativeStorage.Connection(cfg)).Database;var p=new ProcessStartInfo("docker"){UseShellExecute=false,CreateNoWindow=true,RedirectStandardInput=true,RedirectStandardOutput=true,RedirectStandardError=true};
            foreach(string a in new[]{"exec","-i","dnf100-stage1-mysql","sh","-c","MYSQL_PWD=\"$MYSQL_ROOT_PASSWORD\" exec mysql -uroot "+db})p.ArgumentList.Add(a);
            using var child=Process.Start(p)!;child.StandardInput.WriteLine(sql);child.StandardInput.Close();child.StandardOutput.ReadToEnd();child.StandardError.ReadToEnd();if(!child.WaitForExit(20000)||child.ExitCode!=0)throw new InvalidOperationException("Owned original third-trial fault setup failed");}
        void Complete(AwakeningProfiles.Profile profile,bool fault=false)
        {
            var s=Role(profile);Quest(s,31,12313);check(Ack(s,31),$"third career {profile.Job}/{profile.Branch} actually accepts the original scroll scene quest");
            Enter(s,100000325);check(EnlightenmentScene.IsCurrent(s)&&!CharStore.EnlightenmentReady(s.Selected!),"actual scroll selection maps only this accepted eligible role to the original memory scene");
            Send(s,39,Death(402));check(CharStore.EnlightenmentReady(s.Selected!)&&s.Op31Sent,"the original memory terminal actually saves its scene receipt");
            Quest(s,33,12313);check(Ack(s,33),"the real completed memory scene accepts its original NPC dialogue");Quest(s,34,12313);check(Ack(s,34)&&Scrolls(s)==1,"actual memory hand-in gives exactly one original third-awakening scroll");Send(s,42,[]);check(s.Phase=="Town","the completed original scroll scene returns normally");
            for(uint id=6420;id<=6423;id++)
            {
                s.Town=82;s.Area=0;Quest(s,31,id);check(Ack(s,31),$"third career {profile.Job}/{profile.Branch} accepts the next actual original step {id}");
                if(id==6422)
                {
                    Quest(s,33,id);check(!Ack(s,33),"an actual unvisited trial cannot be replaced by a Roy conversation");Enter(s,AwakeningTrial.Dungeon);
                    Send(s,45,Move(1));Send(s,37,[]);check(s.MapId==AwakeningTrial.Battle,"the real native doorway enters the original three-opponent room");
                    Send(s,45,Move(1,true));check(s.MapId==AwakeningTrial.Battle,"the terminal layer is closed before the original three opponents are defeated");
                    for(uint actor=403;actor<=405;actor++)Send(s,39,Death(actor,(ushort)s.Selected!.Id,0));check(AwakeningTrial.BattleEnded(s),"all three actual trial opponents are recorded through native original death reports");
                    Send(s,45,Move(1,true));Send(s,37,[]);check(s.MapId==AwakeningTrial.Layer,"the real cleared battle unlocks the terminal scene layer");var terminal=Death(402);
                    if(fault)
                    {
                        var before=s.Selected!;Fault("CREATE TRIGGER audit_third_trial_reject BEFORE UPDATE ON cn100_world FOR EACH ROW SIGNAL SQLSTATE '45000' SET MESSAGE_TEXT='synthetic original third trial failure';");
                        try{Send(s,39,terminal);check(!s.Op31Sent&&!AwakeningDialogue.Ready(s.Selected!,6422)&&s.Selected!.StateJson==before.StateJson,"failed original trial terminal persistence cannot publish completion or save a false receipt");}
                        finally{Fault("DROP TRIGGER IF EXISTS audit_third_trial_reject;");}
                    }
                    Send(s,39,terminal);check(s.Op31Sent&&AwakeningDialogue.Ready(s.Selected!,6422),"the actual terminal following the three opponents saves original trial completion");Send(s,42,[]);check(s.Phase=="Town","the saved original trial returns normally before reporting to Roy");
                }
                Quest(s,33,id);check(Ack(s,33),$"actual third-awakening step {id} reports its real completed prerequisite");Quest(s,34,id);check(Ack(s,34)&&CharStore.GetCompletedQuests(s.Selected!).Contains(id),$"actual third-awakening step {id} commits its original hand-in");
            }
            check(CharStore.GetGrowType(s.Selected!)==(profile.Branch|48)&&Scrolls(s)==0&&profile.Skills.All(skill=>CharStore.GetSkills(s.Selected!).GetValueOrDefault(skill[0]).Level>=skill[1]),$"third career {profile.Job}/{profile.Branch} consumes one earned scroll and grants the original third-awakening skills");
            check(new CharStore(cfg,log,output).FindCharacter(s.Selected!.Id)!.StateJson==s.Selected.StateJson,$"full original third-awakening scene trial and career {profile.Job}/{profile.Branch} survive MySQL reopening");
            observations.Add(new{profile.Job,profile.Branch,fault,scrollsConsumed=1,originalTrialOpponents=3});File.WriteAllText(Path.Combine(output,"third-awakening-native-chain-coverage.json"),JsonSerializer.Serialize(observations,new JsonSerializerOptions{WriteIndented=true}));online.TryRemove(s.Selected.Id,out _);
        }
        try
        {
            test("all original third-awakening careers earn their scroll and complete the actual three-opponent trial",()=>{foreach(var profile in profiles)Complete(profile);});
            test("the actual third-awakening trial terminal retries its same original report after SQL recovery",()=>Complete(profiles[0],true));
        }
        finally{foreach(var s in created)online.TryRemove(s.Selected!.Id,out _);}
    }
}
