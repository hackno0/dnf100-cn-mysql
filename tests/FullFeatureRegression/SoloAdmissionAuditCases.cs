using System.Collections.Concurrent;
using System.Diagnostics;
using System.Text.Json.Nodes;
using FreshRoot;
using MySqlConnector;

internal static class SoloAdmissionAuditCases
{
    internal static void Run(AppConfig cfg,CharStore store,FileLog log,string output,GameServer game,
        ConcurrentDictionary<int,GameSession> online,Action<string,Action> test,Action<bool,string> check,
        Func<GameSession,ushort,byte[],Task> dispatch,Func<GameSession,List<(byte Class,ushort Op,byte[] Body)>> frames)
    {
        string suffix=Guid.NewGuid().ToString("N")[..8];var players=new List<GameSession>();
        GameSession Role(int fatigue)
        {
            string account="sole"+players.Count+suffix;store.CreateAccount(account,"synthetic-solo-admission");var row=store.CreateCharacter(account,"耗"+players.Count+suffix,0,0,0)!;
            row=store.SetLevel(account,row.Id,100)!;row=store.SetTutorialFinished(account,row.Id)!;row=store.SetFatigue(account,row.Id,fatigue)!;
            var s=new GameSession{Authed=true,Account=account,Selected=row,Roster=store.ListCharacters(account),Stream=new MemoryStream(),Phase="Town",Town=38,Area=2,GamePort=10019};
            players.Add(s);online.TryAdd(row.Id,s);return s;
        }
        byte[] Selection(){var b=new byte[25];BitConverter.GetBytes(3u).CopyTo(b,0);return b;}
        void Send(GameSession s,ushort op,byte[] body){((MemoryStream)s.Stream!).SetLength(0);dispatch(s,op,body).GetAwaiter().GetResult();}
        bool Ack(GameSession s,ushort op)=>frames(s).Last(f=>f.Class==1&&f.Op==op).Body[0]==1;
        void Fault(string sql)
        {
            string db=new MySqlConnectionStringBuilder(MySqlNativeStorage.Connection(cfg)).Database;
            var info=new ProcessStartInfo("docker"){UseShellExecute=false,CreateNoWindow=true,RedirectStandardInput=true,RedirectStandardOutput=true,RedirectStandardError=true};
            foreach(string p in new[]{"exec","-i","dnf100-stage1-mysql","sh","-c","MYSQL_PWD=\"$MYSQL_ROOT_PASSWORD\" exec mysql -uroot "+db})info.ArgumentList.Add(p);
            using var child=Process.Start(info)!;child.StandardInput.WriteLine(sql);child.StandardInput.Close();child.StandardOutput.ReadToEnd();child.StandardError.ReadToEnd();
            if(!child.WaitForExit(20000)||child.ExitCode!=0)throw new InvalidOperationException("Owned solo admission fault setup failed");
        }
        try
        {
            test("zero ordinary fatigue refuses a real single-player selection before map admission",()=>{
                var s=Role(0);var before=s.Selected!;Send(s,16,Selection());
                check(!Ack(s,16)&&s.Phase=="Town"&&!frames(s).Any(f=>f.Class==0&&f.Op is 28 or 29),"zero fatigue cannot enter an ordinary native single-player dungeon");
                check(s.Selected!.StateJson==before.StateJson&&new CharStore(cfg,log,output).FindCharacter(before.Id)!.StateJson==before.StateJson,"rejected zero entry preserves complete durable character and accepted quests");
            });
            test("the final one fatigue is usable exactly once and its balance survives reconnecting",()=>{
                var s=Role(1);Send(s,16,Selection());check(Ack(s,16)&&s.Phase=="DungeonSelect"&&CharStore.GetFatigue(s.Selected!)==0,"the last one point still admits and charges the original one-point entry");
                Send(s,37,[]);Send(s,42,[]);check(s.Phase=="Town"&&CharStore.GetFatigue(s.Selected!)==0,"retreat keeps the already committed ordinary entry debit");
                var before=s.Selected!;Send(s,16,Selection());check(!Ack(s,16)&&s.Phase=="Town"&&s.Selected!.StateJson==before.StateJson,"the depleted role cannot replay a second ordinary entry");
                check(new CharStore(cfg,log,output).FindCharacter(before.Id)!.StateJson==before.StateJson,"a reopened MySQL reader retains the exact final-point debit and retreat");
            });
            test("failed native solo entry persistence returns a real rejection and an unchanged retry source",()=>{
                var s=Role(2);var before=s.Selected!;
                Fault("CREATE TRIGGER audit_solo_entry_reject BEFORE UPDATE ON cn100_world FOR EACH ROW SIGNAL SQLSTATE '45000' SET MESSAGE_TEXT='synthetic solo entry failure';");
                try
                {
                    Send(s,16,Selection());check(!Ack(s,16)&&s.Phase=="Town"&&!frames(s).Any(f=>f.Class==0&&f.Op is 28 or 29),"last-ledger failure does not start or publish the selected map");
                    check(store.FindCharacter(before.Id)!.StateJson==before.StateJson&&new CharStore(cfg,log,output).FindCharacter(before.Id)!.StateJson==before.StateJson,"failed entry leaves the exact fatigue and original quest source intact");
                }
                finally{Fault("DROP TRIGGER IF EXISTS audit_solo_entry_reject;");}
                Send(s,16,Selection());check(Ack(s,16)&&s.Phase=="DungeonSelect"&&CharStore.GetFatigue(s.Selected!)==1,"the same native selection retries one real entry after SQL recovery");Send(s,37,[]);Send(s,42,[]);
            });
            test("a zero-fatigue original career preview keeps its declared no-cost behavior",()=>{
                var s=Role(0);var before=s.Selected!;var body=new byte[25];BitConverter.GetBytes(7142u).CopyTo(body,0);
                var preview=typeof(GameServer).GetMethod("HandleCareerPreviewAsync",System.Reflection.BindingFlags.NonPublic|System.Reflection.BindingFlags.Instance)!;
                bool handled=((Task<bool>)preview.Invoke(game,[s.Stream,s,(ushort)16,body])!).GetAwaiter().GetResult();
                check(handled&&s.Phase=="DungeonSelect"&&s.DungeonId==7142&&s.Selected!.StateJson==before.StateJson,"the original client-side career exercise remains available without fatigue payment");
            });
            test("concurrent ordinary admission plans consume one original source and retain the GM free-fatigue setting",()=>{
                var s=Role(1);var before=s.Selected!;
                var tasks=Enumerable.Range(0,2).Select(n=>Task.Run(()=>store.PrepareQuestDungeon(before,3,0,null!,store.ActivitySwitches,ordinaryFatigue:1))).ToArray();Task.WaitAll(tasks);
                check(tasks.Count(t=>t.Result!=null)==1&&CharStore.GetFatigue(store.FindCharacter(before.Id)!)==0,"one exact saved source accepts only one concurrent ordinary entry payment");
                s.Selected=store.FindCharacter(before.Id)!;var depleted=s.Selected;
                using(var free=new GmPanelRates.Scope(new GmPanelRates.Rules(enabled:true,fatigue:0)))
                {
                    Send(s,16,Selection());check(Ack(s,16)&&s.Phase=="DungeonSelect"&&CharStore.GetFatigue(s.Selected!)==0,"the existing explicit GM zero-cost setting still permits ordinary entry");
                }
                check(new CharStore(cfg,log,output).FindCharacter(before.Id)!.StateJson==s.Selected!.StateJson,"GM free entry has no hidden debit in persisted MySQL state");
            });
        }
        finally{foreach(var s in players)online.TryRemove(s.Selected!.Id,out _);}
    }
}
