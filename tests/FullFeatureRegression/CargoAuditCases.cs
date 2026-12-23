using System.Diagnostics;
using System.Reflection;
using System.Text.Json;
using System.Text.Json.Nodes;
using FreshRoot;
using MySqlConnector;

internal static class CargoAuditCases
{
    internal static void Run(AppConfig cfg,CharStore store,FileLog log,string output,Action<string,Action> test,Action<bool,string> check)
    {
        string suffix=Guid.NewGuid().ToString("N")[..8],account="cargo"+suffix;
        store.CreateAccount(account,"synthetic-cargo-only");var a=store.CreateCharacter(account,"仓甲"+suffix,0,0,0)!;var b=store.CreateCharacter(account,"仓乙"+suffix,0,1,0)!;
        a=store.SetLevel(account,a.Id,60)!;b=store.SetLevel(account,b.Id,60)!;a=store.SetGold(account,a.Id,10000000)!;
        a=store.CreateAccountCargo(a)!;
        long Held(CharRow row,long item)=>CharStore.GetInventory(row).Where(value=>value.ItemId==item).Sum(value=>value.Count);
        CharRow Current(CharRow row)=>store.FindCharacter(row.Id)!;
        test("ordinary freely tradable materials can move through account cargo",()=>{
            a=store.AddInventoryItem(account,a.Id,3300,12).Row!;
            var source=CharStore.GetInventory(a).Single(row=>row.ItemId==3300);
            var moved=store.MoveAccountCargo(a,true,source.Slot,ushort.MaxValue,5,3300);
            check(moved.Row!=null,"same-version freely tradable material is allowed into account cargo");a=moved.Row!;
            check(Held(a,3300)==7&&store.AccountCargoSnapshot(account)["Items"]![0]![2]!.GetValue<long>()==5,"deposit removes and adds exactly five units");
            var taken=store.MoveAccountCargo(b,false,moved.Slot,ushort.MaxValue,5,3300);check(taken.Row!=null,"same-account alternate character can withdraw native stack");b=taken.Row!;
            check(Held(a,3300)+Held(b,3300)==12&&store.AccountCargoSnapshot(account)["Items"]!.AsArray().Count==0,"cross-character account transfer preserves whole-account quantity");
            check(new CharStore(cfg,log,output).FindCharacter(b.Id)!.StateJson==b.StateJson,"withdrawn item state durable");
        });
        test("account cargo accepts account-bound and refuses character-bound items",()=>{
            a=store.AddInventoryItem(account,a.Id,15,2).Row!;var source=CharStore.GetInventory(a).Single(row=>row.ItemId==15);
            var deposit=store.MoveAccountCargo(a,true,source.Slot,ushort.MaxValue,1,15);check(deposit.Row!=null,"account-bound native product remains transferable within account");a=deposit.Row!;
            var taken=store.MoveAccountCargo(b,false,deposit.Slot,ushort.MaxValue,1,15);check(taken.Row!=null,"account-bound item withdraw succeeds");b=taken.Row!;
            a=store.AddInventoryItem(account,a.Id,101010986,1).Row!;source=CharStore.GetInventory(a).Single(row=>row.ItemId==101010986);var before=a;
            check(AccountCargoPolicy.Binding(101010986)=="[trade]","fixture uses original character-bound soul weapon definition");
            check(store.MoveAccountCargo(a,true,source.Slot,ushort.MaxValue,1,101010986).Row==null&&Current(a).StateJson==before.StateJson,"character-bound soul weapon cannot move to another character");
        });
        test("account cargo rejects full storage and stale source revisions",()=>{
            var source=CharStore.GetInventory(a).Single(row=>row.ItemId==3300);var before=a;
            var moved=store.MoveAccountCargo(a,true,source.Slot,0,1,3300);check(moved.Row!=null,"one native account slot filled");a=moved.Row!;
            check(store.MoveAccountCargo(before,true,source.Slot,0,1,3300).Row==null,"stale row cannot deposit the same pre-transfer stack again");
            var another=CharStore.GetInventory(a).Single(row=>row.ItemId==15);var state=a.StateJson;
            check(store.MoveAccountCargo(a,true,another.Slot,ushort.MaxValue,1,15).Row==null&&Current(a).StateJson==state,"full account cargo grants no partial move");
            var taken=store.MoveAccountCargo(b,false,0,ushort.MaxValue,1,3300);b=taken.Row!;
        });
        test("personal cargo retains complete equipment instance attributes",()=>{
            a=store.AddInventoryItem(account,a.Id,101011020,1).Row!;var source=CharStore.GetInventory(a).Single(row=>row.ItemId==101011020);
            var root=JsonNode.Parse(a.StateJson)!.AsObject();var craft=new CharStore.CraftState(101011020,Upgrade:10,Forge:4,Quality:999999);
            (root["equipment_craft"]??=new JsonObject())[source.Slot.ToString()]=JsonSerializer.SerializeToNode(craft);
            (root["durability"]??=new JsonObject())[source.Slot.ToString()]=13;
            var method=typeof(CharStore).GetMethod("CommitCharacterState",BindingFlags.Instance|BindingFlags.NonPublic,null,[typeof(CharRow),typeof(string)],null)!;
            a=(CharRow)method.Invoke(store,[a,root.ToJsonString()])!;
            var deposited=store.MovePersonalCargo(a,true,source.Slot,ushort.MaxValue,1,101011020);check(deposited.Row!=null,"equipment enters original personal cargo");a=deposited.Row!;
            check(CharStore.GetCraftState(a).GetValueOrDefault(131072+deposited.Slot)==craft,"equipment attributes follow native cargo key");
            var withdrawn=store.MovePersonalCargo(a,false,deposited.Slot,ushort.MaxValue,1,101011020);check(withdrawn.Row!=null,"same equipment withdraw succeeds");a=withdrawn.Row!;
            check(CharStore.GetCraftState(a).GetValueOrDefault(withdrawn.Slot)==craft&&CharStore.GetDurability(a).GetValueOrDefault(withdrawn.Slot)==13,"enhancement forge quality and damaged durability survive round trip");
        });
    }
}
