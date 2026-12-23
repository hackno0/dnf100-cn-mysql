using System.Collections.Concurrent;
using System.Reflection;
using System.Text.Json;
using System.Text.Json.Nodes;
using FreshRoot;

internal static class InventoryAuditCases
{
    internal static void Run(AppConfig cfg,CharStore store,FileLog log,string output,GameServer game,
        ConcurrentDictionary<int,GameSession> online,Action<string,Action> test,Action<bool,string> check,
        Func<GameSession,ushort,byte[],Task> dispatch,Func<GameSession,List<(byte Class,ushort Op,byte[] Body)>> frames)
    {
        string suffix=Guid.NewGuid().ToString("N")[..8],account="bag"+suffix;store.CreateAccount(account,"synthetic-inventory-only");
        var row=store.CreateCharacter(account,"包"+suffix,0,0,0)!;row=store.SetLevel(account,row.Id,100)!;
        var session=new GameSession{Authed=true,Account=account,Selected=row,Roster=store.ListCharacters(account),Stream=new MemoryStream(),Phase="Town",Town=39,Area=0,GamePort=10019};online.TryAdd(row.Id,session);
        var commit=typeof(CharStore).GetMethod("CommitCharacterState",BindingFlags.Instance|BindingFlags.NonPublic,null,[typeof(CharRow),typeof(string)],null)!;
        CharRow Seed(Action<JsonObject> edit){var root=JsonNode.Parse(session.Selected!.StateJson)!.AsObject();edit(root);return session.Selected=(CharRow)commit.Invoke(store,[session.Selected,root.ToJsonString()])!;}
        void Bag(IEnumerable<(int Slot,long Item,long Count)> items)=>Seed(root=>root["inventory"]=JsonSerializer.SerializeToNode(items.Select(item=>new long[]{item.Slot,item.Item,item.Count})));
        test("native bag sort moves all equipment attributes with their own copy",()=>{
            Bag([(9,101011020L,1L),(10,100160672L,1L),(13,101011021L,1L),(15,101011020L,1L)]);
            Seed(root=>{
                root["equipment_craft"]=JsonSerializer.SerializeToNode(new Dictionary<int,CharStore.CraftState>{[9]=new(101011020,Upgrade:3,Quality:111),[10]=new(100160672,Upgrade:4,Quality:222),[13]=new(101011021,Upgrade:5,Quality:333),[15]=new(101011020,Upgrade:6,Quality:444)});
                root["durability"]=new JsonObject{["9"]=11,["10"]=12,["13"]=13,["15"]=14};
                root["sort_lock"]=new JsonObject{["10"]=true};
                root["unsealed"]=new JsonObject{["15"]=new JsonObject{["count"]=1,["ids"]=new JsonArray(1),["w1"]=new JsonArray(2),["w2"]=new JsonArray(3)}};
            });
            var before=session.Selected!;
            session.Selected=store.SortInventory(before,1,0)!;check(session.Selected!=null,"equipment sort accepts independent same-ID instances");
            var original=CharStore.GetCraftState(before);var after=CharStore.GetCraftState(session.Selected!);
            foreach(var (slot,craft) in original) {
                var destination=after.Single(pair=>pair.Value.Quality==craft.Quality);
                check(destination.Value==craft&&CharStore.GetInventory(session.Selected!).Single(item=>item.Slot==destination.Key).ItemId==craft.Item,$"copy quality {craft.Quality} keeps all craft fields after sorting");
                check(CharStore.GetDurability(session.Selected!).GetValueOrDefault(destination.Key)==CharStore.GetDurability(before).GetValueOrDefault(slot),$"copy quality {craft.Quality} keeps its own durability");
            }
            check(CharStore.GetInventory(session.Selected!).Single(item=>item.Slot==10).ItemId==100160672&&after[10].Quality==222,"locked native bag position is not moved or overwritten");
            int sealedSlot=after.Single(pair=>pair.Value.Quality==444).Key;
            check(CharStore.GetUnsealed(session.Selected!).ContainsKey(sealedSlot),"magic-seal fields follow correct same-ID copy");
            var sorted=session.Selected;session.Selected=store.SortInventory(sorted!,1,0)!;check(session.Selected!.StateJson==sorted!.StateJson,"repeating an already-correct sort is idempotent");
        });
        test("malformed duplicate slots cannot be silently normalized by sorting",()=>{
            var original=session.Selected!;Bag([(9,101011020L,1L),(9,101011021L,1L)]);var malformed=session.Selected!;
            check(store.SortInventory(malformed,1,0)==null&&store.FindCharacter(row.Id)!.StateJson==malformed.StateJson,"duplicate native source slot keeps original corrupted data for explicit recovery");
            session.Selected=(CharRow)commit.Invoke(store,[session.Selected,original.StateJson])!;
        });
        test("native disassembly consumes exact selected instances and metadata once",()=>{
            Seed(root=>root.Remove("sort_lock"));var before=session.Selected!;var input=CharStore.GetInventory(before).First(item=>item.ItemId==101011020);
            var result=store.CommitDisassembly(before,[(ushort)input.Slot],[(3037u,10u)]);check(result.Row!=null,"native equipment disassembly plan commits");session.Selected=result.Row;
            check(!CharStore.GetInventory(session.Selected!).Any(item=>item.Slot==input.Slot&&item.ItemId==input.ItemId)&&!CharStore.GetCraftState(session.Selected!).ContainsKey(input.Slot)&&!CharStore.GetDurability(session.Selected!).ContainsKey(input.Slot),"selected equipment and its durability/craft metadata leave together");
            check(CharStore.GetInventory(session.Selected!).Where(item=>item.ItemId==3037).Sum(item=>item.Count)==10,"exact planned material quantity delivered");
            check(store.CommitDisassembly(before,[(ushort)input.Slot],[(3037u,10u)]).Row==null,"stale pre-disassembly row cannot pay materials twice");
        });
        test("full material tab preserves equipment when disassembly reward cannot fit",()=>{
            var original=session.Selected!;var bag=CharStore.GetInventory(original);var range=CharStore.BagRange(original,3037);bag.RemoveAll(item=>item.Slot>=range.Start&&item.Slot<=range.End);
            for(int slot=range.Start;slot<=range.End;slot++)bag.Add((slot,3300,int.MaxValue));Bag(bag.Select(item=>(item.Slot,item.ItemId,item.Count)));
            var before=session.Selected!;var input=CharStore.GetInventory(before).First(item=>item.Slot is >=9 and <=40);
            check(store.CommitDisassembly(before,[(ushort)input.Slot],[(3037u,10u)]).Row==null&&store.FindCharacter(row.Id)!.StateJson==before.StateJson,"full reward tab does not destroy source equipment or metadata");
            session.Selected=(CharRow)commit.Invoke(store,[session.Selected,original.StateJson])!;
        });
        test("native main-bag sorting publishes complete inventory and protobuf confirmation",()=>{
            var body=new byte[]{6,0,0,0,16,0,24,1,32,0};((MemoryStream)session.Stream!).SetLength(0);
            dispatch(session,20,body).GetAwaiter().GetResult();
            check(frames(session).Any(frame=>frame.Op==13)&&frames(session).Any(frame=>frame.Class==1&&frame.Op==20&&frame.Body[0]==1),"real sort request refreshes native inventory and success response");
        });
        online.TryRemove(row.Id,out _);
    }
}
