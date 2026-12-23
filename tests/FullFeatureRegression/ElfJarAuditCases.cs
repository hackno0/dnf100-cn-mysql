using System.Collections.Concurrent;
using System.Reflection;
using System.Text.Json;
using System.Text.Json.Nodes;
using FreshRoot;

internal static class ElfJarAuditCases
{
    internal static void Run(AppConfig cfg,CharStore store,FileLog log,string output,GameServer game,ConcurrentDictionary<int,GameSession> online,
        Action<string,Action> test,Action<bool,string> check,Func<GameSession,ushort,byte[],Task> dispatch,Func<GameSession,List<(byte Class,ushort Op,byte[] Body)>> frames)
    {
        var activities=store.ActivitySwitches;var profile=JsonSerializer.Deserialize<ActivityControl.Snapshot>(File.ReadAllBytes("config/100cn-elf20220421.activities.json"))!;
        var before=activities.Read();activities.Update(before.Revision,true,before.Events.Select(entry=>profile.Events.FirstOrDefault(item=>item.Id==entry.Id)??entry with{Enabled=false}).ToArray());
        string suffix=Guid.NewGuid().ToString("N")[..8],account="elfjar"+suffix;store.CreateAccount(account,"synthetic-elf-set-jars");var row=store.CreateCharacter(account,"罐"+suffix,0,0,0)!;row=store.SetLevel(account,row.Id,100)!;
        var player=new GameSession{Authed=true,Account=account,Selected=row,Roster=store.ListCharacters(account),Stream=new MemoryStream(),Phase="Town",Town=38,Area=1,GamePort=10019};online.TryAdd(row.Id,player);
        var commit=typeof(CharStore).GetMethod("CommitCharacterState",BindingFlags.Instance|BindingFlags.NonPublic,null,[typeof(CharRow),typeof(string)],null)!;
        void Use(int slot,long item)
        {
            var body=new byte[15];BitConverter.GetBytes(checked((ushort)slot)).CopyTo(body,0);BitConverter.GetBytes(1234u).CopyTo(body,3);BitConverter.GetBytes(checked((uint)item)).CopyTo(body,7);
            ((MemoryStream)player.Stream!).SetLength(0);dispatch(player,44,body).GetAwaiter().GetResult();
        }
        bool Accepted()=>frames(player).Last(frame=>frame.Class==1&&frame.Op==44).Body[0]==1;
        var results=new List<object>();
        test("all thirty-five original elf set jars issue a valid level-one-hundred epic with original restrictions",()=>
        {
            for(long jar=490026032;jar<=490026066;jar++)
            {
                var options=ElfRewards.SetOptions(jar);check(options.Length>=3&&options.Distinct().Count()==options.Length,"original set jar has distinct native targets");
                check(options.All(item=>EquipmentMetadata.Level(item)==100&&EquipmentMetadata.Rarity(item)==4&&EquipmentMetadata.WornSlot(item) is >=11 and <=23),"all declared original set jar targets are real level-100 epic equipment");
                var original=player.Selected!;var added=store.AddInventoryItem(account,row.Id,jar,1);player.Selected=added.Row!;int gold=CharStore.GetGold(player.Selected!);Use(added.Slot,jar);
                check(Accepted()&&!CharStore.GetInventory(player.Selected!).Any(item=>item.ItemId==jar),"native original set jar consumes its real one-copy source");
                var received=CharStore.GetInventory(player.Selected!).Single(item=>options.Contains(item.ItemId));var craft=CharStore.GetCraftState(player.Selected!).GetValueOrDefault(received.Slot);
                check(received.Count==1&&craft is {NoDisassembly:true,Upgrade:0}&&craft.Item==received.ItemId&&CharStore.GetGold(player.Selected!)==gold,"native set jar preserves original no-disassembly policy, zero reinforcement and zero opening fee");
                var paid=player.Selected!;Use(added.Slot,jar);check(!Accepted()&&store.FindCharacter(row.Id)!.StateJson==paid.StateJson,"replaying the emptied original jar slot cannot grant a second epic");
                check(store.CommitDisassembly(paid,[(ushort)received.Slot],[(3037u,1u)]).Row==null,"the actual awarded epic cannot enter equipment disassembly");
                int destination=CharStore.BagRange(paid,received.ItemId).End;
                var stored=store.MovePersonalCargo(paid,true,received.Slot,ushort.MaxValue,1,received.ItemId);check(stored.Row!=null,"original rewarded epic can move through personal storage with its instance policy intact");
                player.Selected=stored.Row;var withdrawn=store.MovePersonalCargo(player.Selected!,false,stored.Slot,destination,1,received.ItemId);check(withdrawn.Row!=null,"same actual epic returns to an explicit unlocked equipment position");player.Selected=withdrawn.Row;
                check(CharStore.GetCraftState(player.Selected!).GetValueOrDefault(destination) is {NoDisassembly:true,Upgrade:0} after&&after.Item==received.ItemId,
                    "personal storage does not erase the original set-jar disassembly restriction");
                check(new CharStore(cfg,log,output).FindCharacter(row.Id)!.StateJson==player.Selected!.StateJson,"exact awarded instance and storage position survive a separate MySQL reader");
                results.Add(new{jar,target=received.ItemId,slot=destination,options});
                player.Selected=(CharRow)commit.Invoke(store,[player.Selected,original.StateJson])!;
            }
            File.WriteAllText(Path.Combine(output,"elf-original-set-jars.json"),JsonSerializer.Serialize(new{passed=true,jars=results},new JsonSerializerOptions{WriteIndented=true}));
        });
        test("locked native set jar and full equipment tab preserve both source and result",()=>
        {
            const long jar=490026032;var original=player.Selected!;var added=store.AddInventoryItem(account,row.Id,jar,1);player.Selected=added.Row!;
            var root=JsonNode.Parse(player.Selected.StateJson)!.AsObject();root["sort_lock"]=new JsonObject{[added.Slot.ToString()]=true};player.Selected=(CharRow)commit.Invoke(store,[player.Selected,root.ToJsonString()])!;var locked=player.Selected;
            Use(added.Slot,jar);check(!Accepted()&&store.FindCharacter(row.Id)!.StateJson==locked.StateJson,"locked original set jar stays intact");
            root.Remove("sort_lock");var bag=CharStore.GetInventory(player.Selected);var range=CharStore.BagRange(player.Selected,ElfRewards.SetOptions(jar)[0]);
            for(int slot=range.Start;slot<=range.End;slot++)bag.Add((slot,101011020,1));root["inventory"]=JsonSerializer.SerializeToNode(bag.Select(item=>new long[]{item.Slot,item.ItemId,item.Count}));player.Selected=(CharRow)commit.Invoke(store,[player.Selected,root.ToJsonString()])!;var full=player.Selected;
            Use(added.Slot,jar);check(!Accepted()&&store.FindCharacter(row.Id)!.StateJson==full.StateJson,"full original equipment tab leaves the selected jar and all previous equipment untouched");
            player.Selected=(CharRow)commit.Invoke(store,[player.Selected,original.StateJson])!;
        });
        online.TryRemove(row.Id,out _);
    }
}
