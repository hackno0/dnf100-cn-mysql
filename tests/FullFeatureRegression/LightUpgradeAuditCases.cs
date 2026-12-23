using System.Collections.Concurrent;
using System.Diagnostics;
using System.Reflection;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using FreshRoot;
using MySqlConnector;

internal static class LightUpgradeAuditCases
{
    internal static void Run(AppConfig cfg,CharStore store,FileLog log,string output,GameServer game,
        ConcurrentDictionary<int,GameSession> online,Action<string,Action> test,Action<bool,string> check,
        Func<GameSession,ushort,byte[],Task> dispatch,Func<GameSession,List<(byte Class,ushort Op,byte[] Body)>> frames)
    {
        string suffix=Guid.NewGuid().ToString("N")[..8],account="light"+suffix;store.CreateAccount(account,"synthetic-original-light-upgrade");var row=store.CreateCharacter(account,"光"+suffix,0,0,0)!;row=store.SetLevel(account,row.Id,100)!;
        var s=new GameSession{Authed=true,Account=account,Selected=row,Stream=new MemoryStream(),Phase="Town",Town=85,Area=1,GamePort=10019};online.TryAdd(row.Id,s);var observations=new List<object>();
        var commit=typeof(CharStore).GetMethod("CommitCharacterState",BindingFlags.NonPublic|BindingFlags.Instance,null,[typeof(CharRow),typeof(string)],null)!;
        string table=File.ReadAllText("100CN/02-开发源码/精灵的诗歌/src/FreshRoot/RemodelCN.Pvf.cs");table=table[table.IndexOf("internal static uint AfterLight",StringComparison.Ordinal)..];table=table[..table.IndexOf("internal static byte DefaultLight",StringComparison.Ordinal)];
        var pairs=Regex.Matches(table,@"(?m)^\s*(\d+)\s*=>\s*(\d+),").Select(m=>(Input:uint.Parse(m.Groups[1].Value),Output:uint.Parse(m.Groups[2].Value)))
            .Where(p=>RemodelCN.CanRemodel(p.Input)&&RemodelCN.AfterLight(p.Input)==p.Output&&RemodelCN.DefaultLight(p.Output)>0&&EquipmentMetadata.Level(p.Input)==100&&EquipmentMetadata.Level(p.Output)==100&&
                EquipmentMetadata.Rarity(p.Input)==4&&EquipmentMetadata.Rarity(p.Output)==4&&EquipmentMetadata.WornSlot(p.Input) is >=11 and <=23 and not 17&&EquipmentMetadata.WornSlot(p.Input)==EquipmentMetadata.WornSlot(p.Output)).ToArray();
        void Seed(Action<JsonObject> edit){var root=JsonNode.Parse(s.Selected!.StateJson)!.AsObject();edit(root);s.Selected=(CharRow)commit.Invoke(store,[s.Selected,root.ToJsonString()])!;}
        (int Gear,int Material) Prepare(uint item)
        {
            s.Town=85;s.Area=1;s.Phase="Town";Seed(r=>{r["inventory"]=new JsonArray();r["gold"]=10000000;foreach(string k in new[]{"change_ability","inventory_locks","sort_lock","equipment_lock"})r.Remove(k);});
            var added=store.AddInventoryItem(account,row.Id,item,1);s.Selected=added.Row!;int gear=added.Slot;added=store.AddInventoryItem(account,row.Id,10319636,1000);s.Selected=added.Row!;
            Seed(r=>{
                (r["equipment_craft"]??=new JsonObject())[gear.ToString()]=JsonSerializer.SerializeToNode(new CharStore.CraftState(item,Upgrade:5,Quality:654321,EnchantCard:3624,EnchantStage:1,BoundByWear:true));
                r["equipment_craft"]![gear.ToString()]!["audit_extension"]=19;
                (r["durability"]??=new JsonObject())[gear.ToString()]=1;
            });s.LastLightRoll=default;return(gear,added.Slot);
        }
        static byte[] Upgrade(int slot,uint input,uint output,int level=5){var b=new byte[15];BitConverter.GetBytes((ushort)slot).CopyTo(b,0);BitConverter.GetBytes(input).CopyTo(b,2);b[7]=(byte)level;b[9]=1;BitConverter.GetBytes(output).CopyTo(b,10);return b;}
        static byte[] Roll(int slot,uint item)=>[0,..BitConverter.GetBytes((ushort)slot),..BitConverter.GetBytes(item),2,0,0,0];
        void Send(ushort op,byte[] b){((MemoryStream)s.Stream!).SetLength(0);dispatch(s,op,b).GetAwaiter().GetResult();}
        bool Ack(ushort op)=>frames(s).Last(f=>f.Class==1&&f.Op==op).Body[0]==1;
        long Materials()=>CharStore.GetInventory(s.Selected!).Where(i=>i.ItemId==10319636).Sum(i=>i.Count);
        void Reject(ushort op,byte[] body,string label){var before=s.Selected!;Send(op,body);check(!Ack(op)&&s.Selected!.StateJson==before.StateJson&&new CharStore(cfg,log,output).FindCharacter(row.Id)!.StateJson==before.StateJson,label);}
        void Fault(string sql){string db=new MySqlConnectionStringBuilder(MySqlNativeStorage.Connection(cfg)).Database;var p=new ProcessStartInfo("docker"){UseShellExecute=false,CreateNoWindow=true,RedirectStandardInput=true,RedirectStandardOutput=true,RedirectStandardError=true};
            foreach(string a in new[]{"exec","-i","dnf100-stage1-mysql","sh","-c","MYSQL_PWD=\"$MYSQL_ROOT_PASSWORD\" exec mysql -uroot "+db})p.ArgumentList.Add(a);
            using var child=Process.Start(p)!;child.StandardInput.WriteLine(sql);child.StandardInput.Close();child.StandardOutput.ReadToEnd();child.StandardError.ReadToEnd();if(!child.WaitForExit(20000)||child.ExitCode!=0)throw new InvalidOperationException("Owned original light-upgrade fault setup failed");}
        try
        {
            test("every original eligible light-upgrade pair converts its own physical instance and retains all craft data",()=>{
                check(pairs.Length>10,"the original remodel source declares a substantial actual light-upgrade catalog");
                foreach(var p in pairs)
                {
                    var (gear,material)=Prepare(p.Input);var before=CharStore.GetCraftState(s.Selected!)[gear];Send(1856,Upgrade(gear,p.Input,p.Output));
                    check(Ack(1856)&&CharStore.GetInventory(s.Selected!).Any(i=>i.Slot==gear&&i.ItemId==p.Output&&i.Count==1)&&!CharStore.GetInventory(s.Selected!).Any(i=>i.ItemId==p.Input),$"original light pair {p.Input}/{p.Output} changes only its real selected item identity");
                    var after=CharStore.GetCraftState(s.Selected!)[gear];check(after with{Item=before.Item}==before&&JsonNode.Parse(s.Selected!.StateJson)!["equipment_craft"]![gear.ToString()]!["audit_extension"]!.GetValue<int>()==19&&CharStore.GetDurability(s.Selected!).GetValueOrDefault(gear)==1,
                        $"original light pair {p.Input}/{p.Output} retains modification quality enchant stage binding unknown metadata and exact durability");
                    var ability=CharStore.GetChangeAbility(s.Selected!)[gear];check(ability.Item==p.Output&&RemodelCN.ValidLight(ability.Packed)&&Materials()==683&&CharStore.GetGold(s.Selected!)==8500000,
                        $"original light pair {p.Input}/{p.Output} grants three declared option bytes and consumes its exact317 material/1500000 gold");
                    check(new CharStore(cfg,log,output).FindCharacter(row.Id)!.StateJson==s.Selected.StateJson,$"original light pair {p.Input}/{p.Output} complete actual instance survives MySQL reopening");
                    Reject(1856,Upgrade(gear,p.Input,p.Output),$"original light pair {p.Input}/{p.Output} stale pre-conversion form cannot pay twice");
                    observations.Add(new{p.Input,p.Output,slot=gear,ability.Packed});
                }
                File.WriteAllText(Path.Combine(output,"original-light-upgrade-coverage.json"),JsonSerializer.Serialize(observations,new JsonSerializerOptions{WriteIndented=true}));
            });
            test("the original light reroll preserves its converted item and charges only the original reroll cost",()=>{
                var p=pairs[0];var (gear,_)=Prepare(p.Input);Send(1856,Upgrade(gear,p.Input,p.Output));var before=s.Selected!;var craft=CharStore.GetCraftState(before)[gear];Send(1854,Roll(gear,p.Output));
                check(Ack(1854)&&CharStore.GetCraftState(s.Selected!)[gear]==craft&&Materials()==673&&CharStore.GetGold(s.Selected!)==8480000&&RemodelCN.ValidLight(CharStore.GetChangeAbility(s.Selected!)[gear].Packed),"one original light reroll consumes10 materials/20000 gold and keeps all converted instance craft");
                Reject(1854,Roll(gear,p.Output),"an immediately repeated original light reroll retains its second payment");
            });
            test("light upgrade refuses stale grades wrong destinations and locked materials without partial conversion",()=>{
                var p=pairs[0];var (gear,material)=Prepare(p.Input);Reject(1856,Upgrade(gear,p.Input,p.Output,4),"a stale actual modification grade cannot be upgraded");
                Reject(1856,Upgrade(gear,p.Input,p.Output+1),"a supplied result cannot replace the original upgrade target");Seed(r=>r["inventory_locks"]=new JsonObject{[material.ToString()]=true});Reject(1856,Upgrade(gear,p.Input,p.Output),"locked original materials cannot pay a light upgrade");
                Seed(r=>r.Remove("inventory_locks"));s.Town=38;s.Area=1;Reject(1856,Upgrade(gear,p.Input,p.Output),"another ordinary town cannot act as Judy's actual upgrade altar");
            });
            test("light-upgrade SQL failure and concurrent sources preserve one actual converted instance",()=>{
                var p=pairs[0];var (gear,_)=Prepare(p.Input);byte[] body=Upgrade(gear,p.Input,p.Output);Fault("CREATE TRIGGER audit_light_upgrade_reject BEFORE UPDATE ON cn100_world FOR EACH ROW SIGNAL SQLSTATE '45000' SET MESSAGE_TEXT='synthetic light upgrade failure';");
                try{Reject(1856,body,"last-ledger SQL failure preserves the old physical equipment and all original costs");}finally{Fault("DROP TRIGGER IF EXISTS audit_light_upgrade_reject;");}
                Send(1856,body);check(Ack(1856)&&Materials()==683,"the unchanged native light-upgrade form retries once after SQL recovery");
                (gear,_)=Prepare(p.Input);var before=s.Selected!;int selected=gear;var tasks=Enumerable.Range(0,2).Select(n=>Task.Run(()=>store.ChangeProductLight(before,0,(ushort)selected,p.Input,p.Output,5,out _))).ToArray();Task.WaitAll(tasks);
                check(tasks.Count(t=>t.Result!=null)==1,"one actual pre-upgrade source accepts exactly one concurrent light conversion");s.Selected=store.FindCharacter(row.Id)!;
                check(Materials()==683&&CharStore.GetGold(s.Selected)==8500000&&new CharStore(cfg,log,output).FindCharacter(row.Id)!.StateJson==s.Selected.StateJson,"concurrent conversion records one exact original cost and one durable physical result");
            });
        }
        finally{online.TryRemove(row.Id,out _);}
    }
}
