using System.Collections.Concurrent;
using System.Diagnostics;
using System.Reflection;
using System.Text.Json;
using System.Text.Json.Nodes;
using FreshRoot;
using MySqlConnector;

internal static class PetBeadAuditCases
{
    internal static void Run(AppConfig cfg,CharStore store,FileLog log,string output,GameServer game,
        ConcurrentDictionary<int,GameSession> online,Action<string,Action> test,Action<bool,string> check,
        Func<GameSession,ushort,byte[],Task> dispatch,Func<GameSession,List<(byte Class,ushort Op,byte[] Body)>> frames)
    {
        string suffix=Guid.NewGuid().ToString("N")[..8],account="petbead"+suffix;store.CreateAccount(account,"synthetic-pet-bead-only");var row=store.CreateCharacter(account,"珠"+suffix,0,0,0)!;row=store.SetLevel(account,row.Id,100)!;
        var s=new GameSession{Authed=true,Account=account,Selected=row,Stream=new MemoryStream(),Phase="Town",Town=38,Area=1,GamePort=10019};online.TryAdd(row.Id,s);
        var commit=typeof(CharStore).GetMethod("CommitCharacterState",BindingFlags.NonPublic|BindingFlags.Instance,null,[typeof(CharRow),typeof(string)],null)!;
        var forms=(Dictionary<uint,PetProgress.Form>)typeof(PetProgress).GetField("Forms",BindingFlags.NonPublic|BindingFlags.Static)!.GetValue(null)!;
        uint pet=forms.First(p=>!p.Value.Egg&&p.Value.Start>0&&!ModCatalog.Data.Pets.ContainsKey(p.Key)).Key;
        void Seed(Action<JsonObject> edit){var root=JsonNode.Parse(s.Selected!.StateJson)!.AsObject();edit(root);s.Selected=(CharRow)commit.Invoke(store,[s.Selected,root.ToJsonString()])!;}
        int Prepare(long bead,uint target=0,bool worn=false)
        {
            if(target==0)target=pet;Seed(r=>{r["inventory"]=new JsonArray();r["pet_inventory"]=JsonSerializer.SerializeToNode(new[]{PetProgress.New(worn?1000:0,target,10001),PetProgress.New(1,pet,10002)});
                foreach(string k in new[]{"inventory_locks","sort_lock"})r.Remove(k);});var added=store.AddInventoryItem(account,row.Id,bead,2);s.Selected=added.Row!;return added.Slot;
        }
        static byte[] Request(int source,bool worn=false)=>[0,..BitConverter.GetBytes((ushort)source),(byte)(worn?3:7),..BitConverter.GetBytes((ushort)(worn?26:0)),0,0,0,0];
        void Send(byte[] body){((MemoryStream)s.Stream!).SetLength(0);dispatch(s,272,body).GetAwaiter().GetResult();}
        bool Ack()=>frames(s).Last(f=>f.Class==1&&f.Op==272).Body[0]==1;
        void Reject(byte[] body,string label){var before=s.Selected!;Send(body);check(!Ack()&&s.Selected!.StateJson==before.StateJson&&new CharStore(cfg,log,output).FindCharacter(row.Id)!.StateJson==before.StateJson,label);}
        void Fault(string sql)
        {
            string db=new MySqlConnectionStringBuilder(MySqlNativeStorage.Connection(cfg)).Database;var info=new ProcessStartInfo("docker"){UseShellExecute=false,CreateNoWindow=true,RedirectStandardInput=true,RedirectStandardOutput=true,RedirectStandardError=true};
            foreach(string p in new[]{"exec","-i","dnf100-stage1-mysql","sh","-c","MYSQL_PWD=\"$MYSQL_ROOT_PASSWORD\" exec mysql -uroot "+db})info.ArgumentList.Add(p);
            using var child=Process.Start(info)!;child.StandardInput.WriteLine(sql);child.StandardInput.Close();child.StandardOutput.ReadToEnd();child.StandardError.ReadToEnd();
            if(!child.WaitForExit(20000)||child.ExitCode!=0)throw new InvalidOperationException("Owned pet-bead fault setup failed");
        }
        try
        {
            test("the selected original pet bead must occupy one real compatible source position",()=>{
                int source=Prepare(490710844);int wrong=CharStore.BagRange(s.Selected!,490710844).Start==121?65:121;
                Seed(r=>{var bag=r["inventory"]!.AsArray();bag.Single(v=>v![0]!.GetValue<int>()==source)![0]=wrong;});Reject(Request(wrong),"an original pet bead in the wrong inventory category cannot be consumed");
                source=Prepare(490710844);Seed(r=>r["inventory"]!.AsArray().Add(new JsonArray(source,490710844,2)));Reject(Request(source),"duplicate selected bead sources cannot be consumed or normalized silently");
            });
            test("a duplicate actual creature position is rejected without terminating its native enchant request",()=>{
                int source=Prepare(490710844);Seed(r=>r["pet_inventory"]!.AsArray().Add(JsonSerializer.SerializeToNode(PetProgress.New(0,pet,10003))));
                Reject(Request(source),"duplicate original creature positions keep every pet bead and source intact");
            });
            test("every declared original pet bead applies its original card and costs to one actual creature",()=>{
                foreach(var (bead,rule) in PetBeads.Rules.Value)
                {
                    uint target=rule.Targets.Length>0?(uint)rule.Targets[0]:pet;int source=Prepare(bead,target);
                    foreach(var cost in rule.Materials){var added=store.AddInventoryItem(account,row.Id,cost.Item,cost.Count);s.Selected=added.Row!;}
                    var before=PetInventory.Read(s.Selected!).Single(p=>p.Slot==0);var other=PetInventory.Read(s.Selected!).Single(p=>p.Slot==1);Send(Request(source));
                    check(Ack(),$"declared original pet bead {bead} accepts its real target and materials");var after=PetInventory.Read(s.Selected!).Single(p=>p.Slot==0);
                    check(after with{EnchantCard=before.EnchantCard,EnchantStage=before.EnchantStage}==before&&after.EnchantCard==rule.Card&&after.EnchantStage==0&&PetInventory.Read(s.Selected!).Single(p=>p.Slot==1)==other,
                        $"original pet bead {bead} changes only the selected pet's enchant fields");
                    check(CharStore.GetInventory(s.Selected!).Where(i=>i.ItemId==bead).Sum(i=>i.Count)==1&&new CharStore(cfg,log,output).FindCharacter(row.Id)!.StateJson==s.Selected.StateJson,
                        $"original pet bead {bead} consumes one source and persists its complete real creature state");Reject(Request(source),$"original pet bead {bead} repeated same enchant keeps the spare source");
                }
            });
            test("the original worn creature can replace a previous enchant without changing its identity",()=>{
                int source=Prepare(490710844,worn:true);Send(Request(source,true));check(Ack(),"native actor position26 accepts its original selected bead");
                var added=store.AddInventoryItem(account,row.Id,490710845,2);s.Selected=added.Row!;source=added.Slot;var old=PetInventory.Read(s.Selected!).Single(p=>p.Slot==1000);Send(Request(source,true));
                check(Ack()&&PetInventory.Read(s.Selected!).Single(p=>p.Slot==1000) with{EnchantCard=old.EnchantCard,EnchantStage=old.EnchantStage}==old,
                    "a second original card replaces only the worn pet's previous enchant");
            });
            test("pet bead SQL failure and concurrent source snapshots keep one actual durable consumption",()=>{
                int source=Prepare(490710844);Seed(r=>r["inventory_locks"]=new JsonObject{[source.ToString()]=true});Reject(Request(source),"a locked actual bead is retained");Seed(r=>r.Remove("inventory_locks"));
                Fault("CREATE TRIGGER audit_pet_bead_reject BEFORE UPDATE ON cn100_world FOR EACH ROW SIGNAL SQLSTATE '45000' SET MESSAGE_TEXT='synthetic pet bead failure';");
                try{Reject(Request(source),"last-ledger failure retains original pet enchant and bead");}finally{Fault("DROP TRIGGER IF EXISTS audit_pet_bead_reject;");}
                Send(Request(source));check(Ack(),"the unchanged native bead request succeeds once after SQL recovery");source=Prepare(490710844);int selectedSource=source;var before=s.Selected!;
                var tasks=Enumerable.Range(0,2).Select(n=>Task.Run(()=>store.EnchantPet(before,(ushort)selectedSource,7,0,0))).ToArray();Task.WaitAll(tasks);
                check(tasks.Count(t=>t.Result!=null)==1,"one original pet source accepts one concurrent enchant plan");s.Selected=store.FindCharacter(row.Id)!;
                check(CharStore.GetInventory(s.Selected!).Where(i=>i.ItemId==490710844).Sum(i=>i.Count)==1&&new CharStore(cfg,log,output).FindCharacter(row.Id)!.StateJson==s.Selected.StateJson,"concurrent pet enchant leaves the unused spare source and one durable result");
            });
        }
        finally{online.TryRemove(row.Id,out _);}
    }
}
