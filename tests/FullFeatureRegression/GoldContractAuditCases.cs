using System.Collections.Concurrent;
using System.Diagnostics;
using System.Text.Json;
using FreshRoot;
using MySqlConnector;

internal static class GoldContractAuditCases
{
    internal static void Run(AppConfig cfg,CharStore store,FileLog log,string output,GameServer game,
        ConcurrentDictionary<int,GameSession> online,Action<string,Action> test,Action<bool,string> check,
        Func<GameSession,ushort,byte[],Task> dispatch,Func<GameSession,List<(byte Class,ushort Op,byte[] Body)>> frames)
    {
        string suffix=Guid.NewGuid().ToString("N")[..8],account="goldcontract"+suffix;store.CreateAccount(account,"synthetic-gold-contract-only");var people=new List<GameSession>();
        for(int n=0;n<2;n++)
        {
            var row=store.CreateCharacter(account,"约"+n+suffix,0,n,0)!;row=store.SetGold(account,row.Id,100000000)!;
            var s=new GameSession{Authed=true,Account=account,Selected=row,Stream=new MemoryStream(),Phase="Town",Town=38,Area=1,GamePort=10019};people.Add(s);online.TryAdd(row.Id,s);
        }
        static byte[] Cart(uint product,int quantity=1){var b=new byte[4+15*quantity];b[2]=(byte)quantity;for(int n=0;n<quantity;n++)BitConverter.GetBytes(product).CopyTo(b,7+15*n);return b;}
        void Send(GameSession s,byte[] b){((MemoryStream)s.Stream!).SetLength(0);dispatch(s,64,b).GetAwaiter().GetResult();}
        bool Ack(GameSession s)=>frames(s).Last(f=>f.Class==1&&f.Op==64).Body[0]==1;
        void Fault(string sql){string db=new MySqlConnectionStringBuilder(MySqlNativeStorage.Connection(cfg)).Database;var p=new ProcessStartInfo("docker"){UseShellExecute=false,CreateNoWindow=true,RedirectStandardInput=true,RedirectStandardOutput=true,RedirectStandardError=true};
            foreach(string a in new[]{"exec","-i","dnf100-stage1-mysql","sh","-c","MYSQL_PWD=\"$MYSQL_ROOT_PASSWORD\" exec mysql -uroot "+db})p.ArgumentList.Add(a);
            using var child=Process.Start(p)!;child.StandardInput.WriteLine(sql);child.StandardInput.Close();child.StandardOutput.ReadToEnd();child.StandardError.ReadToEnd();if(!child.WaitForExit(20000)||child.ExitCode!=0)throw new InvalidOperationException("Owned gold-contract fault setup failed");}
        try
        {
            test("all four original gold contract products buy their original duration without consuming CERA",()=>{
                var s=people[0];foreach(uint product in new uint[]{105770,105771,105772,103061})
                {
                    var (item,gold)=CharStore.GoldContract(product);byte type=PremiumContracts.Rules[item].Type;long old=store.PremiumExpirations(account).GetValueOrDefault(type),low=DateTimeOffset.UtcNow.ToUnixTimeSeconds();var before=s.Selected!;
                    Send(s,Cart(product,2));long high=DateTimeOffset.UtcNow.ToUnixTimeSeconds(),until=store.PremiumExpirations(account)[type];
                    check(Ack(s)&&CharStore.GetGold(s.Selected!)==CharStore.GetGold(before)-2*gold&&CharStore.GetCera(s.Selected!)==CharStore.GetCera(before),$"original gold product {product} charges two exact gold prices and retains shared CERA");
                    check(until>=Math.Max(low,old)+14*86400&&until<=Math.Max(high,old)+14*86400&&!CharStore.GetInventory(s.Selected!).Any(i=>i.ItemId==item),$"original gold product {product} actually grants fourteen days to the account rather than an invisible inventory token");
                    var reopened=new CharStore(cfg,log,output);check(reopened.PremiumExpirations(account)[type]==until&&reopened.FindCharacter(s.Selected!.Id)!.StateJson==s.Selected.StateJson&&reopened.FindCharacter(people[1].Selected!.Id)!.StateJson==people[1].Selected!.StateJson,
                        $"original gold product {product} persists the shared expiration and only the paying character's wallet");
                    check(frames(s).Any(f=>f.Class==0&&f.Op==1755),$"original gold product {product} publishes the actual native contract panel");
                }
            });
            test("another actual character of the same account extends the same original contract balance",()=>{
                var s=people[1];const uint product=105770;var (item,gold)=CharStore.GoldContract(product);byte type=PremiumContracts.Rules[item].Type;long old=store.PremiumExpirations(account)[type];var before=s.Selected!;var other=people[0].Selected!;
                Send(s,Cart(product));check(Ack(s)&&store.PremiumExpirations(account)[type]==old+7*86400&&CharStore.GetGold(s.Selected!)==CharStore.GetGold(before)-gold,"the second real character pays its own gold and extends the one shared future expiry");
                check(store.FindCharacter(other.Id)!.StateJson==other.StateJson,"another character's original wallet and inventory are not rewritten by the shared contract");
            });
            test("gold contract storage failure leaves both the exact wallet and account expiration untouched",()=>{
                var s=people[0];var before=s.Selected!;var old=store.PremiumExpirations(account);Fault("CREATE TRIGGER audit_gold_contract_reject BEFORE UPDATE ON cn100_world FOR EACH ROW SIGNAL SQLSTATE '45000' SET MESSAGE_TEXT='synthetic gold contract failure';");
                try{Send(s,Cart(105770));check(!Ack(s)&&s.Selected!.StateJson==before.StateJson&&JsonSerializer.Serialize(store.PremiumExpirations(account).OrderBy(p=>p.Key))==JsonSerializer.Serialize(old.OrderBy(p=>p.Key)),"last-ledger SQL rejection leaves the exact character payment and contract durations intact");}
                finally{Fault("DROP TRIGGER IF EXISTS audit_gold_contract_reject;");}
                var reopened=new CharStore(cfg,log,output);check(reopened.FindCharacter(before.Id)!.StateJson==before.StateJson&&JsonSerializer.Serialize(reopened.PremiumExpirations(account).OrderBy(p=>p.Key))==JsonSerializer.Serialize(old.OrderBy(p=>p.Key)),"independent reopening sees no partial contract or gold debit");
                Send(s,Cart(105770));check(Ack(s)&&store.PremiumExpirations(account)[22]==old[22]+7*86400,"the unchanged native contract request extends once after MySQL recovery");
            });
            test("concurrent gold purchases from different original account characters preserve both legitimate extensions",()=>{
                var a=people[0].Selected!;var b=people[1].Selected!;long old=store.PremiumExpirations(account)[22];int price=CharStore.GoldContract(105770).Gold;
                var tasks=new[]{Task.Run(()=>store.PurchaseGoldContract(a,105770,1)),Task.Run(()=>store.PurchaseGoldContract(b,105770,1))};Task.WaitAll(tasks);
                check(tasks.All(t=>t.Result!=null)&&store.PremiumExpirations(account)[22]==old+14*86400,"two different paying characters keep both original seven-day account contract purchases");
                var reopened=new CharStore(cfg,log,output);check(CharStore.GetGold(reopened.FindCharacter(a.Id)!)==CharStore.GetGold(a)-price&&CharStore.GetGold(reopened.FindCharacter(b.Id)!)==CharStore.GetGold(b)-price&&reopened.PremiumExpirations(account)[22]==old+14*86400,
                    "both legitimate concurrent gold payments and the one accumulated account expiry survive reopening");
            });
        }
        finally{foreach(var s in people)online.TryRemove(s.Selected!.Id,out _);}
    }
}
