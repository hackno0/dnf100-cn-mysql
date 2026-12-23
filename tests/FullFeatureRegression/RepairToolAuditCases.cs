using System.Collections.Concurrent;
using System.Diagnostics;
using System.Reflection;
using System.Text.Json;
using System.Text.Json.Nodes;
using FreshRoot;
using MySqlConnector;

internal static class RepairToolAuditCases
{
    internal static void Run(AppConfig cfg,CharStore store,FileLog log,string output,GameServer game,
        ConcurrentDictionary<int,GameSession> online,Action<string,Action> test,Action<bool,string> check,
        Func<GameSession,ushort,byte[],Task> dispatch,Func<GameSession,List<(byte Class,ushort Op,byte[] Body)>> frames)
    {
        string suffix=Guid.NewGuid().ToString("N")[..8],account="repairtool"+suffix;store.CreateAccount(account,"synthetic-repair-tool-only");var row=store.CreateCharacter(account,"修"+suffix,0,0,0)!;row=store.SetLevel(account,row.Id,100)!;
        var s=new GameSession{Authed=true,Account=account,Selected=row,Stream=new MemoryStream(),Phase="Town",Town=38,Area=1,GamePort=10019};online.TryAdd(row.Id,s);
        var commit=typeof(CharStore).GetMethod("CommitCharacterState",BindingFlags.NonPublic|BindingFlags.Instance,null,[typeof(CharRow),typeof(string)],null)!;
        void Seed(Action<JsonObject> edit){var root=JsonNode.Parse(s.Selected!.StateJson)!.AsObject();edit(root);s.Selected=(CharRow)commit.Invoke(store,[s.Selected,root.ToJsonString()])!;}
        (int Source,int Target) Prepare(long tool)
        {
            s.Phase="Town";s.DungeonId=s.MapId=0;Seed(r=>{r["inventory"]=new JsonArray();foreach(string k in new[]{"inventory_locks","sort_lock","equipment_lock"})r.Remove(k);});
            var added=store.AddInventoryItem(account,row.Id,101011021,1);s.Selected=added.Row!;int target=added.Slot;added=store.AddInventoryItem(account,row.Id,tool,2);s.Selected=added.Row!;int source=added.Slot;
            s.Selected=store.SetDurability(account,row.Id,target,1)!;Seed(r=>(r["equipment_craft"]??=new JsonObject())[target.ToString()]=JsonSerializer.SerializeToNode(new CharStore.CraftState(101011021,Type:3,Value:11,Upgrade:10,Quality:543210,EnchantCard:3624,EnchantStage:1,Forge:3)));
            return(source,target);
        }
        static byte[] Request(int source,int target,bool worn=false){var b=new byte[8];b[0]=(byte)(worn?3:0);BitConverter.GetBytes((ushort)target).CopyTo(b,1);BitConverter.GetBytes((ushort)source).CopyTo(b,3);return b;}
        void Send(byte[] b){((MemoryStream)s.Stream!).SetLength(0);dispatch(s,23,b).GetAwaiter().GetResult();}
        bool Ack()=>frames(s).Last(f=>f.Class==1&&f.Op==23).Body[0]==1;
        long Held(long item)=>CharStore.GetInventory(s.Selected!).Where(i=>i.ItemId==item).Sum(i=>i.Count);
        void Reject(byte[] body,string label){var before=s.Selected!;Send(body);check(!Ack()&&s.Selected!.StateJson==before.StateJson&&new CharStore(cfg,log,output).FindCharacter(row.Id)!.StateJson==before.StateJson,label);}
        void Fault(string sql){string db=new MySqlConnectionStringBuilder(MySqlNativeStorage.Connection(cfg)).Database;var p=new ProcessStartInfo("docker"){UseShellExecute=false,CreateNoWindow=true,RedirectStandardInput=true,RedirectStandardOutput=true,RedirectStandardError=true};
            foreach(string a in new[]{"exec","-i","dnf100-stage1-mysql","sh","-c","MYSQL_PWD=\"$MYSQL_ROOT_PASSWORD\" exec mysql -uroot "+db})p.ArgumentList.Add(a);
            using var child=Process.Start(p)!;child.StandardInput.WriteLine(sql);child.StandardInput.Close();child.StandardOutput.ReadToEnd();child.StandardError.ReadToEnd();if(!child.WaitForExit(20000)||child.ExitCode!=0)throw new InvalidOperationException("Owned repair-tool fault setup failed");}
        try
        {
            test("the original normal repair coupon restores one actual bag instance without paying gold or altering craft",()=>{
                var (source,target)=Prepare(10162253);var before=s.Selected!;Send(Request(source,target));
                check(Ack()&&CharStore.GetDurabilityFor(s.Selected!,101011021,target)==RepairCatalog.MaxDurability(101011021)&&Held(10162253)==1,"one original normal coupon restores only the selected item's actual maximum durability");
                check(CharStore.GetGold(s.Selected!)==CharStore.GetGold(before)&&JsonSerializer.Serialize(CharStore.GetCraftState(s.Selected!))==JsonSerializer.Serialize(CharStore.GetCraftState(before)),"a coupon neither charges normal gold nor changes amplification forging enchant or quality");
                check(new CharStore(cfg,log,output).FindCharacter(row.Id)!.StateJson==s.Selected.StateJson,"the actual normal coupon and repaired instance survive MySQL reopen");Reject(Request(source,target),"a fully repaired item cannot waste the spare normal coupon");
            });
            test("the original dungeon-only coupon retains its actual dungeon4000 restriction",()=>{
                var (source,target)=Prepare(10093456);Reject(Request(source,target),"the special original coupon is retained in town");s.Phase="Dungeon";s.DungeonId=3;s.MapId=58548;Reject(Request(source,target),"another real dungeon cannot consume the dungeon4000 coupon");
                s.DungeonId=4000;s.MapId=11211;Send(Request(source,target));check(Ack()&&Held(10093456)==1&&CharStore.GetDurabilityFor(s.Selected!,101011021,target)==RepairCatalog.MaxDurability(101011021),"the original special coupon repairs at its actual permitted native dungeon");
            });
            test("the original worn actor slot repairs its own canonical instance only",()=>{
                var (source,target)=Prepare(10162253);var weapon=CharStore.GetEquipment(s.Selected!).Single(e=>e.EquipSlot==11);int key=65536+11;
                s.Selected=store.SetDurability(account,row.Id,key,1)!;var before=s.Selected!;Send(Request(source,CharStore.ActorSlotForEquipSlot(11),true));
                check(Ack()&&CharStore.GetDurabilityFor(s.Selected!,(int)weapon.ItemId,key)==RepairCatalog.MaxDurability((int)weapon.ItemId)&&CharStore.GetDurabilityFor(s.Selected!,101011021,target)==1,
                    "the native worn actor repairs its own physical weapon and leaves the damaged bag item alone");
                check(Held(10162253)==1&&CharStore.GetGold(s.Selected!)==CharStore.GetGold(before)&&new CharStore(cfg,log,output).FindCharacter(row.Id)!.StateJson==s.Selected.StateJson,"worn coupon payment and canonical durability are one durable no-gold result");
            });
            test("locked duplicate and wrong-position repair sources preserve their selected instances",()=>{
                var (source,target)=Prepare(10162253);Seed(r=>r["inventory_locks"]=new JsonObject{[target.ToString()]=true});Reject(Request(source,target),"locked target rejects the entire coupon repair");
                (source,target)=Prepare(10162253);Seed(r=>r["inventory_locks"]=new JsonObject{[source.ToString()]=true});Reject(Request(source,target),"locked original coupon is retained");
                (source,target)=Prepare(10162253);Seed(r=>r["inventory"]!.AsArray().Single(a=>a![0]!.GetValue<int>()==source)![0]=121);Reject(Request(121,target),"wrong inventory category cannot supply a repair coupon");
                (source,target)=Prepare(10162253);Seed(r=>r["inventory"]!.AsArray().Add(new JsonArray(source,10162253,1)));Reject(Request(source,target),"duplicate actual coupon positions are rejected before payment");
            });
            test("coupon repair SQL failure and concurrent snapshots preserve one actual payment",()=>{
                var (source,target)=Prepare(10162253);byte[] request=Request(source,target);Fault("CREATE TRIGGER audit_repair_coupon_reject BEFORE UPDATE ON cn100_world FOR EACH ROW SIGNAL SQLSTATE '45000' SET MESSAGE_TEXT='synthetic repair coupon failure';");
                try{Reject(request,"last-ledger SQL failure keeps the coupon and damaged actual equipment");}finally{Fault("DROP TRIGGER IF EXISTS audit_repair_coupon_reject;");}
                Send(request);check(Ack()&&Held(10162253)==1,"the same original repair request succeeds once after storage recovery");
                (source,target)=Prepare(10162253);var before=s.Selected!;int selectedSource=source,selectedTarget=target;
                var tasks=Enumerable.Range(0,2).Select(n=>Task.Run(()=>store.RepairWithTool(before,0,(ushort)selectedTarget,(ushort)selectedSource,"Town",0))).ToArray();Task.WaitAll(tasks);
                check(tasks.Count(t=>t.Result!=null)==1,"one damaged original snapshot accepts exactly one concurrent coupon payment");s.Selected=store.FindCharacter(row.Id)!;
                check(Held(10162253)==1&&CharStore.GetDurabilityFor(s.Selected!,101011021,target)==RepairCatalog.MaxDurability(101011021)&&new CharStore(cfg,log,output).FindCharacter(row.Id)!.StateJson==s.Selected.StateJson,"concurrent coupon requests preserve one complete repaired instance and the unspent coupon");
            });
        }
        finally{online.TryRemove(row.Id,out _);}
    }
}
