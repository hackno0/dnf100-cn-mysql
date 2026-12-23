using System.Collections.Concurrent;
using System.Diagnostics;
using System.IO.Compression;
using System.Reflection;
using System.Text.Json;
using System.Text.Json.Nodes;
using FreshRoot;
using MySqlConnector;

internal static class PurgatoryFlowAuditCases
{
    internal static void Run(AppConfig cfg,CharStore store,FileLog log,string output,GameServer game,
        ConcurrentDictionary<int,GameSession> online,Action<string,Action> test,Action<bool,string> check,
        Func<GameSession,ushort,byte[],Task> dispatch,Func<GameSession,List<(byte Class,ushort Op,byte[] Body)>> frames,bool services=false)
    {
        string suffix=Guid.NewGuid().ToString("N")[..8],account="purga"+suffix;store.CreateAccount(account,"synthetic-native-purgatory");var row=store.CreateCharacter(account,"遴"+suffix,0,0,1)!;row=store.SetLevel(account,row.Id,100)!;
        var s=new GameSession{Authed=true,Account=account,Selected=row,Stream=new MemoryStream(),Phase="Town",Town=85,Area=1,GamePort=10019};online.TryAdd(row.Id,s);
        var commit=typeof(CharStore).GetMethod("CommitCharacterState",BindingFlags.NonPublic|BindingFlags.Instance,null,[typeof(CharRow),typeof(string)],null)!;
        using var raw=typeof(EquipmentMetadata).Assembly.GetManifestResourceStream("FreshRoot.equipment-meta.json.gz")!;using var gz=new GZipStream(raw,CompressionMode.Decompress);var metadata=JsonSerializer.Deserialize<Dictionary<int,int[]>>(gz)!;
        var eligible=metadata.Keys.Where(item=>PurgatoryOptions.Find(item)!=null&&EquipmentMetadata.Level(item)==100&&EquipmentMetadata.Rarity(item) is 4 or 6 or 7&&
            !PcRoomRental.IsRental(item)&&!PrivilegeRentals.Contains(item)).Order().ToArray();
        const uint gear=101011025;const ushort actor=12;const int key=65547;
        void Seed(Action<JsonObject> edit){var root=JsonNode.Parse(s.Selected!.StateJson)!.AsObject();edit(root);s.Selected=(CharRow)commit.Invoke(store,[s.Selected,root.ToJsonString()])!;}
        void Prepare()
        {
            s.Phase="Town";s.Town=85;s.Area=1;s.PendingChangeAbility=null;
            var equipment=Enumerable.Range(11,13).Where(part=>part!=17).Select(part=>new uint[]{(uint)part,part==11?gear:(uint)metadata.First(p=>p.Value[0]==6&&p.Value[1]==100&&EquipmentMetadata.WornSlot(p.Key)==part&&!PcRoomRental.IsRental(p.Key)&&!PrivilegeRentals.Contains(p.Key)).Key}).ToArray();
            Seed(r=>{r["equipment"]=JsonSerializer.SerializeToNode(equipment);r["inventory"]=new JsonArray();r["gold"]=10000000;r.Remove("change_ability");foreach(string k in new[]{"inventory_locks","sort_lock","equipment_lock"})r.Remove(k);
                (r["equipment_craft"]??=new JsonObject())[key.ToString()]=JsonSerializer.SerializeToNode(new CharStore.CraftState(gear,Upgrade:10,Quality:543210,EnchantCard:3624,EnchantStage:1,Forge:2));});
            foreach(var (item,count) in new(long,int)[]{(10319615,1000),(10319635,100)}){var add=store.AddInventoryItem(account,row.Id,item,count);s.Selected=add.Row!;}
            check(CharStore.HasPurgatorySet(s.Selected!),"the native preview fixture uses a real original full level100 epic equipment set");
        }
        static byte[] Roll()=>[3,..BitConverter.GetBytes(actor),..BitConverter.GetBytes(gear),0,0,0,0];
        static byte[] Confirm()=>[..BitConverter.GetBytes(actor),..BitConverter.GetBytes(gear)];
        void Send(GameSession player,ushort op,byte[] b){((MemoryStream)player.Stream!).SetLength(0);dispatch(player,op,b).GetAwaiter().GetResult();}
        bool Ack(GameSession player,ushort op)=>frames(player).Last(f=>f.Class==1&&f.Op==op).Body[0]==1;
        long Held(long item)=>CharStore.GetInventory(s.Selected!).Where(i=>i.ItemId==item).Sum(i=>i.Count);
        uint Preview()
        {
            var before=s.Selected!;long material=Held(10319615);Send(s,1854,Roll());var b=frames(s).Last(f=>f.Class==1&&f.Op==1854).Body;
            check(Ack(s,1854)&&b.Length==9&&PurgatoryOptions.Find(gear)!.Valid(BitConverter.ToUInt32(b,1)),"the original altar actually draws a valid native preview option");
            check(Held(10319615)==material-165&&CharStore.GetGold(s.Selected!)==CharStore.GetGold(before)-20000&&s.PendingChangeAbility is {} pending&&pending.Rolled==BitConverter.ToUInt32(b,1),"the preview pays165 original materials and20000 gold once and binds its real result to this connection");return BitConverter.ToUInt32(b,1);
        }
        void Fault(string sql){string db=new MySqlConnectionStringBuilder(MySqlNativeStorage.Connection(cfg)).Database;var p=new ProcessStartInfo("docker"){UseShellExecute=false,CreateNoWindow=true,RedirectStandardInput=true,RedirectStandardOutput=true,RedirectStandardError=true};
            foreach(string a in new[]{"exec","-i","dnf100-stage1-mysql","sh","-c","MYSQL_PWD=\"$MYSQL_ROOT_PASSWORD\" exec mysql -uroot "+db})p.ArgumentList.Add(a);
            using var child=Process.Start(p)!;child.StandardInput.WriteLine(sql);child.StandardInput.Close();child.StandardOutput.ReadToEnd();child.StandardError.ReadToEnd();if(!child.WaitForExit(20000)||child.ExitCode!=0)throw new InvalidOperationException("Owned native purgatory fault setup failed");}
        try
        {
            if(!services)
            {
            test("every original purgatory equipment definition can pay preview and apply its actual native option",()=>{
                var items=eligible;var observed=new List<object>();
                check(items.Length>=133,"the original preview catalog includes permanent and Eternal equipment plus texture variants");
                foreach(int item in items)
                {
                    Prepare();int part=EquipmentMetadata.WornSlot(item),targetKey=65536+part;ushort targetActor=(ushort)CharStore.ActorSlotForEquipSlot(part);var rule=PurgatoryOptions.Find(item)!;
                    Seed(r=>{var equipment=r["equipment"]!.AsArray();equipment.Single(v=>v![0]!.GetValue<int>()==part)![1]=item;
                        (r["equipment_craft"]??=new JsonObject())[targetKey.ToString()]=JsonSerializer.SerializeToNode(new CharStore.CraftState(item,Upgrade:10,Quality:543210,EnchantCard:3624,EnchantStage:1,Forge:2));});
                    var old=CharStore.GetCraftState(s.Selected!)[targetKey];byte[] roll=[3,..BitConverter.GetBytes(targetActor),..BitConverter.GetBytes((uint)item),0,0,0,0];Send(s,1854,roll);
                    var reply=frames(s).Last(f=>f.Class==1&&f.Op==1854).Body;check(Ack(s,1854)&&rule.Valid(BitConverter.ToUInt32(reply,1))&&Held(10319615)==835&&CharStore.GetGold(s.Selected!)==9980000,
                        $"original purgatory item {item} pays one exact preview and draws only its own option family");uint rolled=BitConverter.ToUInt32(reply,1);
                    Send(s,1855,[..BitConverter.GetBytes(targetActor),..BitConverter.GetBytes((uint)item)]);
                    check(Ack(s,1855)&&CharStore.GetChangeAbility(s.Selected!)[targetKey]==new CharStore.ChangeAbilityState((uint)item,rolled)&&CharStore.GetCraftState(s.Selected!)[targetKey]==old,
                        $"original purgatory item {item} accepts its actual rolled option and preserves the original physical craft");
                    check(new CharStore(cfg,log,output).FindCharacter(row.Id)!.StateJson==s.Selected!.StateJson,$"original purgatory item {item} preview and accepted exact result survive MySQL reopening");observed.Add(new{item,part,family=rule.Type.ToString(),rolled});
                }
                File.WriteAllText(Path.Combine(output,"original-purgatory-flow-coverage.json"),JsonSerializer.Serialize(observed,new JsonSerializerOptions{WriteIndented=true}));
            });
            test("an actual paid purgatory preview accepts once and retains its original physical equipment",()=>{
                Prepare();var craft=CharStore.GetCraftState(s.Selected!)[key];uint rolled=Preview();var paid=s.Selected!;Send(s,1855,Confirm());
                check(Ack(s,1855)&&CharStore.GetChangeAbility(s.Selected!)[key]==new CharStore.ChangeAbilityState(gear,rolled)&&s.PendingChangeAbility==null,"the native confirmation applies exactly the previewed option and retires its one result");
                check(Held(10319615)==835&&CharStore.GetGold(s.Selected!)==CharStore.GetGold(paid)&&CharStore.GetCraftState(s.Selected!)[key]==craft,"confirmation charges no second fee and preserves original reinforcement forge quality and enchant");
                string saved=s.Selected!.StateJson;Send(s,1855,Confirm());check(!Ack(s,1855)&&s.Selected.StateJson==saved&&new CharStore(cfg,log,output).FindCharacter(row.Id)!.StateJson==saved,"the applied original preview cannot be confirmed twice and survives MySQL reopen");
            });
            test("failed preview payment creates neither a pending option nor a partial original fee",()=>{
                Prepare();var before=s.Selected!;Fault("CREATE TRIGGER audit_purgatory_preview_reject BEFORE UPDATE ON cn100_world FOR EACH ROW SIGNAL SQLSTATE '45000' SET MESSAGE_TEXT='synthetic purgatory preview failure';");
                try{Send(s,1854,Roll());check(!Ack(s,1854)&&s.PendingChangeAbility==null&&s.Selected!.StateJson==before.StateJson&&new CharStore(cfg,log,output).FindCharacter(row.Id)!.StateJson==before.StateJson,"last-ledger preview failure preserves the exact material gold and old equipment option");}
                finally{Fault("DROP TRIGGER IF EXISTS audit_purgatory_preview_reject;");}
                Preview();Send(s,1855,Confirm());check(Ack(s,1855),"the original preview and confirmation actually recover after payment storage resumes");
            });
            test("failed confirmation persistence retains the already paid original preview for the same native retry",()=>{
                Prepare();uint rolled=Preview();var paid=s.Selected!;Fault("CREATE TRIGGER audit_purgatory_confirm_reject BEFORE UPDATE ON cn100_world FOR EACH ROW SIGNAL SQLSTATE '45000' SET MESSAGE_TEXT='synthetic purgatory confirmation failure';");
                try{Send(s,1855,Confirm());check(!Ack(s,1855)&&s.Selected!.StateJson==paid.StateJson&&new CharStore(cfg,log,output).FindCharacter(row.Id)!.StateJson==paid.StateJson,"confirmation SQL rejection applies no partial new option and keeps the exact paid character");}
                finally{Fault("DROP TRIGGER IF EXISTS audit_purgatory_confirm_reject;");}
                Send(s,1855,Confirm());check(Ack(s,1855)&&CharStore.GetChangeAbility(s.Selected!)[key].Packed==rolled&&Held(10319615)==835&&CharStore.GetGold(s.Selected!)==CharStore.GetGold(paid),"the unchanged paid preview retries the same original rolled option without paying or rerolling again");
            });
            test("stale changed-character and other-connection confirmations cannot apply another original preview",()=>{
                Prepare();Preview();s.Selected=store.SetGold(account,row.Id,CharStore.GetGold(s.Selected!)+1)!;var before=s.Selected;Send(s,1855,Confirm());check(!Ack(s,1855)&&s.Selected.StateJson==before.StateJson&&!CharStore.GetChangeAbility(s.Selected).ContainsKey(key),"a changed expected character cannot apply an older paid snapshot");
                Prepare();uint rolled=Preview();before=s.Selected!;var stale=new GameSession{Authed=true,Account=account,Selected=before,Stream=new MemoryStream(),Phase="Town",Town=85,Area=1,GamePort=10019,PendingChangeAbility=s.PendingChangeAbility};
                Send(stale,1855,Confirm());check(!Ack(stale,1855)&&store.FindCharacter(row.Id)!.StateJson==before.StateJson,"a retired connection cannot apply even a copied preview to the real online role");Send(s,1855,Confirm());check(Ack(s,1855)&&CharStore.GetChangeAbility(s.Selected!)[key].Packed==rolled,"the actual owner keeps its own original paid preview after another connection was refused");
            });
            test("the complete serialized native command path retains and applies its paid purgatory result",()=>{
                Prepare();var method=typeof(GameServer).GetMethod("DispatchAsync",BindingFlags.NonPublic|BindingFlags.Instance)!;
                void Native(ushort op,byte[] b){((MemoryStream)s.Stream!).SetLength(0);((Task)method.Invoke(game,[s.Stream,s,"synthetic-native-purgatory",op,b])!).GetAwaiter().GetResult();}
                Native(1854,Roll());check(Ack(s,1854)&&s.PendingChangeAbility is {} pending&&pending.Row==s.Selected,"full native post-dispatch title service and state processing keep the actual paid preview snapshot usable");
                uint rolled=s.PendingChangeAbility!.Value.Rolled;Native(1855,Confirm());
                check(Ack(s,1855)&&CharStore.GetChangeAbility(s.Selected!)[key].Packed==rolled&&Held(10319615)==835&&CharStore.GetGold(s.Selected!)==9980000,"full native serialized confirmation applies the original paid option once without a second fee");
                check(new CharStore(cfg,log,output).FindCharacter(row.Id)!.StateJson==s.Selected.StateJson,"full serialized native purgatory confirmation keeps one durable result after MySQL reopening");
            });
            }
            else
            {
                void Equip(uint item,uint option=1)
                {
                    int part=EquipmentMetadata.WornSlot(item),canonical=65536+part;Seed(r=>{
                        r["equipment"]!.AsArray().Single(v=>v![0]!.GetValue<int>()==part)![1]=item;
                        (r["equipment_craft"]??=new JsonObject())[canonical.ToString()]=JsonSerializer.SerializeToNode(new CharStore.CraftState(item,Upgrade:10,Quality:543210,EnchantCard:3624,EnchantStage:1,Forge:2));
                        (r["change_ability"]??=new JsonObject())[canonical.ToString()]=new JsonArray(item,option);
                    });
                }
                bool ServiceAck(ushort op){var b=frames(s).Last(f=>f.Class==1&&f.Op==op).Body;return b.Length==5&&b[0]==1&&BitConverter.ToUInt32(b,1)==0;}
                void ServiceReject(ushort op,byte[] b,string label){var before=s.Selected!;Send(s,op,b);check(!ServiceAck(op)&&s.Selected!.StateJson==before.StateJson&&new CharStore(cfg,log,output).FindCharacter(row.Id)!.StateJson==before.StateJson,label);}
                test("all original purgatory equipment families use the real maximum-value service without losing instance data",()=>{
                    foreach(uint item in eligible.Select(i=>(uint)i))
                    {
                        Prepare();Equip(item);int part=EquipmentMetadata.WornSlot(item),canonical=65536+part;ushort actorSlot=(ushort)CharStore.ActorSlotForEquipSlot(part);var old=CharStore.GetCraftState(s.Selected!)[canonical];
                        byte[] body=[3,..BitConverter.GetBytes(actorSlot),..BitConverter.GetBytes(item),1,0,0,0];uint maximum=PurgatoryOptions.Find(item)!.Master(1);Send(s,1854,body);
                        check(Ack(s,1854)&&CharStore.GetChangeAbility(s.Selected!)[canonical].Packed==maximum&&Held(10319635)==87&&CharStore.GetGold(s.Selected!)==9700000&&s.PendingChangeAbility==null,
                            $"original purgatory maximum service {item} applies its actual family maximum for13 eyes and300000 gold");
                        check(CharStore.GetCraftState(s.Selected!)[canonical]==old&&new CharStore(cfg,log,output).FindCharacter(row.Id)!.StateJson==s.Selected.StateJson,$"original purgatory maximum service {item} retains every real instance craft and persists across reopening");
                        var before=s.Selected!;Send(s,1854,body);check(!Ack(s,1854)&&s.Selected!.StateJson==before.StateJson,$"already maximum original option {item} cannot waste another fee");
                    }
                });
                test("all original purgatory equipment transfers move one actual option from bag to the matching worn copy",()=>{
                    foreach(uint item in eligible.Select(i=>(uint)i))
                    {
                        Prepare();Equip(item,5);int part=EquipmentMetadata.WornSlot(item),canonical=65536+part;ushort actorSlot=(ushort)CharStore.ActorSlotForEquipSlot(part);
                        var add=store.AddInventoryItem(account,row.Id,item,1);s.Selected=add.Row!;int source=add.Slot;Seed(r=>(r["change_ability"]??=new JsonObject())[source.ToString()]=new JsonArray(item,1));
                        var old=CharStore.GetCraftState(s.Selected!)[canonical];byte[] body=[0,..BitConverter.GetBytes((ushort)source),3,..BitConverter.GetBytes(actorSlot)];Send(s,1924,body);
                        check(ServiceAck(1924)&&!CharStore.GetChangeAbility(s.Selected!).ContainsKey(source)&&CharStore.GetChangeAbility(s.Selected!)[canonical]==new CharStore.ChangeAbilityState(item,1),
                            $"original purgatory transfer {item} removes the actual donor's option and applies only that option to its worn receiver");
                        check(CharStore.GetGold(s.Selected!)==9900000&&Held(10319635)==100&&Held(10319615)==1000&&CharStore.GetCraftState(s.Selected!)[canonical]==old&&
                            CharStore.GetInventory(s.Selected!).Any(i=>i.Slot==source&&i.ItemId==item),$"original purgatory transfer {item} consumes100000 gold and retains both physical items and all craft");
                        check(new CharStore(cfg,log,output).FindCharacter(row.Id)!.StateJson==s.Selected.StateJson,$"original purgatory transfer {item} exact donor receiver and fee survive MySQL reopening");
                        ServiceReject(1924,body,$"the cleared original donor {item} cannot be charged or transferred a second time");
                    }
                });
                test("every replaceable original option family selects a same-rank effect at the original price",()=>{
                    foreach(uint item in eligible.Where(i=>PurgatoryOptions.Find(i)!.Type!=PurgatoryOptions.Family.Eternal).Select(i=>(uint)i))
                    {
                        Prepare();Equip(item);int part=EquipmentMetadata.WornSlot(item),canonical=65536+part;int source=CharStore.GetInventory(s.Selected!).Single(i=>i.ItemId==10319635).Slot;
                        byte[] body=[3,..BitConverter.GetBytes((ushort)CharStore.ActorSlotForEquipSlot(part)),..BitConverter.GetBytes((ushort)source),5];Send(s,1923,body);
                        check(ServiceAck(1923)&&CharStore.GetChangeAbility(s.Selected!)[canonical].Packed==5&&Held(10319635)==98&&CharStore.GetGold(s.Selected!)==9900000,$"original selectable purgatory effect {item} replaces only its same-rank effect for2 eyes and100000 gold");
                        ServiceReject(1923,body,$"selecting the same original effect {item} again cannot waste a payment");
                    }
                });
                test("original purgatory transfer SQL failure preserves its donor and receiver for an unchanged retry",()=>{
                    Prepare();Equip(gear,5);var add=store.AddInventoryItem(account,row.Id,gear,1);s.Selected=add.Row!;int source=add.Slot;Seed(r=>(r["change_ability"]??=new JsonObject())[source.ToString()]=new JsonArray(gear,1));
                    byte[] body=[0,..BitConverter.GetBytes((ushort)source),3,..BitConverter.GetBytes(actor)];Fault("CREATE TRIGGER audit_purgatory_transfer_reject BEFORE UPDATE ON cn100_world FOR EACH ROW SIGNAL SQLSTATE '45000' SET MESSAGE_TEXT='synthetic purgatory transfer failure';");
                    try{ServiceReject(1924,body,"last-ledger SQL rejection leaves both original options and the transfer fee untouched");}finally{Fault("DROP TRIGGER IF EXISTS audit_purgatory_transfer_reject;");}
                    Send(s,1924,body);check(ServiceAck(1924)&&CharStore.GetGold(s.Selected!)==9900000&&CharStore.GetChangeAbility(s.Selected!)[key].Packed==1&&!CharStore.GetChangeAbility(s.Selected!).ContainsKey(source),"the unchanged original donor/receiver transfer retries once after SQL recovery");
                });
                test("concurrent original maximum and transfer plans cannot spend one expected snapshot twice",()=>{
                    Prepare();Equip(gear);var before=s.Selected!;var target=CharStore.PurgatoryItem(before,3,actor)!;uint max=target.Rule.Master(target.Current);
                    var maxima=Enumerable.Range(0,2).Select(n=>Task.Run(()=>store.SavePurgatory(before,target,max,300000,10319635,13))).ToArray();Task.WaitAll(maxima);
                    check(maxima.Count(t=>t.Result!=null)==1,"one actual original option snapshot accepts exactly one concurrent maximum service");s.Selected=store.FindCharacter(row.Id)!;
                    check(Held(10319635)==87&&CharStore.GetGold(s.Selected)==9700000&&CharStore.GetChangeAbility(s.Selected)[key].Packed==max,"concurrent maximum service spends one original fee and saves one family maximum");
                    Prepare();Equip(gear,5);var added=store.AddInventoryItem(account,row.Id,gear,1);s.Selected=added.Row!;int source=added.Slot;Seed(r=>(r["change_ability"]??=new JsonObject())[source.ToString()]=new JsonArray(gear,1));before=s.Selected!;
                    target=CharStore.PurgatoryItem(before,3,actor)!;var donor=CharStore.PurgatoryItem(before,0,(ushort)source)!;
                    var transfers=Enumerable.Range(0,2).Select(n=>Task.Run(()=>store.SavePurgatory(before,target,donor.Current,100000,source:donor))).ToArray();Task.WaitAll(transfers);
                    check(transfers.Count(t=>t.Result!=null)==1,"one original donor/receiver snapshot accepts exactly one concurrent transfer");s.Selected=store.FindCharacter(row.Id)!;
                    check(CharStore.GetGold(s.Selected)==9900000&&CharStore.GetChangeAbility(s.Selected)[key].Packed==1&&!CharStore.GetChangeAbility(s.Selected).ContainsKey(source)&&
                        new CharStore(cfg,log,output).FindCharacter(row.Id)!.StateJson==s.Selected.StateJson,"concurrent transfer spends one fee clears one donor and saves one complete receiver after reopening");
                });
            }
        }
        finally{online.TryRemove(row.Id,out _);}
    }
}
