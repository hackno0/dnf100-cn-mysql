using System.Collections.Concurrent;
using System.IO.Compression;
using System.Reflection;
using System.Text.Json;
using System.Text.Json.Nodes;
using FreshRoot;

internal static class FusionAuditCases
{
    internal static void Run(AppConfig cfg,CharStore store,FileLog log,string output,GameServer game,ConcurrentDictionary<int,GameSession> online,
        Action<string,Action> test,Action<bool,string> check,Func<GameSession,ushort,byte[],Task> dispatch,Func<GameSession,List<(byte Class,ushort Op,byte[] Body)>> frames)
    {
        using var raw=typeof(EquipmentMetadata).Assembly.GetManifestResourceStream("FreshRoot.equipment-meta.json.gz")!;using var gzip=new GZipStream(raw,CompressionMode.Decompress);
        var metadata=JsonSerializer.Deserialize<Dictionary<uint,int[]>>(gzip)!;
        var materials=metadata.Keys.Where(item=>AmalgamationCN.Group(item)>0).Concat(new uint[]{10316033,10319954}).Distinct().Order().ToArray();
        var targets=metadata.Where(pair=>pair.Value[0]==4&&pair.Value[1]==100&&AmalgamationCN.Group(pair.Key)==0).Select(pair=>pair.Key).ToArray();
        string suffix=Guid.NewGuid().ToString("N")[..8],account="fusion"+suffix;store.CreateAccount(account,"synthetic-original-fusion");var row=store.CreateCharacter(account,"融"+suffix,0,0,0)!;row=store.SetLevel(account,row.Id,100)!;
        var player=new GameSession{Authed=true,Account=account,Selected=row,Roster=store.ListCharacters(account),Stream=new MemoryStream(),Phase="Town",GamePort=10019};online.TryAdd(row.Id,player);
        var commit=typeof(CharStore).GetMethod("CommitCharacterState",BindingFlags.Instance|BindingFlags.NonPublic,null,[typeof(CharRow),typeof(string)],null)!;
        void Seed(Action<JsonObject> edit)
        {
            var root=JsonNode.Parse(player.Selected!.StateJson)!.AsObject();edit(root);player.Selected=(CharRow)commit.Invoke(store,[player.Selected,root.ToJsonString()])!;
        }
        void Send(ushort opcode,byte[] body){((MemoryStream)player.Stream!).SetLength(0);dispatch(player,opcode,body).GetAwaiter().GetResult();}
        bool Ack(ushort opcode)=>frames(player).Last(frame=>frame.Class==1&&frame.Op==opcode).Body[0]==1;
        int Add(long item,int count=1){var added=store.AddInventoryItem(account,row.Id,item,count);player.Selected=added.Row!;return added.Slot;}
        long Held(long item)=>CharStore.GetInventory(player.Selected!).Where(entry=>entry.ItemId==item).Sum(entry=>entry.Count);
        var results=new List<object>();var failures=new List<object>();
        test("every original fusion material merges and separates without losing either equipment instance",()=>
        {
            foreach(uint material in materials)
            {
                uint target=targets.FirstOrDefault(item=>AmalgamationCN.Match(item,material));int group=AmalgamationCN.Group(material);
                if(target==0){failures.Add(new{material,group,reason="no original compatible level100 host in supplied equipment metadata"});continue;}
                var original=player.Selected!;int host=Add(target),part=Add(material);Add(10312876,50);Add(10309021,10);
                var hostState=new CharStore.CraftState(target,Upgrade:11,Forge:EquipmentMetadata.WornSlot(target)==11?(byte)5:(byte)0,Quality:123456,EnchantCard:10153577,EnchantStage:1,BoundByWear:true);
                var sourceState=new CharStore.CraftState(material,Type:3,Value:11,Upgrade:7,Quality:654321,NoDisassembly:true,BoundByWear:true,Myth:group==4?"0200000000":"");
                Seed(root=>
                {
                    root["completed_quests"]=new JsonArray(12312,12384);
                    (root["equipment_craft"]??=new JsonObject())[host.ToString()]=JsonSerializer.SerializeToNode(hostState);
                    if(group is 2 or 4)
                    {
                        root["equipment_craft"]![part.ToString()]=JsonSerializer.SerializeToNode(sourceState);
                        (root["durability"]??=new JsonObject())[part.ToString()]=9;
                        (root["unsealed"]??=new JsonObject())[part.ToString()]=new JsonObject{["count"]=1,["ids"]=new JsonArray(1),["w1"]=new JsonArray(2),["w2"]=new JsonArray(3)};
                    }
                });
                player.Town=group==4?80u:40u;player.Area=group==4?0u:3u;
                var merge=new byte[12];BitConverter.GetBytes((ushort)host).CopyTo(merge,0);BitConverter.GetBytes(target).CopyTo(merge,2);BitConverter.GetBytes((ushort)part).CopyTo(merge,6);BitConverter.GetBytes(material).CopyTo(merge,8);
                Send(1738,merge);
                if(!Ack(1738)){failures.Add(new{material,target,group,reason="native original fusion merge rejected compatible unlocked source and exact materials"});player.Selected=(CharRow)commit.Invoke(store,[player.Selected,original.StateJson])!;continue;}
                var combined=CharStore.GetCraftState(player.Selected!).GetValueOrDefault(host)!;
                check(combined with{Fusion=null}==hostState&&combined.Fusion?.Item==material&&AmalgamationCN.Valid(combined.Fusion),"original fusion changes only the host's actual nested material state");
                check(Held(material)==0&&Held(10312876)==0&&Held(10309021)==0,"original merge consumes one actual material fifty ore and ten souls together");
                string paid=player.Selected!.StateJson;Send(1738,merge);check(!Ack(1738)&&store.FindCharacter(row.Id)!.StateJson==paid,"duplicate native merge cannot consume another source or overwrite the fused instance");
                if(group is 2 or 4)
                {
                    check(combined.Fusion!.Source==sourceState&&combined.Fusion.Durability==9,"original material enhancement quality binding and damage are retained inside its actual fusion state");
                    var cargo=store.MovePersonalCargo(player.Selected!,true,host,ushort.MaxValue,1,target);check(cargo.Row!=null,"fused host may move into actual personal storage without losing its nested original source");player.Selected=cargo.Row!;
                    var back=store.MovePersonalCargo(player.Selected,false,cargo.Slot,host,1,target);check(back.Row!=null,"fused host returns to an original unlocked bag position");player.Selected=back.Row!;
                }
                var split=new byte[6];BitConverter.GetBytes((ushort)host).CopyTo(split,0);BitConverter.GetBytes(target).CopyTo(split,2);Send(1739,split);
                check(Ack(1739)&&CharStore.GetCraftState(player.Selected!).GetValueOrDefault(host)==hostState&&Held(material)==1,"native separation restores the physical original source and complete unchanged host");
                if(group is 2 or 4)
                {
                    int restored=CharStore.GetInventory(player.Selected!).Single(entry=>entry.ItemId==material).Slot;
                    check(CharStore.GetCraftState(player.Selected!).GetValueOrDefault(restored)==sourceState&&CharStore.GetDurability(player.Selected!).GetValueOrDefault(restored)==9&&
                        CharStore.GetUnsealed(player.Selected!).GetValueOrDefault(restored).Count==1,"separated source keeps its own enhancement quality no-disassembly seal and damage bytes");
                }
                check(new CharStore(cfg,log,output).FindCharacter(row.Id)!.StateJson==player.Selected!.StateJson,"complete original merge/storage/separation state survives an independent MySQL reader");
                results.Add(new{material,target,group,host,source=part});player.Selected=(CharRow)commit.Invoke(store,[player.Selected,original.StateJson])!;
                File.WriteAllText(Path.Combine(output,"original-fusion-materials.json"),JsonSerializer.Serialize(new{completed=false,results,failures},new JsonSerializerOptions{WriteIndented=true}));
            }
            File.WriteAllText(Path.Combine(output,"original-fusion-materials.json"),JsonSerializer.Serialize(new{completed=true,passed=failures.Count==0,results,failures},new JsonSerializerOptions{WriteIndented=true}));
            check(failures.Count==0,"all original fusion groups find an actual valid native host and preserve complete source/host instance state; failures="+failures.Count);
        });
        online.TryRemove(row.Id,out _);
    }
}
