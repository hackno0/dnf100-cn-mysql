using System.Collections.Concurrent;
using System.Diagnostics;
using System.Reflection;
using System.Text.Json;
using System.Text.Json.Nodes;
using FreshRoot;
using MySqlConnector;

internal static class ExpertEnchantAuditCases
{
    internal static void Run(AppConfig cfg,CharStore store,FileLog log,string output,GameServer game,
        ConcurrentDictionary<int,GameSession> online,Action<string,Action> test,Action<bool,string> check,
        Func<GameSession,ushort,byte[],Task> dispatch,Func<GameSession,List<(byte Class,ushort Op,byte[] Body)>> frames)
    {
        string suffix=Guid.NewGuid().ToString("N")[..8];var created=new List<GameSession>();
        var commit=typeof(CharStore).GetMethod("CommitCharacterState",BindingFlags.NonPublic|BindingFlags.Instance,null,[typeof(CharRow),typeof(string)],null)!;
        var enchant=typeof(CharStore).GetMethod("EnchantBagEquipment",BindingFlags.NonPublic|BindingFlags.Instance)!;
        void Seed(GameSession s,Action<JsonObject> edit){var root=JsonNode.Parse(s.Selected!.StateJson)!.AsObject();edit(root);s.Selected=(CharRow)commit.Invoke(store,[s.Selected,root.ToJsonString()])!;}
        void Send(GameSession s,ushort op,byte[] body){((MemoryStream)s.Stream!).SetLength(0);dispatch(s,op,body).GetAwaiter().GetResult();}
        bool Ack(GameSession s,ushort op)=>frames(s).Last(f=>f.Class==1&&f.Op==op).Body[0]==1;
        long Held(GameSession s,long item)=>CharStore.GetInventory(s.Selected!).Where(i=>i.ItemId==item).Sum(i=>i.Count);
        int Add(GameSession s,long item,int count=1){var added=store.AddInventoryItem(s.Account!,s.Selected!.Id,item,count);s.Selected=added.Row!;return added.Slot;}
        void Quest(GameSession s,ushort op,ushort id){var b=new byte[op==31?4:6];b[0]=(byte)op;BitConverter.GetBytes(id).CopyTo(b,2);if(op==34)BitConverter.GetBytes(ushort.MaxValue).CopyTo(b,4);Send(s,op,b);}
        GameSession Role(string tag)
        {
            string account="ench"+tag+suffix;store.CreateAccount(account,"synthetic-enchant-only");
            var row=store.CreateCharacter(account,"附"+tag+suffix,0,0,0)!;row=store.SetLevel(account,row.Id,100)!;
            var s=new GameSession{Authed=true,Account=account,Selected=row,Stream=new MemoryStream(),Phase="Town",Town=40,Area=0,GamePort=10019};
            created.Add(s);online.TryAdd(row.Id,s);Add(s,3037,100);Quest(s,31,2702);Quest(s,34,2702);
            check(Ack(s,34)&&CharStore.GetSkills(s.Selected!).ContainsKey(191),"native 2702 hand-in actually enrolls and grants the enchanter skill");
            return s;
        }
        static byte[] Request(GameSession s,int card,int gear)
        {
            var body=new byte[13];BitConverter.GetBytes((ushort)s.Selected!.Id).CopyTo(body,0);
            BitConverter.GetBytes(10015129).CopyTo(body,2);body[6]=2;
            BitConverter.GetBytes((ushort)card).CopyTo(body,8);BitConverter.GetBytes((ushort)gear).CopyTo(body,11);return body;
        }
        int Gear(GameSession s,uint previous=0,byte stage=0)
        {
            int slot=Add(s,101011021);check(EquipmentMetadata.WornSlot(101011021)==11,"fixture uses a real original weapon compatible with the selected card");
            Seed(s,r=>{
                var values=(r["equipment_craft"]??=new JsonObject()).AsObject();
                values[slot.ToString()]=JsonSerializer.SerializeToNode(new CharStore.CraftState(101011021,Type:3,Value:11,Upgrade:10,Quality:543210,Emblems:[1001,1002],EnchantCard:previous,EnchantStage:stage,Forge:2));
                values[slot.ToString()]!["audit_extension"]=17;
            });return slot;
        }
        CharStore.CraftState Craft(GameSession s,int slot)=>CharStore.GetCraftState(s.Selected!)[slot];
        void Materials(GameSession s){Add(s,3227,5);Add(s,3166,20);}
        void Unchanged(GameSession s,byte[] body,string label)
        {
            var before=s.Selected!;Send(s,593,body);
            check(!Ack(s,593)&&s.Selected!.StateJson==before.StateJson&&store.FindCharacter(before.Id)!.StateJson==before.StateJson,label);
        }
        void Fault(string sql)
        {
            string database=new MySqlConnectionStringBuilder(MySqlNativeStorage.Connection(cfg)).Database;
            var info=new ProcessStartInfo("docker"){UseShellExecute=false,CreateNoWindow=true,RedirectStandardInput=true,RedirectStandardOutput=true,RedirectStandardError=true};
            foreach(string part in new[]{"exec","-i","dnf100-stage1-mysql","sh","-c","MYSQL_PWD=\"$MYSQL_ROOT_PASSWORD\" exec mysql -uroot "+database})info.ArgumentList.Add(part);
            using var child=Process.Start(info)!;child.StandardInput.WriteLine(sql);child.StandardInput.Close();child.StandardOutput.ReadToEnd();child.StandardError.ReadToEnd();
            if(!child.WaitForExit(20000)||child.ExitCode!=0)throw new InvalidOperationException("Owned enchant fault setup failed");
        }
        try
        {
            test("the original enchanter apprenticeship finishes through a real successful C593",()=>{
                var s=Role("a");Quest(s,31,11007);Quest(s,33,11007);Quest(s,34,11007);
                check(Ack(s,34)&&Held(s,2600482)==1,"native Abello introduction grants its actual starter extractor");
                Add(s,3227);Quest(s,31,11019);Quest(s,34,11019);check(Ack(s,34),"original material lesson can actually hand in");
                Quest(s,31,11009);check(Ack(s,31)&&CharStore.QuestRemaining(s.Selected!,11009)!=0,"enchant lesson waits for an actual enchant");
                int target=Gear(s),card=Add(s,3624);Materials(s);Send(s,593,Request(s,card,target));
                check(Ack(s,593)&&Craft(s,target) is {EnchantCard:3624,EnchantStage:0}&&CharStore.QuestRemaining(s.Selected!,11009)==0,
                    "real first enchant updates the equipment and the accepted lesson together");
                Quest(s,34,11009);check(Ack(s,34)&&CharStore.GetCompletedQuests(s.Selected!).Contains(11009u),"original successful-enchant lesson completes without a GM flag");
            });
            test("a new original card replaces the existing upgraded enchant while retaining its physical equipment",()=>{
                var s=Role("b");int target=Gear(s,3624,1),other=Add(s,100160672),card=Add(s,3629);Materials(s);var before=s.Selected!;
                var old=Craft(s,target);int gold=CharStore.GetGold(before);Send(s,593,Request(s,card,target));
                check(Ack(s,593),"C593 accepts a compatible replacement on already enchanted equipment");
                var after=Craft(s,target);
                check(JsonSerializer.Serialize(after with {EnchantCard=old.EnchantCard,EnchantStage=old.EnchantStage})==JsonSerializer.Serialize(old)&&after is {EnchantCard:3629,EnchantStage:0},
                    "only the old enchant and its upgrade stage are replaced");
                check(JsonNode.Parse(s.Selected!.StateJson)!["equipment_craft"]![target.ToString()]!["audit_extension"]!.GetValue<int>()==17&&
                    CharStore.GetInventory(s.Selected!).Any(i=>i.Slot==other&&i.ItemId==100160672),"unknown instance metadata and other gear survive replacement");
                check(Held(s,3629)==0&&Held(s,3227)==0&&Held(s,3166)==0&&CharStore.GetGold(s.Selected!)==gold&&
                    JsonNode.Parse(s.Selected!.StateJson)!["expert_job"]!["durability"]!.GetValue<int>()==299,"one card original materials and one machine use commit without an invented gold fee");
                check(new CharStore(cfg,log,output).FindCharacter(before.Id)!.StateJson==s.Selected.StateJson,"the complete replacement and original equipment persist across MySQL reopening");
                Unchanged(s,Request(s,card,target),"repeating the consumed-source request cannot spend or change equipment again");
            });
            test("the native two-input enchant accepts either selected order",()=>{
                var s=Role("c");int target=Gear(s,3624),card=Add(s,3629);Materials(s);
                Send(s,593,Request(s,target,card));check(Ack(s,593)&&Craft(s,target).EnchantCard==3629,"native equipment-first selection replaces the same compatible enchant");
            });
            test("replacement still rejects locked sources wrong parts and unavailable machine uses",()=>{
                var s=Role("d");int target=Gear(s,3624,1),card=Add(s,3629);Materials(s);byte[] body=Request(s,card,target);
                Seed(s,r=>r["inventory_locks"]=new JsonObject{[card.ToString()]=true});Unchanged(s,body,"locked selected card keeps the old enchant and all materials");
                Seed(s,r=>{r.Remove("inventory_locks");r["inventory_locks"]=new JsonObject{[target.ToString()]=true};});Unchanged(s,body,"locked equipment keeps its previous enchant");
                Seed(s,r=>{r.Remove("inventory_locks");r["expert_job"]!["durability"]=0;});Unchanged(s,body,"zero machine durability cannot apply a replacement");
                Seed(s,r=>r["expert_job"]!["durability"]=300);int wrong=Add(s,3619);Unchanged(s,Request(s,wrong,target),"an original shoulder card cannot overwrite a weapon enchant");
            });
            test("SQL failure rolls back replacement and permits the unchanged native request to retry",()=>{
                var s=Role("e");int target=Gear(s,3624,1),card=Add(s,3629);Materials(s);byte[] body=Request(s,card,target);var before=s.Selected!;
                Fault("CREATE TRIGGER audit_enchant_reject BEFORE UPDATE ON cn100_world FOR EACH ROW SIGNAL SQLSTATE '45000' SET MESSAGE_TEXT='synthetic enchant failure';");
                try{Unchanged(s,body,"last-ledger SQL rejection retains the old enchant card and costs");}
                finally{Fault("DROP TRIGGER IF EXISTS audit_enchant_reject;");}
                check(new CharStore(cfg,log,output).FindCharacter(before.Id)!.StateJson==before.StateJson,"reopening after rejection sees no partial enchant");
                Send(s,593,body);check(Ack(s,593)&&Craft(s,target).EnchantCard==3629&&Held(s,3629)==0,"the exact native request succeeds once after MySQL recovers");
            });
            test("two replacement plans against one saved source cannot consume or grant twice",()=>{
                var s=Role("f");int target=Gear(s,3624,1),card=Add(s,3629,2);Materials(s);Add(s,3227,5);Add(s,3166,20);var before=s.Selected!;
                var tasks=Enumerable.Range(0,2).Select(_=>Task.Run(()=>((CharRow? Row,uint Card))enchant.Invoke(store,[before,10015129,(ushort)card,(ushort)target])!)).ToArray();
                Task.WaitAll(tasks);check(tasks.Count(t=>t.Result.Row!=null)==1,"one original snapshot commits exactly one replacement");s.Selected=store.FindCharacter(before.Id)!;
                check(Craft(s,target).EnchantCard==3629&&Held(s,3629)==1&&Held(s,3227)==5&&Held(s,3166)==20&&
                    JsonNode.Parse(s.Selected.StateJson)!["expert_job"]!["durability"]!.GetValue<int>()==299,"concurrent stale plan preserves the spare card materials and machine use");
                check(new CharStore(cfg,log,output).FindCharacter(before.Id)!.StateJson==s.Selected.StateJson,"concurrent replacement remains one durable result");
            });
        }
        finally{foreach(var s in created)online.TryRemove(s.Selected!.Id,out _);}
    }
}
