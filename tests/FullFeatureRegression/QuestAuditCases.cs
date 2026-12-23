using System.Collections.Concurrent;
using System.Diagnostics;
using System.IO.Compression;
using System.Reflection;
using System.Text.Json;
using FreshRoot;
using MySqlConnector;

internal static class QuestAuditCases
{
    internal static void Run(AppConfig cfg,CharStore store,FileLog log,string output,GameServer game,
        ConcurrentDictionary<int,GameSession> online,Action<string,Action> test,Action<bool,string> check,
        Func<GameSession,ushort,byte[],Task> dispatch,
        Func<GameSession,List<(byte Class,ushort Op,byte[] Body)>> frames)
    {
        string suffix=Guid.NewGuid().ToString("N")[..8];
        GameSession Role(string label,int job=0,int level=17) {
            string account="q"+label+suffix;store.CreateAccount(account,"synthetic-quest-only");
            var row=store.CreateCharacter(account,"任"+label+suffix,job,0,0)!;row=store.SetLevel(account,row.Id,level)!;
            var session=new GameSession{Authed=true,Account=account,Selected=row,Roster=store.ListCharacters(account),Stream=new MemoryStream(),Phase="Town",Town=1,Area=1,GamePort=10019};online.TryAdd(row.Id,session);return session;
        }
        byte[] Body(ushort op,ushort quest) {
            var bytes=new byte[op==31?4:6];bytes[0]=(byte)op;BitConverter.GetBytes(quest).CopyTo(bytes,2);
            if(op==34)BitConverter.GetBytes(ushort.MaxValue).CopyTo(bytes,4);return bytes;
        }
        void Clear(GameSession session)=>((MemoryStream)session.Stream!).SetLength(0);
        void Send(GameSession session,ushort op,ushort quest)=>dispatch(session,op,Body(op,quest)).GetAwaiter().GetResult();
        bool Ack(GameSession session,ushort op)=>frames(session).Last(frame=>frame.Class==1&&frame.Op==op).Body[0]==1;
        test("all sixteen jobs can accept meet and finish the native training-room introduction",()=>{
            for(int job=0;job<16;job++) {
                var session=Role(job.ToString("X"),job);const ushort quest=10100;
                Clear(session);Send(session,31,quest);check(Ack(session,31)&&CharStore.GetAcceptedQuests(session.Selected!).Contains(quest),$"job {job} native quest acceptance durable");
                Send(session,34,quest);check(!Ack(session,34)&&!CharStore.GetCompletedQuests(session.Selected!).Contains(quest),$"job {job} cannot hand in before meeting destination");
                Send(session,33,quest);check(!Ack(session,33)&&CharStore.QuestRemaining(session.Selected!,quest)!=0,$"job {job} wrong town does not record NPC meeting");
                session.Town=39;session.Area=0;Send(session,33,quest);check(Ack(session,33)&&CharStore.QuestRemaining(session.Selected!,quest)==0,$"job {job} correct native NPC dialogue completes objective");
                var before=session.Selected!;var award=QuestRewards.Resolve(before,quest,ushort.MaxValue)!.Value;Send(session,34,quest);
                check(Ack(session,34)&&CharStore.GetCompletedQuests(session.Selected!).Contains(quest)&&!CharStore.GetAcceptedQuests(session.Selected!).Contains(quest),$"job {job} hand-in saves completed flag and removes active entry");
                check(CharStore.GetGold(session.Selected!)==CharStore.GetGold(before)+award.Gold,$"job {job} actual hand-in pays original reward gold once");
                string paid=session.Selected!.StateJson;Send(session,34,quest);check(!Ack(session,34)&&store.FindCharacter(before.Id)!.StateJson==paid,$"job {job} repeated hand-in cannot pay reward twice");
                check(new CharStore(cfg,log,output).FindCharacter(before.Id)!.StateJson==paid,$"job {job} quest and wallet survive reload");online.TryRemove(before.Id,out _);
            }
        });
        test("NPC quest storage failure retains accepted objective for retry",()=>{
            var session=Role("fault");const ushort quest=10100;Send(session,31,quest);session.Town=39;session.Area=0;Send(session,33,quest);
            var before=session.Selected!;var options=new MySqlConnectionStringBuilder(MySqlNativeStorage.Connection(cfg));
            void Fault(string sql) {
                var info=new ProcessStartInfo("docker"){UseShellExecute=false,CreateNoWindow=true,RedirectStandardInput=true,RedirectStandardOutput=true,RedirectStandardError=true};
                foreach(string part in new[]{"exec","-i","dnf100-stage1-mysql","sh","-c","MYSQL_PWD=\"$MYSQL_ROOT_PASSWORD\" exec mysql -uroot "+options.Database})info.ArgumentList.Add(part);
                using var child=Process.Start(info)!;child.StandardInput.WriteLine(sql);child.StandardInput.Close();child.StandardOutput.ReadToEnd();child.StandardError.ReadToEnd();
                if(!child.WaitForExit(20000)||child.ExitCode!=0)throw new InvalidOperationException("Synthetic quest trigger setup failed");
            }
            Fault("CREATE TRIGGER audit_quest_reject BEFORE UPDATE ON cn100_characters FOR EACH ROW SIGNAL SQLSTATE '45000' SET MESSAGE_TEXT='synthetic quest failure';");
            try {Clear(session);Send(session,34,quest);check(!Ack(session,34)&&store.FindCharacter(before.Id)!.StateJson==before.StateJson,"failed quest commit pays no reward and retains exact objective");}
            finally{Fault("DROP TRIGGER IF EXISTS audit_quest_reject;");}
            Clear(session);Send(session,34,quest);check(Ack(session,34)&&CharStore.GetCompletedQuests(session.Selected!).Contains(quest),"same ready objective can finish once after storage recovers");online.TryRemove(before.Id,out _);
        });
        test("retired game connection cannot record a native NPC meeting",()=>{
            var current=Role("old");const ushort quest=10100;Send(current,31,quest);current.Town=39;current.Area=0;
            var stale=new GameSession{Authed=true,Account=current.Account,Selected=current.Selected,Roster=current.Roster,Stream=new MemoryStream(),Phase="Town",Town=39,Area=0,GamePort=10019};
            stale.AcceptedQuests.Add(quest);string before=current.Selected!.StateJson;Send(stale,33,quest);
            check(store.FindCharacter(current.Selected.Id)!.StateJson==before,"old connection cannot change live role's NPC quest facts");online.TryRemove(current.Selected.Id,out _);
        });
        test("ordinary destination dialogue requires an actual map containing the original NPC",()=>{
            var session=Role("place",0,100);const ushort quest=3152;
            var commit=typeof(CharStore).GetMethod("CommitCharacterState",BindingFlags.Instance|BindingFlags.NonPublic,null,[typeof(CharRow),typeof(string)],null)!;
            var root=System.Text.Json.Nodes.JsonNode.Parse(session.Selected!.StateJson)!.AsObject();root["completed_quests"]=new System.Text.Json.Nodes.JsonArray(3151);
            session.Selected=(CharRow)commit.Invoke(store,[session.Selected,root.ToJsonString()])!;Send(session,31,quest);check(Ack(session,31),"original meet-Seria quest accepts its completed prior requirement");
            var before=session.Selected!;Send(session,33,quest);check(!Ack(session,33)&&store.FindCharacter(before.Id)!.StateJson==before.StateJson,"an unrelated ordinary town cannot record a meeting with Seria");
            session.Town=38;session.Area=1;Send(session,33,quest);check(Ack(session,33)&&NpcQuests.Remaining(session.Selected!,quest)==0,"original Seria room is a valid destination for the same actual dialogue");
            online.TryRemove(before.Id,out _);
        });
        test("every ordinary NPC destination with an original town record rejects an unrelated map",()=>{
            var session=Role("catalog",0,100);
            using var raw=typeof(NpcQuests).Assembly.GetManifestResourceStream("FreshRoot.npc-quests.json")!;
            var definitions=JsonSerializer.Deserialize<NpcQuests.Definition[]>(raw)!;var gate=typeof(GameServer).GetMethod("NpcQuestSession",BindingFlags.Instance|BindingFlags.NonPublic)!;
            int examined=0;var failures=new List<object>();
            foreach(var definition in definitions.Where(item=>item.Data.Length>0&&NpcFavorCN.HasOriginalLocation(item.Data[^1])))
            {
                examined++;session.Town=1;session.Area=1;
                if((bool)gate.Invoke(game,[session,definition.Id,false])!)failures.Add(new{quest=definition.Id,destination=definition.Data[^1]});
            }
            File.WriteAllText(Path.Combine(output,"npc-destination-catalog.json"),JsonSerializer.Serialize(new{examined,failures,scope="original NPC town-phase records and native session gate; complete quest chains remain separate acceptance"},new JsonSerializerOptions{WriteIndented=true}));
            check(examined>100&&failures.Count==0,"all recorded original NPC destinations reject an unrelated map, examined="+examined);
            online.TryRemove(session.Selected!.Id,out _);
        });
    }
}
