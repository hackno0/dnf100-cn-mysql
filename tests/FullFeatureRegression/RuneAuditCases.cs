using System.Collections.Concurrent;
using System.IO.Compression;
using System.Reflection;
using System.Text.Json;
using System.Text.Json.Nodes;
using FreshRoot;

internal static class RuneAuditCases
{
    internal static void Run(AppConfig cfg,CharStore store,FileLog log,string output,GameServer game,ConcurrentDictionary<int,GameSession> online,
        Action<string,Action> test,Action<bool,string> check,Func<GameSession,ushort,byte[],Task> dispatch,Func<GameSession,List<(byte Class,ushort Op,byte[] Body)>> frames)
    {
        using var raw=typeof(RuneBook).Assembly.GetManifestResourceStream("FreshRoot.rune-book.json.gz")!;using var gzip=new GZipStream(raw,CompressionMode.Decompress);using var source=JsonDocument.Parse(gzip);
        var entries=source.RootElement.GetProperty("Items").EnumerateArray().Select(item=>item.EnumerateArray().Select(value=>value.GetInt32()).ToArray())
            .Select(v=>new RuneBook.Entry((uint)v[0],v[1],v[2],v[3],v[4],v[5],v[6],v[7])).ToArray();
        string suffix=Guid.NewGuid().ToString("N")[..8];var results=new List<object>();
        var commit=typeof(CharStore).GetMethod("CommitCharacterState",BindingFlags.Instance|BindingFlags.NonPublic,null,[typeof(CharRow),typeof(string)],null)!;
        CharRow Fixture(CharRow current,Action<JsonObject> change)
        {
            var state=JsonNode.Parse(current.StateJson)!.AsObject();change(state);return (CharRow)commit.Invoke(store,[current,state.ToJsonString()])!;
        }
        test("every original rune-book profession can upgrade wear socket and remove its own complete stone instance",()=>
        {
            foreach(var group in entries.Where(item=>item.Family==1&&item.Rarity==3).GroupBy(item=>(item.Job,item.Grow)).OrderBy(group=>group.Key.Job).ThenBy(group=>group.Key.Grow))
            {
                var stone=group.First(item=>RuneBook.UpgradeOf(item)!=null);var newer=RuneBook.UpgradeOf(stone)!;
                var rare=entries.First(item=>item.Family==0&&item.Rarity==2&&item.Job==stone.Job&&item.Grow==stone.Grow&&RuneBook.UpgradeOf(item)!=null);var upgradedRune=RuneBook.UpgradeOf(rare)!;
                string account="rune"+stone.Job+"b"+stone.Grow+suffix;store.CreateAccount(account,"synthetic-original-rune-moves");
                var row=store.CreateCharacter(account,"石"+stone.Job+"b"+stone.Grow+suffix,stone.Job,stone.Grow,(byte)stone.Grow)!;row=store.SetLevel(account,row.Id,100)!;
                row=store.AddInventoryItem(account,row.Id,10317419,300).Row!;row=store.AddInventoryItem(account,row.Id,10312876,100).Row!;
                row=Fixture(row,json=>json["talisman_inventory"]=JsonSerializer.SerializeToNode(new[]{new CharStore.TalismanItem(0,stone.Item,[1,2,3]),new CharStore.TalismanItem(80,rare.Item,[])}));
                var player=new GameSession{Authed=true,Account=account,Selected=row,Roster=store.ListCharacters(account),Stream=new MemoryStream(),Phase="Town",Town=93,Area=1,GamePort=10019};online.TryAdd(row.Id,player);
                void Send(ushort op,byte[] body){((MemoryStream)player.Stream!).SetLength(0);dispatch(player,op,body).GetAwaiter().GetResult();}
                bool Ack(ushort op)=>frames(player).Last(frame=>frame.Class==1&&frame.Op==op).Body[0]==1;
                long Held(long item)=>CharStore.GetInventory(player.Selected!).Where(entry=>entry.ItemId==item).Sum(entry=>entry.Count);
                var upgrade=new byte[19];BitConverter.GetBytes(stone.Item).CopyTo(upgrade,15);Send(1819,upgrade);
                check(Ack(1819)&&CharStore.GetTalismanItems(player.Selected!).Single(item=>item.Slot==0) is {Sockets:[1,2,3]} received&&received.Item==newer.Item,"original own-career talisman upgrades without replacing its independent socket order");
                check(Held(10317419)==100&&Held(10312876)==50,"original talisman upgrade pays exactly 200 black-night remnants and fifty ore");
                var runeUpgrade=new byte[24];BitConverter.GetBytes((ushort)80).CopyTo(runeUpgrade,14);BitConverter.GetBytes(rare.Item).CopyTo(runeUpgrade,16);BitConverter.GetBytes(upgradedRune.Item).CopyTo(runeUpgrade,20);Send(1820,runeUpgrade);
                check(Ack(1820)&&CharStore.GetTalismanItems(player.Selected!).Single(item=>item.Slot==80).Item==upgradedRune.Item&&Held(10317419)==0&&Held(10312876)==0,"original rune upgrade preserves its actual skill and camp while paying exact source materials");
                var wear=store.SwapStone(player.Selected!,false,0,34,newer.Item,0);check(wear!=null,"actual own-profession talisman can equip in its original first stone position");player.Selected=wear!.Row;
                var socket=store.SwapRuneSlots(player.Selected!,80,320,upgradedRune.Item,0);check(socket!=null,"own-profession rune can occupy an actual worn talisman's original rune position");player.Selected=socket!.Row;
                var duplicate=Fixture(player.Selected,json=>
                {
                    var bag=CharStore.GetTalismanItems(player.Selected!);bag.Add(new(81,upgradedRune.Item,[]));json["talisman_inventory"]=JsonSerializer.SerializeToNode(bag);
                });player.Selected=duplicate;
                check(store.SwapRuneSlots(duplicate,81,321,upgradedRune.Item,0)==null&&store.FindCharacter(row.Id)!.StateJson==duplicate.StateJson,"same organization and skill cannot be inserted twice into one original talisman");
                var before=player.Selected!;var removed=store.SwapStone(before,true,34,0,newer.Item,0);check(removed!=null,"unequipping actual stone returns each attached rune to a free native rune-bag position");player.Selected=removed!.Row;
                check(CharStore.GetWornTalismans(player.Selected).Count==0&&CharStore.GetTalismanItems(player.Selected).All(item=>item.Slot<320)&&
                    CharStore.GetTalismanItems(player.Selected).Count(item=>item.Item==upgradedRune.Item)==2,"stone removal conserves both separate identical rune copies and retires all old active sockets");
                var foreign=entries.First(item=>item.Family==2&&item.Rarity==3&&(item.Job!=stone.Job||item.Grow!=stone.Grow));
                var invalid=Fixture(player.Selected,json=>
                {
                    var bag=CharStore.GetTalismanItems(player.Selected!);bag.Add(new(1,foreign.Item,[1,2,3]));json["talisman_inventory"]=JsonSerializer.SerializeToNode(bag);
                });player.Selected=invalid;
                check(store.SwapStone(invalid,false,1,34,foreign.Item,0)==null&&store.FindCharacter(row.Id)!.StateJson==invalid.StateJson,"another original profession's talisman cannot enter the current character's equipped stone slot");
                check(new CharStore(cfg,log,output).FindCharacter(row.Id)!.StateJson==player.Selected.StateJson,"complete original rune/stone state and materials survive an independent MySQL reader");
                results.Add(new{stone.Job,stone.Grow,sourceStone=stone.Item,targetStone=newer.Item,sourceRune=rare.Item,targetRune=upgradedRune.Item});online.TryRemove(row.Id,out _);
            }
            File.WriteAllText(Path.Combine(output,"original-rune-professions.json"),JsonSerializer.Serialize(new{passed=true,professions=results},new JsonSerializerOptions{WriteIndented=true}));
        });
    }
}
