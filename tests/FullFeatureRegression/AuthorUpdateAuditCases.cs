using System.Collections.Concurrent;
using System.Diagnostics;
using System.Reflection;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using FreshRoot;
using MySqlConnector;

internal static class AuthorUpdateAuditCases
{
    internal static void Run(AppConfig cfg,CharStore store,FileLog log,string output,GameServer game,
        ConcurrentDictionary<int,GameSession> online,Action<string,Action> test,Action<bool,string> check,
        Func<GameSession,ushort,byte[],Task> dispatch,Func<GameSession,List<(byte Class,ushort Op,byte[] Body)>> frames)
    {
        string suffix=Guid.NewGuid().ToString("N")[..8],account="author"+suffix;
        store.CreateAccount(account,"synthetic-author-update-only");
        var first=store.CreateCharacter(account,"更甲"+suffix,0,0)!;
        var second=store.CreateCharacter(account,"更乙"+suffix,0,1)!;
        var player=new GameSession{Authed=true,Account=account,Selected=second,Stream=new MemoryStream(),Phase="Town",Town=1,Area=1,GamePort=10019};
        online.TryAdd(second.Id,player);
        void Clear()=>((MemoryStream)player.Stream!).SetLength(0);
        void Send(ushort op,byte[] body){Clear();dispatch(player,op,body).GetAwaiter().GetResult();}
        CharRow Row(int id)=>store.FindCharacter(id)!;
        void Wallet(int value,string reason)
        {
            check(store.ListCharacters(account).All(r=>CharStore.GetCera(r)==value),reason+" in memory");
            check(new CharStore(cfg,log,output).ListCharacters(account).All(r=>CharStore.GetCera(r)==value),reason+" in MySQL");
        }
        static byte[] Cart(uint product)
        {
            var request=new byte[19];request[2]=1;BitConverter.GetBytes(product).CopyTo(request,7);return request;
        }
        CharRow Commit(CharRow row,JsonObject root)=>(CharRow)typeof(CharStore).GetMethod("CommitCharacterState",
            BindingFlags.Instance|BindingFlags.NonPublic,null,[typeof(CharRow),typeof(string)],null)!.Invoke(store,[row,root.ToJsonString()])!;
        var options=new MySqlConnectionStringBuilder(MySqlNativeStorage.Connection(cfg));
        void Fault(string sql)
        {
            var start=new ProcessStartInfo("docker"){UseShellExecute=false,CreateNoWindow=true,RedirectStandardInput=true,RedirectStandardOutput=true,RedirectStandardError=true};
            foreach(var part in new[]{"exec","-i","dnf100-stage1-mysql","sh","-c","MYSQL_PWD=\"$MYSQL_ROOT_PASSWORD\" exec mysql -uroot "+options.Database})start.ArgumentList.Add(part);
            using var child=Process.Start(start)!;child.StandardInput.WriteLine(sql);child.StandardInput.Close();child.StandardOutput.ReadToEnd();child.StandardError.ReadToEnd();
            if(!child.WaitForExit(20000)||child.ExitCode!=0)throw new InvalidOperationException("Owned author-update SQL fault setup failed");
        }
        test("author shared cera survives switching characters and new creation",()=>
        {
            first=store.SetCera(account,first.Id,10000)!;Wallet(10000,"one account credit reaches both original characters");
            var third=store.CreateCharacter(account,"更丙"+suffix,0,2)!;
            check(CharStore.GetCera(third)==10000,"new character inherits current account balance without a new credit");
            player.Selected=Row(second.Id);Send(64,Cart(100018));
            check(frames(player).Single(f=>f.Class==1&&f.Op==64).Body[0]==1,"second character purchases through the actual original cash command");
            Wallet(9850,"one native purchase debits the account once");
            store.SetGold(account,first.Id,9876);Wallet(9850,"an unrelated gold save does not credit or debit cera");
        });
        test("shared cera stale plans and concurrent characters cannot double spend",()=>
        {
            var beforeA=Row(first.Id);var beforeB=Row(second.Id);
            var cart=NativeCashCart.Read(Cart(100018))!;
            var attempts=Task.WhenAll(new[]{beforeA,beforeB}.Select(row=>Task.Run(()=>store.PurchaseCashCart(row,cart,DateTimeOffset.UtcNow,out _)))).GetAwaiter().GetResult();
            check(attempts.Count(r=>r!=null)==1,"one competing precomputed wallet mirror becomes stale");Wallet(9700,"competing characters debit one accepted purchase");
            check(store.PurchaseCashCart(beforeB,cart,DateTimeOffset.UtcNow,out _)==null,"an older balance cannot overwrite a committed account debit");
            var fresh=Row(second.Id);check(store.PurchaseCashCart(fresh,cart,DateTimeOffset.UtcNow,out _)!=null,"refreshing the real second role permits its next valid purchase");Wallet(9550,"fresh second purchase has its own exact cost");
        });
        test("shared cera MySQL failure rolls back every character and retry",()=>
        {
            player.Selected=Row(second.Id);var before=player.Selected;
            Fault("CREATE TRIGGER audit_author_wallet_reject BEFORE UPDATE ON cn100_world FOR EACH ROW SIGNAL SQLSTATE '45000' SET MESSAGE_TEXT='synthetic shared-wallet failure';");
            try{Send(64,Cart(100018));check(frames(player).Single(f=>f.Class==1&&f.Op==64).Body[0]==0,"failed native purchase returns rejection");Wallet(9550,"rejected account debit preserves all mirrors");check(Row(second.Id).StateJson==before.StateJson,"rejected purchase grants no item");}
            finally{Fault("DROP TRIGGER IF EXISTS audit_author_wallet_reject;");}
            player.Selected=Row(second.Id);Send(64,Cart(100018));Wallet(9400,"same native purchase retries exactly once after SQL recovery");
        });
        test("shared cera mail receipt and character deletion retain the account wallet",()=>
        {
            long now=DateTimeOffset.UtcNow.ToUnixTimeSeconds();var before=Row(first.Id);
            var saved=store.ReceiveMail(before,901001,now,now+3600,now,[(0,3300,1,null)],0,25,out _);
            check(saved!=null,"synthetic native mail commits its actual cera attachment");Wallet(9425,"mail cera credits one account balance");
            check(store.ReceiveMail(saved!,901001,now,now+3600,now,[(0,3300,1,null)],0,25,out _)==null,"duplicate mail receipt gives no second cera credit");
            online.TryRemove(second.Id,out _);check(store.DeleteCharacter(account,second.Id),"synthetic second character can be deleted through normal native storage");
            var replacement=store.CreateCharacter(account,"更丁"+suffix,0,1)!;Wallet(9425,"deletion and replacement retain the same account wallet");
            player.Selected=replacement;online.TryAdd(replacement.Id,player);
        });
        test("author skill command edits persist exact learned commands and reject stale or truncated maps",()=>
        {
            player.Selected=Row(player.Selected!.Id);var learned=CharStore.GetSkills(player.Selected).First();
            byte[] request=[1,(byte)learned.Key,(byte)(learned.Key>>8),2,0,4];Send(331,request);
            check(frames(player).Single(f=>f.Class==1&&f.Op==331).Body[0]==1,"native C331 saves its valid full command map");
            var commands=CharStore.SkillCommands(new CharStore(cfg,log,output).FindCharacter(player.Selected.Id)!);
            check(commands.Count==1&&commands[learned.Key].SequenceEqual(new byte[]{0,4}),"reopen retains the exact original native key sequence");
            var before=player.Selected;Send(331,request[..^1]);check(frames(player).Single(f=>f.Class==1&&f.Op==331).Body[0]==0&&Row(before.Id).StateJson==before.StateJson,"truncated key sequence leaves the committed map intact");
            var stale=new GameSession{Authed=true,Account=account,Selected=before,Stream=new MemoryStream(),Phase="Town"};
            dispatch(stale,331,[0]).GetAwaiter().GetResult();check(Row(before.Id).StateJson==before.StateJson,"retired connection cannot erase skill commands");
            Send(331,[0]);check(frames(player).Single(f=>f.Class==1&&f.Op==331).Body[0]==1&&CharStore.SkillCommands(Row(before.Id)).Count==0,"explicit empty full map resets commands and persists");
        });
        test("author bindings use the original profession map and preserve incomplete saves",()=>
        {
            var body=NativeGameOptions.Counted(Encoding.ASCII.GetBytes("ATTACK\t45\nJUMP\t46\n"));Send(198,body);
            var saved=store.ReadNativeOptions(account).Character(player.Selected!.Id);
            check(saved.Bindings!.AsSpan().SequenceEqual(body.AsSpan(4)),"native complete binding profile commits once");
            check(frames(player).Count(f=>f.Class==0&&f.Op==440)==1&&frames(player).Single(f=>f.Op==440).Body[0]==0,"ordinary profession refreshes keyboard map zero");
            Send(198,body);check(!frames(player).Any(f=>f.Op==440),"duplicate binding save does not create an initialization loop");
            Send(198,NativeGameOptions.Counted(Encoding.ASCII.GetBytes("ATTACK\t99")));
            check(store.ReadNativeOptions(account).Character(player.Selected.Id).Bindings!.SequenceEqual(saved.Bindings)&&!frames(player).Any(f=>f.Op==440),"partial final binding line preserves the previous profile");
            check(new NativeCharacterOptions().BindingMessage(10)[0]==1&&new NativeCharacterOptions().BindingMessage(0)[0]==0,"empty creator and ordinary profiles initialize their own actual native maps");
        });
        test("author compact pet egg use refreshes its actual native creature position",()=>
        {
            var forms=(Dictionary<uint,PetProgress.Form>)typeof(PetProgress).GetField("Forms",BindingFlags.Static|BindingFlags.NonPublic)!.GetValue(null)!;
            var egg=forms.First(p=>p.Value is {Egg:true,Output:>0}&&PetProgress.Definition(p.Value.Output) is {Egg:false});
            var before=Row(player.Selected!.Id);var root=JsonNode.Parse(before.StateJson)!.AsObject();root["pet_inventory"]=JsonSerializer.SerializeToNode(new[]{PetProgress.New(0,egg.Key,98765)});player.Selected=Commit(before,root);
            byte[] body=new byte[10];BitConverter.GetBytes(98765u).CopyTo(body,2);BitConverter.GetBytes(egg.Key).CopyTo(body,6);Send(44,body);
            check(frames(player).Single(f=>f.Class==1&&f.Op==44).Body[0]==1&&PetInventory.Read(player.Selected!).Single().Item==egg.Value.Output,"actual ten-byte native request hatches the original egg in place");
            check(frames(player).Any(f=>f.Class==0&&f.Op==105)&&frames(player).Any(f=>f.Class==0&&f.Op==14&&f.Body[0]==7),"hatch publishes native creature details and its exact changed creature row");
            before=player.Selected!;Send(44,body);check(frames(player).Single(f=>f.Class==1&&f.Op==44).Body is {Length:12} rejected&&rejected[0]==0&&Row(before.Id).StateJson==before.StateJson,"duplicate egg click is rejected with complete native failure fields");
        });
        test("author empty active quest snapshot restores completed lookup before another notice",()=>
        {
            var send=typeof(GameServer).GetMethod("SendAsync",BindingFlags.Instance|BindingFlags.NonPublic)!;Clear();
            ((Task)send.Invoke(game,[player.Stream,player,(byte)0,(ushort)561,new byte[4],"audit-empty-active",false])!).GetAwaiter().GetResult();
            var sent=frames(player);check(sent.Count==2&&sent[0].Op==561&&sent[1].Op==342,"empty active list is followed immediately by the actual completed snapshot");
        });
        test("author medal packets preserve counted fields and do not inherit ordinary bag seals",()=>
        {
            uint medal=(uint)MedalDaphne.Data.Value.Flags.First(p=>!ModCatalog.HiddenFlag(p.Key)).Key;
            var gem=MedalDaphne.Data.Value.Gems.First(p=>p.Key>89999&&p.Key-89999<=ushort.MaxValue);
            byte[] sockets=new byte[8];BitConverter.GetBytes((ushort)(gem.Key-89999)).CopyTo(sockets,0);
            var craft=new Dictionary<int,CharStore.CraftState>{{65568,new(medal,Upgrade:5,Gems:Convert.ToHexString(sockets))}};
            var bagSeal=new Dictionary<int,(byte Count,byte[] Ids,byte[] W1,byte[] W2)>{{32,(1,[1],[2],[3])}};
            var actual=Packets.Mode1WithEquipment([(32,medal)],S100LogBytes.TownUserInfo549,null,bagSeal,craft);
            var clean=Packets.Mode1WithEquipment([(32,medal)],S100LogBytes.TownUserInfo549,null,null,craft);
            check(actual.SequenceEqual(clean),"ordinary bag slot 32 seal metadata never expands the equipped medal row");
            int at=134;check(BitConverter.ToUInt32(actual,at+1)==medal&&BitConverter.ToUInt32(actual,at+57)==8,"native equipped medal keeps its actual item and eight-byte socket length");
            check(actual.AsSpan(at+61,8).SequenceEqual(sockets)&&BitConverter.ToUInt32(actual,at+70)==5,"medal sockets occupy their original field while the following five-byte block length survives");
            var worn=Packets.WornUpdate14(32,32,medal);check(BitConverter.ToUInt32(worn,3+6)==999999998u,"native changed medal uses its original equipment quantity sentinel");
        });
        test("author claimed mail retains its letter without a ghost attachment row",()=>
        {
            player.Selected=Row(player.Selected!.Id);ulong mail=game.GmSendMailAsync(player.Selected.Id,account,3300,1,0,"原生已领验证","合成数据").GetAwaiter().GetResult();
            Send(96,[]);var before=frames(player).Single(f=>f.Class==0&&f.Op==97).Body;check(BitConverter.ToUInt16(before,0)==1,"unclaimed native letter exposes exactly one real attachment");
            var claim=new byte[12];BitConverter.GetBytes(1u).CopyTo(claim,0);BitConverter.GetBytes(mail).CopyTo(claim,4);Send(95,claim);
            Send(96,[]);var after=frames(player).Single(f=>f.Class==0&&f.Op==97).Body;
            check(after[0]==0&&BitConverter.ToUInt16(after,2)==0&&BitConverter.ToUInt16(after,4)==1,"after actual extraction the native letter stays while its clickable attachment list becomes empty");
        });
        online.TryRemove(player.Selected!.Id,out _);
        // This last case deliberately abandons the old in-memory revision after
        // restoring two owned rows to the author's legacy per-character format.
        test("legacy cera migration sums old balances once and persists before later reopen",()=>
        {
            string legacy="legacy"+suffix;store.CreateAccount(legacy,"synthetic-legacy-wallet");var a=store.CreateCharacter(legacy,"旧甲"+suffix,0,0)!;var b=store.CreateCharacter(legacy,"旧乙"+suffix,0,1)!;
            using(var db=new MySqlConnection(MySqlNativeStorage.Connection(cfg)))
            {
                db.Open();using var transaction=db.BeginTransaction();
                using(var command=new MySqlCommand("UPDATE cn100_world SET revision=revision+1,globals_json=JSON_REMOVE(globals_json,@path) WHERE singleton=1",db,transaction))
                {command.Parameters.AddWithValue("path","$.AccountCera.\""+legacy+"\"");command.ExecuteNonQuery();}
                foreach(var (role,amount) in new[]{(a,100),(b,200)})
                {
                    var state=JsonNode.Parse(role.StateJson)!.AsObject();state["cera"]=amount;
                    using var command=new MySqlCommand("UPDATE cn100_characters SET snapshot_json=@json WHERE character_id=@id",db,transaction);command.Parameters.AddWithValue("json",JsonSerializer.Serialize(role with{StateJson=state.ToJsonString()}));command.Parameters.AddWithValue("id",role.Id);command.ExecuteNonQuery();
                }
                transaction.Commit();
            }
            var reopened=new CharStore(cfg,log,output);check(reopened.ListCharacters(legacy).All(r=>CharStore.GetCera(r)==300),"legacy two balances sum to one normalized account wallet");
            reopened.SetGold(legacy,a.Id,123);check(new CharStore(cfg,log,output).ListCharacters(legacy).All(r=>CharStore.GetCera(r)==300),"after one real MySQL save later reopening does not sum mirrored balances again");
        });
    }
}
