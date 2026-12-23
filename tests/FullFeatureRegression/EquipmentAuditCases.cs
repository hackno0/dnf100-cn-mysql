using System.Collections.Concurrent;
using System.Reflection;
using System.Text.Json;
using System.Text.Json.Nodes;
using FreshRoot;

internal static class EquipmentAuditCases
{
    internal static void Run(AppConfig cfg,CharStore store,FileLog log,string output,GameServer game,
        ConcurrentDictionary<int,GameSession> online,Action<string,Action> test,Action<bool,string> check,
        Func<GameSession,ushort,byte[],Task> dispatch,
        Func<GameSession,List<(byte Class,ushort Op,byte[] Body)>> frames)
    {
        string suffix=Guid.NewGuid().ToString("N")[..8],account="equip"+suffix;store.CreateAccount(account,"synthetic-equipment-only");
        var row=store.CreateCharacter(account,"装"+suffix,0,0,0)!;row=store.SetLevel(account,row.Id,100)!;row=store.SetGold(account,row.Id,10000000)!;
        var session=new GameSession{Authed=true,Account=account,Selected=row,Roster=store.ListCharacters(account),Stream=new MemoryStream(),Phase="Town",Town=39,Area=0,GamePort=10019};online.TryAdd(row.Id,session);
        var commit=typeof(CharStore).GetMethod("CommitCharacterState",BindingFlags.Instance|BindingFlags.NonPublic,null,[typeof(CharRow),typeof(string)],null)!;
        CharRow Seed(Action<JsonObject> edit){var before=session.Selected!;var root=JsonNode.Parse(before.StateJson)!.AsObject();edit(root);return session.Selected=(CharRow)commit.Invoke(store,[before,root.ToJsonString()])!;}
        int Add(long item,int count=1){var result=store.AddInventoryItem(account,row.Id,item,count);session.Selected=result.Row!;return result.Slot;}
        long Held(long item)=>CharStore.GetInventory(session.Selected!).Where(entry=>entry.ItemId==item).Sum(entry=>entry.Count);
        CharStore.CraftState Craft(int slot)=>CharStore.GetCraftState(session.Selected!).GetValueOrDefault(slot)!;
        const uint gear=101011021;int target=Add(gear),other=Add(100160672);
        void Details(int slot,CharStore.CraftState craft)=>Seed(root=>(root["equipment_craft"]??=new JsonObject())[slot.ToString()]=JsonSerializer.SerializeToNode(craft));
        test("ordinary amplification books set one real attribute and preserve other gear",()=>{
            int book=Add(1184,2);var before=session.Selected!;long count=Held(1184);string otherState=JsonNode.Parse(before.StateJson)!["equipment_craft"]?[other.ToString()]?.ToJsonString()??"";
            var result=store.UseAmplifyBook(before,0,target,gear,book,1184,3);check(result!=null,"native strength amplification book accepts level-100 rare equipment");session.Selected=result!.Row;
            check(Craft(target).Type==3&&Craft(target).Upgrade==0&&Held(1184)==count-1,"one book sets strength attribute without adding an upgrade");
            string state=session.Selected.StateJson;check(store.UseAmplifyBook(session.Selected,0,target,gear,book,1184,3)==null&&store.FindCharacter(row.Id)!.StateJson==state,"already amplified equipment cannot consume same attribute book again");
            check((JsonNode.Parse(session.Selected.StateJson)!["equipment_craft"]?[other.ToString()]?.ToJsonString()??"")==otherState,"unrelated equipment instance stays intact");
        });
        test("guaranteed amplification coupon changes exact grade and consumes once",()=>{
            int ticket=Add(8233,2);var before=session.Selected!;long count=Held(8233);
            var result=store.AmplifyEquipment(before,1,0,target,gear,ticket);check(result!=null&&result.Result==0,"original 100-percent coupon resolves success");session.Selected=result!.Row;
            check(Craft(target) is {Type:3,Upgrade:3}&&Held(8233)==count-1&&CharStore.GetGold(session.Selected)==CharStore.GetGold(before),"coupon keeps attribute and consumes one ticket without normal gold cost");
            string state=session.Selected.StateJson;check(store.AmplifyEquipment(session.Selected,1,0,target,gear,ticket)==null&&store.FindCharacter(row.Id)!.StateJson==state,"coupon cannot be wasted on same or higher amplification grade");
        });
        test("purification and aura removal honor original underlying equipment type",()=>{
            int purifier=Add(1183),remover=Add(490710301);
            Details(target,new(gear,Type:131,Value:11,Quality:654321));
            var purified=store.PurifyEquipment(session.Selected!,target,gear,purifier);check(purified!=null,"native purification recognizes polluted strength aura");session.Selected=purified!.Row;
            check(Craft(target) is {Type:3,Value:11,Quality:654321}&&Held(1183)==0,"purification exposes underlying attribute and retains quality");
            Details(target,Craft(target) with {Type=131});
            var removed=store.PurifyEquipment(session.Selected!,target,gear,remover);check(removed!=null,"original removal scroll accepts polluted gear");session.Selected=removed!.Row;
            check(Craft(target) is {Type:0,Value:0,Quality:654321}&&Held(490710301)==0,"aura removal clears only attribute and consumes one scroll");
        });
        test("guaranteed reinforcement ticket preserves instance options and no-repeat debit",()=>{
            int ticket=Add(7273,2);Details(target,new(gear,Quality:123456,EnchantCard:10153577,EnchantStage:1,Forge:2));var before=session.Selected!;long count=Held(7273);
            var result=store.ReinforceWithTicket(before,0,target,gear,ticket);check(result!=null&&result.Result==0,"native +7 100-percent ticket succeeds");session.Selected=result!.Row;
            check(Craft(target) is {Upgrade:7,Type:0,Quality:123456,EnchantCard:10153577,EnchantStage:1,Forge:2}&&Held(7273)==count-1,"reinforcement changes only target grade and consumes exact coupon");
            check(store.ReinforceWithTicket(before,0,target,gear,ticket)==null,"stale pre-ticket snapshot cannot apply again");
            check(new CharStore(cfg,log,output).FindCharacter(row.Id)!.StateJson==session.Selected.StateJson,"reinforced complete instance persists in MySQL");
        });
        test("native manual repair pays original amount and repeated full repair is free",()=>{
            session.Selected=store.SetDurability(account,row.Id,target,5)!;var before=session.Selected;
            var body=new byte[8];BitConverter.GetBytes((ushort)target).CopyTo(body,1);body[3]=body[4]=255;
            long cost=RepairCatalog.Cost((int)gear,5,7,false);dispatch(session,23,body).GetAwaiter().GetResult();
            check(frames(session).Any(frame=>frame.Class==1&&frame.Op==23&&frame.Body[0]==1),"manual native repair produces its original confirmation");
            check(CharStore.GetDurabilityFor(session.Selected!, (int)gear,target)==RepairCatalog.MaxDurability((int)gear)&&CharStore.GetGold(session.Selected!)==CharStore.GetGold(before)-cost,"durability and wallet share exact original repair price");
            int gold=CharStore.GetGold(session.Selected!);dispatch(session,23,body).GetAwaiter().GetResult();check(CharStore.GetGold(session.Selected!)==gold,"already-full repair pays zero");
        });
        test("same-part inheritance moves named craft fields while keeping each physical copy",()=>{
            int receiver=Add(gear),ore=Add(EquipmentInheritance.Ore,100);var old=Craft(target) with {Type=3,Value=9,Upgrade=10,Forge=5,Quality=543210,EnchantCard=10153577,EnchantStage=1};Details(target,old);
            Details(receiver,new(gear,Quality:12345));var before=session.Selected!;
            var inherited=store.InheritEquipment(before,target,gear,receiver,gear,-1,0,out var reason);check(inherited!=null,"original same-slot inheritance succeeds: "+reason);session.Selected=inherited!;
            check(Craft(receiver) is {Type:3,Value:9,Upgrade:10,Forge:5,Quality:12345,Inherited:true}&&Craft(target) is {Type:0,Upgrade:0,Forge:0,Quality:543210},"inheritance moves craft fields and preserves each piece's own quality");
            check(Held(EquipmentInheritance.Ore)==50&&CharStore.GetInventory(session.Selected!).Count(item=>item.ItemId==gear)==2,"inheritance consumes 50 ore and preserves both independent copies");
            string state=session.Selected!.StateJson;check(store.InheritEquipment(session.Selected,target,gear,receiver,gear,-1,0,out _)==null&&store.FindCharacter(row.Id)!.StateJson==state,"cleared inheritance source cannot consume ore a second time");
        });
        online.TryRemove(row.Id,out _);
    }
}
