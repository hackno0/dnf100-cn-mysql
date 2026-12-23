using System.Collections.Concurrent;
using System.Diagnostics;
using System.Reflection;
using System.Text.Json;
using System.Text.Json.Nodes;
using FreshRoot;
using MySqlConnector;

internal static class CashCartAuditCases
{
    internal static void Run(AppConfig cfg,CharStore store,FileLog log,string output,GameServer game,
        ConcurrentDictionary<int,GameSession> online,Action<string,Action> test,Action<bool,string> check,
        Func<GameSession,ushort,byte[],Task> dispatch,
        Func<GameSession,List<(byte Class,ushort Op,byte[] Body)>> frames)
    {
        string suffix=Guid.NewGuid().ToString("N")[..8],account="carta"+suffix;
        store.CreateAccount(account,"synthetic-cart-only");store.CreateCharacter(account,"购"+suffix,0,0,1);
        var row=store.ListCharacters(account).Single();row=store.SetCera(account,row.Id,10000)!;
        var a=new GameSession{Authed=true,Account=account,Selected=row,Stream=new MemoryStream(),Phase="Town",Town=1,Area=1,GamePort=10019};
        online.TryAdd(row.Id,a);
        static byte[] Cart(params uint[] products) {
            var body=new byte[4+15*products.Length];body[2]=(byte)products.Length;
            for(int i=0;i<products.Length;i++)BitConverter.GetBytes(products[i]).CopyTo(body,7+15*i);
            return body;
        }
        static long Held(CharRow role,long item)=>CharStore.GetInventory(role).Where(i=>i.ItemId==item).Sum(i=>i.Count);
        void Clear()=>((MemoryStream)a.Stream!).SetLength(0);
        void Send(byte[] body)=>dispatch(a,64,body).GetAwaiter().GetResult();
        CharRow Reload()=>new CharStore(cfg,log,output).FindCharacter(row.Id)!;
        CharRow FixtureState(CharRow expected,string state)=>(CharRow)typeof(CharStore).GetMethod("CommitCharacterState",
            BindingFlags.Instance|BindingFlags.NonPublic,null,[typeof(CharRow),typeof(string)],null)!.Invoke(store,[expected,state])!;
        test("native mixed cash cart buys different products atomically",()=>{
            var before=a.Selected!;dispatch(a,64,Cart(100014,100018)).GetAwaiter().GetResult();
            var replies=frames(a).Where(f=>f.Class==1&&f.Op==64).ToArray();
            check(replies.Length==2&&replies.All(f=>f.Body[0]==1),"each purchased commodity receives native success");
            check(Held(a.Selected!,14)==Held(before,14)+1&&Held(a.Selected!,15)==Held(before,15)+1,"both distinct native items delivered");
            check(CharStore.GetCera(a.Selected!)==CharStore.GetCera(before)-750,"whole cart pays the catalog sum once");
            check(replies.Any(f=>BitConverter.ToUInt32(f.Body,10)==2&&BitConverter.ToUInt32(f.Body,14)==2),"one final reply completes the entire native cart wait");
            var reloaded=new CharStore(cfg,log,output).FindCharacter(row.Id)!;
            check(reloaded.StateJson==a.Selected!.StateJson,"cart state durable in MySQL");
        });
        test("invalid or unaffordable cash cart never buys its valid prefix",()=>{
            Clear();var before=a.Selected!;Send(Cart(100014,int.MaxValue));
            check(frames(a).Single(f=>f.Class==1&&f.Op==64).Body[0]==0&&a.Selected!.StateJson==before.StateJson,"unknown second product cancels first product");
            check(Reload().StateJson==before.StateJson,"unknown product writes no wallet or inventory");
            a.Selected=store.SetCera(account,row.Id,100)!;before=a.Selected;Clear();Send(Cart(100014,100018));
            var failed=frames(a).Single(f=>f.Class==1&&f.Op==64).Body;
            check(failed[0]==0&&BitConverter.ToUInt16(failed,1)==11&&Reload().StateJson==before.StateJson,"insufficient whole-cart balance returns native money failure without partial purchase");
            a.Selected=store.SetCera(account,row.Id,10000)!;
        });
        test("truncated or forged cash cart metadata is rejected before charging",()=>{
            Clear();var before=a.Selected!;Send(Cart(100014,100018)[..^1]);
            check(frames(a).Any(f=>f.Class==1&&f.Op==64&&f.Body[0]==0)&&Reload().StateJson==before.StateJson,"truncated variable-length row is not reinterpreted as a shorter cart");
            Clear();var forged=Cart(100014);forged[4]=1;Send(forged);
            check(frames(a).Single(f=>f.Class==1&&f.Op==64).Body[0]==0&&Reload().StateJson==before.StateJson,"coupon mode without a real coupon never falls back to a cash charge");
            Clear();var extra=Cart(100014).Concat(new byte[]{0}).ToArray();Send(extra);
            check(Reload().StateJson==before.StateJson,"unclaimed trailing bytes do not create a sale");
        });
        test("full native inventory rejects the entire mixed cash cart",()=>{
            var before=a.Selected!;var bag=CharStore.GetInventory(before);var range=CharStore.BagRange(before,14);
            bag.RemoveAll(item=>item.Slot is >=3 and <=8||item.Slot>=range.Start&&item.Slot<=range.End);
            for(int slot=range.Start;slot<=range.End;slot++)bag.Add((slot,21,1));
            for(int slot=3;slot<=8;slot++)bag.Add((slot,21,1));
            var root=JsonNode.Parse(before.StateJson)!.AsObject();root["inventory"]=JsonSerializer.SerializeToNode(bag.Select(item=>new long[]{item.Slot,item.ItemId,item.Count}));
            a.Selected=FixtureState(before,root.ToJsonString());
            var full=a.Selected!;Clear();Send(Cart(100014,100018));
            check(frames(a).Single(f=>f.Class==1&&f.Op==64).Body[0]==0&&Reload().StateJson==full.StateJson,"full bag preserves complete wallet and inventory");
            a.Selected=FixtureState(full,before.StateJson);
        });
        test("mixed native avatar cart keeps separate attributes and periods",()=>{
            using var resource=typeof(AvatarOptionRules).Assembly.GetManifestResourceStream("FreshRoot.avatar-option-rules.json")!;
            var rules=JsonSerializer.Deserialize<Dictionary<long,AvatarOptionRules.Rule>>(resource)!;
            var style=CashShopCatalog.AvatarOffers.First(pair=>pair.Value.Period==1&&pair.Value.Cera>0&&
                rules.TryGetValue(pair.Value.Item,out var rule)&&rule.Jobs.Contains("swordman")&&rule.Options.Length>=2&&
                rule.Options.Where(value=>value is >=0 and <255).Distinct().Count()>=2);
            var options=rules[style.Value.Item].Options.Where(value=>value is >=0 and <255).Distinct().Take(2).ToArray();
            var body=Cart(style.Key,style.Key);body[5]=(byte)options[0];body[6]=style.Value.Period;body[20]=(byte)options[1];body[21]=style.Value.Period;
            var before=a.Selected!;int old=CharStore.GetAvatarInventory(before).Count;Clear();Send(body);
            var avatars=CharStore.GetAvatarInventory(a.Selected!).Skip(old).ToArray();
            check(avatars.Length==2&&avatars.Select(item=>item.Ability).Order().SequenceEqual(options.Order()),"identical style copies retain their own selected attributes");
            check(avatars.All(item=>item.Period==1&&item.PurchasedAt>DateTimeOffset.UtcNow.AddMinutes(-1).ToUnixTimeSeconds()),"native duration and purchase timestamps retained");
            check(CharStore.GetCera(a.Selected!)==CharStore.GetCera(before)-2*style.Value.Cera,"avatar cart charges both selected copies");
            check(Reload().StateJson==a.Selected!.StateJson,"avatar choices survive reopening MySQL");
        });
        test("account service and ordinary goods share one cash-cart transaction",()=>{
            var before=a.Selected!;long now=DateTimeOffset.UtcNow.ToUnixTimeSeconds();Clear();Send(Cart(100537,100018));
            check(frames(a).Where(f=>f.Class==1&&f.Op==64).Count()==2&&frames(a).Where(f=>f.Class==1&&f.Op==64).All(f=>f.Body[0]==1),"service and physical good both receive native purchase replies");
            check(store.RecoveryExpires(a.Selected!)>=now+7*86400&&store.RecoveryExpires(a.Selected!)<=now+7*86400+2,"account service gains its real seven-day expiry");
            check(Held(a.Selected!,2681929)==Held(before,2681929)&&Held(a.Selected!,15)==Held(before,15)+1,"service is activated without a fictitious inventory item");
            check(CharStore.GetCera(a.Selected!)==CharStore.GetCera(before)-310&&new CharStore(cfg,log,output).RecoveryExpires(a.Selected!)==store.RecoveryExpires(a.Selected!),"service expiry and complete debit survive reopening MySQL");
        });
        test("native name decoration and avatar expansion mix with ordinary goods",()=>{
            var before=a.Selected!;Clear();Send(Cart(100615,100018));
            var name=CharStore.CurrentNameTag(a.Selected!);
            check(name.Item==CashShopCatalog.Offers[100615].Item&&name.Until>=DateTimeOffset.UtcNow.AddDays(7).ToUnixTimeSeconds()-2,"name decoration activates its real seven-day term");
            check(Held(a.Selected!,CashShopCatalog.Offers[100615].Item)==Held(before,CashShopCatalog.Offers[100615].Item)&&Held(a.Selected!,15)==Held(before,15)+1,"visual service is not incorrectly delivered as a bag item");
            var expansion=CashShopCatalog.Offers.First(pair=>CharStore.AvatarExpansionTarget(pair.Value.Item)==1);
            before=a.Selected!;Clear();Send(Cart(expansion.Key,100018));
            check(CharStore.AvatarExtraSlots(a.Selected!)==8&&CharStore.GetCera(a.Selected!)==CharStore.GetCera(before)-expansion.Value.Cera-150,"avatar expansion and companion goods debit once");
            check(Reload().StateJson==a.Selected!.StateJson,"visual and avatar-capacity edits are durable");
        });
        test("account cargo and backpack upgrades mix atomically with goods",()=>{
            a.Selected=store.SetLevel(account,row.Id,60)!;a.Selected=store.SetGold(account,row.Id,10000000)!;
            a.Selected=store.CreateAccountCargo(a.Selected)!;a.Selected=store.UpgradeAccountCargo(a.Selected)!;
            check(store.AccountCargoCapacity(account)==8,"synthetic fixture reached actual initial purchasable account-cargo stage");
            var before=a.Selected!;Clear();Send(Cart(100534,100018));
            check(store.AccountCargoCapacity(account)==16&&CharStore.GetCera(a.Selected!)==CharStore.GetCera(before)-CashShopCatalog.Offers[100534].Cera-150,"account cargo and companion goods share complete debit");
            check(new CharStore(cfg,log,output).AccountCargoCapacity(account)==16,"account cargo capacity survives reopening MySQL");
            before=a.Selected!;Clear();Send(Cart(101098,100018));
            check(CharStore.GetExpansionStage(a.Selected!)==1&&Held(a.Selected!,15)==Held(before,15)+1,"backpack upgrade keeps its native stage and companion item");
            before=a.Selected!;Clear();Send(Cart(100534,100018));
            check(frames(a).Single(f=>f.Class==1&&f.Op==64).Body[0]==0&&Reload().StateJson==before.StateJson,"repeating an already-owned cargo stage cancels whole cart");
        });
        test("gold-priced contract and elf ticket mix with cash goods",()=>{
            a.Selected=store.SetGold(account,row.Id,10000000)!;var before=a.Selected!;Clear();Send(Cart(105770,ElfResolveOrb.Product,100018));
            check(frames(a).Count(f=>f.Class==1&&f.Op==64&&f.Body[0]==1)==3,"all gold and cash rows receive native purchase replies");
            check(CharStore.GetGold(a.Selected!)==CharStore.GetGold(before)-4000000&&CharStore.GetCera(a.Selected!)==CharStore.GetCera(before)-150,"gold and cash wallets each pay their own catalog amount");
            long until=store.PremiumExpirations(account).GetValueOrDefault((byte)22);
            check(until>=DateTimeOffset.UtcNow.AddDays(7).ToUnixTimeSeconds()-2&&Held(a.Selected!,490706833)==Held(before,490706833),"gold contract activates account entitlement without fictitious item");
            check(Held(a.Selected!,ElfResolveOrb.Ticket)==Held(before,ElfResolveOrb.Ticket)+1&&new CharStore(cfg,log,output).PremiumExpirations(account).GetValueOrDefault((byte)22)==until,"elf ticket and premium account expiry persist together");
        });
        test("weekly cash limit is shared across rows and survives restart",()=>{
            a.Selected=store.SetCera(account,row.Id,100000)!;var before=a.Selected!;Clear();Send(Cart(106051,106051,100018));
            check(frames(a).Where(f=>f.Class==1&&f.Op==64).All(f=>f.Body[0]==1)&&Held(a.Selected!,490710156)==Held(before,490710156)+2,"two allowed weekly copies and ordinary item buy together");
            before=a.Selected!;Clear();Send(Cart(106051,100018));
            check(frames(a).Single(f=>f.Class==1&&f.Op==64).Body[0]==0&&Reload().StateJson==before.StateJson,"over-limit weekly row cancels its ordinary companion");
            var reopened=new CharStore(cfg,log,output);var saved=reopened.FindCharacter(row.Id)!;
            check(reopened.PurchaseCashCart(saved,NativeCashCart.Read(Cart(106051,100018))!,DateTimeOffset.UtcNow,out _)==null,"weekly account receipt remains enforced after restart");
        });
        test("monthly cash limit is atomic with its companion goods",()=>{
            var before=a.Selected!;Clear();Send(Cart(106044,100018));
            check(Held(a.Selected!,490706390)==Held(before,490706390)+1,"permanent item uses its own correct monthly SKU");
            before=a.Selected!;Clear();Send(Cart(106044,100018));
            check(frames(a).Single(f=>f.Class==1&&f.Op==64).Body[0]==0&&Reload().StateJson==before.StateJson,"monthly repeat gives neither companion goods nor extra debit");
        });
        test("simultaneous cash carts cannot overwrite the same character revision",()=>{
            var before=a.Selected!;var cart=NativeCashCart.Read(Cart(100014,100018))!;
            var attempts=Task.WhenAll(Enumerable.Range(0,2).Select(ordinal=>Task.Run(()=>store.PurchaseCashCart(before,cart,DateTimeOffset.UtcNow,out _)))).GetAwaiter().GetResult();
            check(attempts.Count(result=>result!=null)==1,"one stale competing character plan is rejected");
            a.Selected=store.FindCharacter(row.Id)!;
            check(CharStore.GetCera(a.Selected)==CharStore.GetCera(before)-750&&Held(a.Selected,14)==Held(before,14)+1,"concurrency produces one complete sale");
        });
        test("MySQL write failure rolls back cash limits, wallet and grants",()=>{
            var options=new MySqlConnectionStringBuilder(MySqlNativeStorage.Connection(cfg));
            void Fault(string sql) {
                var info=new ProcessStartInfo("docker"){UseShellExecute=false,CreateNoWindow=true,RedirectStandardInput=true,RedirectStandardOutput=true,RedirectStandardError=true};
                foreach(string part in new[]{"exec","-i","dnf100-stage1-mysql","sh","-c","MYSQL_PWD=\"$MYSQL_ROOT_PASSWORD\" exec mysql -uroot "+options.Database})info.ArgumentList.Add(part);
                using var child=Process.Start(info)!;child.StandardInput.WriteLine(sql);child.StandardInput.Close();child.StandardOutput.ReadToEnd();child.StandardError.ReadToEnd();
                if(!child.WaitForExit(20000)||child.ExitCode!=0)throw new InvalidOperationException("Synthetic cart trigger setup failed");
            }
            var before=a.Selected!;
            Fault("CREATE TRIGGER audit_cart_reject BEFORE UPDATE ON cn100_world FOR EACH ROW SIGNAL SQLSTATE '45000' SET MESSAGE_TEXT='synthetic cart failure';");
            try {
                Clear();Send(Cart(106045,100018));
                check(frames(a).Single(f=>f.Class==1&&f.Op==64).Body[0]==0&&a.Selected!.StateJson==before.StateJson&&Reload().StateJson==before.StateJson,"storage failure preserves both memory and MySQL character state");
                long expiry=store.RecoveryExpires(before);Clear();Send(Cart(100537,100018));
                check(store.RecoveryExpires(before)==expiry&&new CharStore(cfg,log,output).RecoveryExpires(before)==expiry&&Reload().StateJson==before.StateJson,"failed service cart preserves account expiry as well as character assets");
            }finally{Fault("DROP TRIGGER IF EXISTS audit_cart_reject;");}
            Clear();Send(Cart(106045,100018));
            check(frames(a).Where(f=>f.Class==1&&f.Op==64).All(f=>f.Body[0]==1),"failed transaction does not consume monthly purchase allowance");
        });
        online.TryRemove(row.Id,out _);
    }
}
