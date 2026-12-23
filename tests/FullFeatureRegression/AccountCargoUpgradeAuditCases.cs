using System.Collections.Concurrent;
using System.Diagnostics;
using System.Reflection;
using System.Text.Json;
using System.Text.Json.Nodes;
using FreshRoot;
using MySqlConnector;

internal static class AccountCargoUpgradeAuditCases
{
    internal static void Run(AppConfig cfg,CharStore store,FileLog log,string output,GameServer game,
        ConcurrentDictionary<int,GameSession> online,Action<string,Action> test,Action<bool,string> check,
        Func<GameSession,ushort,byte[],Task> dispatch,Func<GameSession,List<(byte Class,ushort Op,byte[] Body)>> frames)
    {
        string suffix=Guid.NewGuid().ToString("N")[..7];int number=0;var people=new List<GameSession>();
        var commit=typeof(CharStore).GetMethod("CommitCharacterState",BindingFlags.NonPublic|BindingFlags.Instance,null,[typeof(CharRow),typeof(string)],null)!;
        GameSession Role(string? account=null,int slot=0)
        {
            string tag=(number++).ToString("X");if(account==null){account="accargo"+tag+suffix;store.CreateAccount(account,"synthetic-native-account-cargo-upgrade");}
            var row=store.CreateCharacter(account,"库"+tag+suffix,0,slot,0)!;row=store.SetLevel(account,row.Id,60)!;row=store.SetGold(account,row.Id,10000000)!;row=store.SetCera(account,row.Id,100000)!;
            var s=new GameSession{Authed=true,Account=account,Selected=row,Stream=new MemoryStream(),Phase="Town",Town=38,Area=1,GamePort=10019};people.Add(s);online.TryAdd(row.Id,s);return s;
        }
        void Seed(GameSession s,Action<JsonObject> edit){var root=JsonNode.Parse(s.Selected!.StateJson)!.AsObject();edit(root);s.Selected=(CharRow)commit.Invoke(store,[s.Selected,root.ToJsonString()])!;}
        void Send(GameSession s,ushort op,byte[] b){((MemoryStream)s.Stream!).SetLength(0);dispatch(s,op,b).GetAwaiter().GetResult();}
        bool Ack(GameSession s,ushort op)=>frames(s).Last(f=>f.Class==1&&f.Op==op).Body[0]==1;
        static byte[] Cash(uint product){var b=new byte[19];b[2]=1;BitConverter.GetBytes(product).CopyTo(b,7);return b;}
        int Materials(GameSession s,int count=4000){var add=store.AddInventoryItem(s.Account!,s.Selected!.Id,3037,count);s.Selected=add.Row!;return add.Slot;}
        void Prepare16(GameSession s)
        {
            Send(s,305,[]);check(Ack(s,305)&&store.AccountCargoCapacity(s.Account!)==1&&CharStore.GetGold(s.Selected!)==9900000,"actual native account cargo creation opens one slot for100000 gold");
            Send(s,306,[]);check(Ack(s,306)&&store.AccountCargoCapacity(s.Account!)==8&&CharStore.GetGold(s.Selected!)==7900000,"actual native gold cargo upgrade opens eight slots for2000000 gold");
            long price=CashShopCatalog.Offers[100534].Cera;int balance=CharStore.GetCera(s.Selected!);Send(s,64,Cash(100534));check(Ack(s,64)&&store.AccountCargoCapacity(s.Account!)==16&&CharStore.GetCera(s.Selected!)==balance-price,"the real first cash cargo product opens the exact original sixteen-slot stage");
        }
        void Reject(GameSession s,string label)
        {
            var before=s.Selected!;string vault=store.AccountCargoSnapshot(s.Account!).ToJsonString();Send(s,306,[]);
            check(!Ack(s,306)&&s.Selected!.StateJson==before.StateJson&&store.AccountCargoSnapshot(s.Account!).ToJsonString()==vault&&new CharStore(cfg,log,output).FindCharacter(before.Id)!.StateJson==before.StateJson,label);
        }
        void Fault(string sql){string db=new MySqlConnectionStringBuilder(MySqlNativeStorage.Connection(cfg)).Database;var p=new ProcessStartInfo("docker"){UseShellExecute=false,CreateNoWindow=true,RedirectStandardInput=true,RedirectStandardOutput=true,RedirectStandardError=true};
            foreach(string a in new[]{"exec","-i","dnf100-stage1-mysql","sh","-c","MYSQL_PWD=\"$MYSQL_ROOT_PASSWORD\" exec mysql -uroot "+db})p.ArgumentList.Add(a);
            using var child=Process.Start(p)!;child.StandardInput.WriteLine(sql);child.StandardInput.Close();child.StandardOutput.ReadToEnd();child.StandardError.ReadToEnd();if(!child.WaitForExit(20000)||child.ExitCode!=0)throw new InvalidOperationException("Owned native account-cargo fault setup failed");}
        try
        {
            test("native account-cargo material upgrades never consume a locked or duplicated actual source",()=>{
                var s=Role();Prepare16(s);int source=Materials(s);Seed(s,r=>r["inventory_locks"]=new JsonObject{[source.ToString()]=true});Reject(s,"locked original no-color crystals cannot purchase an account-cargo upgrade");
                Seed(s,r=>{r.Remove("inventory_locks");r["inventory"]!.AsArray().Add(new JsonArray(source,3037,4000));});Reject(s,"duplicate original crystal source positions cannot be consumed or normalized by account-cargo upgrade");
            });
            test("the original two material stages consume their exact selected account character balance once",()=>{
                var s=Role();Prepare16(s);Materials(s,8000);int gold=CharStore.GetGold(s.Selected!),cera=CharStore.GetCera(s.Selected!);
                Send(s,306,[]);check(Ack(s,306)&&store.AccountCargoCapacity(s.Account!)==24&&QuestCollectionDrops.Held(s.Selected!,3037)==4000,"native sixteen-to-twentyfour stage consumes exactly4000 original no-color crystals");
                Send(s,306,[]);check(Ack(s,306)&&store.AccountCargoCapacity(s.Account!)==32&&QuestCollectionDrops.Held(s.Selected!,3037)==0,"native twentyfour-to-thirtytwo stage consumes the second exact4000 crystals");
                check(CharStore.GetGold(s.Selected!)==gold&&CharStore.GetCera(s.Selected!)==cera,"the original material stages charge neither gold nor shared CERA");
                Reject(s,"the original next stage cannot be silently purchased through another material upgrade");
                var reopened=new CharStore(cfg,log,output);check(reopened.AccountCargoCapacity(s.Account!)==32&&reopened.FindCharacter(s.Selected!.Id)!.StateJson==s.Selected.StateJson,"actual shared capacity and paid character sources survive MySQL reopening");
            });
            test("an account-cargo upgrade SQL failure keeps both actual sources and the original shared capacity",()=>{
                var s=Role();Prepare16(s);Materials(s);Fault("CREATE TRIGGER audit_account_cargo_reject BEFORE UPDATE ON cn100_world FOR EACH ROW SIGNAL SQLSTATE '45000' SET MESSAGE_TEXT='synthetic account cargo upgrade failure';");
                try{Reject(s,"last-ledger SQL failure cannot expand account capacity or consume4000 original crystals");}finally{Fault("DROP TRIGGER IF EXISTS audit_account_cargo_reject;");}
                var reopened=new CharStore(cfg,log,output);check(reopened.AccountCargoCapacity(s.Account!)==16&&QuestCollectionDrops.Held(reopened.FindCharacter(s.Selected!.Id)!,3037)==4000,"independent reopening sees the unchanged original capacity and material sources after failure");
                Send(s,306,[]);check(Ack(s,306)&&store.AccountCargoCapacity(s.Account!)==24&&QuestCollectionDrops.Held(s.Selected!,3037)==0,"the unchanged native upgrade retries exactly one real account stage after SQL recovery");
            });
            test("two actual characters cannot purchase the same original material stage concurrently",()=>{
                var a=Role();Prepare16(a);var b=Role(a.Account,1);Materials(a);Materials(b);var beforeA=a.Selected!;var beforeB=b.Selected!;
                var plans=new[]{Task.Run(()=>store.UpgradeAccountCargo(beforeA)),Task.Run(()=>store.UpgradeAccountCargo(beforeB))};Task.WaitAll(plans);
                check(plans.Count(p=>p.Result!=null)==1&&store.AccountCargoCapacity(a.Account!)==24,"one actual shared capacity stage accepts one concurrent upgrade across both characters");
                a.Selected=store.FindCharacter(beforeA.Id)!;b.Selected=store.FindCharacter(beforeB.Id)!;
                check(QuestCollectionDrops.Held(a.Selected!,3037)+QuestCollectionDrops.Held(b.Selected!,3037)==4000,"the losing actual character retains all original upgrade materials");
                var reopened=new CharStore(cfg,log,output);check(reopened.AccountCargoCapacity(a.Account!)==24&&reopened.FindCharacter(beforeA.Id)!.StateJson==a.Selected.StateJson&&reopened.FindCharacter(beforeB.Id)!.StateJson==b.Selected.StateJson,"one concurrent account upgrade and both exact character inventories survive reopening");
            });
        }
        finally{foreach(var s in people)online.TryRemove(s.Selected!.Id,out _);}
    }
}
