using System.Collections.Concurrent;
using System.Diagnostics;
using System.Text.Json;
using FreshRoot;
using MySqlConnector;

internal static class KingBoxAuditCases
{
    internal static void Run(AppConfig cfg,CharStore store,FileLog log,string output,GameServer game,
        ConcurrentDictionary<int,GameSession> online,Action<string,Action> test,Action<bool,string> check,
        Func<GameSession,ushort,byte[],Task> dispatch,Func<GameSession,List<(byte Class,ushort Op,byte[] Body)>> frames)
    {
        string suffix=Guid.NewGuid().ToString("N")[..7];int number=0;var players=new List<GameSession>();
        GameSession Role(string? account=null,int slot=0)
        {
            string tag=(number++).ToString("X");if(account==null){account="kingbox"+tag+suffix;store.CreateAccount(account,"synthetic-original-king-box");}
            var row=store.CreateCharacter(account,"王"+tag+suffix,0,slot,0)!;row=store.SetGold(account,row.Id,10000000)!;
            var s=new GameSession{Authed=true,Account=account,Selected=row,Stream=new MemoryStream(),Phase="Town",Town=38,Area=1,GamePort=10019};players.Add(s);online.TryAdd(row.Id,s);return s;
        }
        static byte[] Buy(){var b=new byte[19];b[2]=1;BitConverter.GetBytes(105773u).CopyTo(b,7);return b;}
        static byte[] Open(int source)=>[..BitConverter.GetBytes((ushort)source),1,0,0,0];
        void Send(GameSession s,ushort op,byte[] b){((MemoryStream)s.Stream!).SetLength(0);dispatch(s,op,b).GetAwaiter().GetResult();}
        bool Ack(GameSession s,ushort op)=>frames(s).Last(f=>f.Class==1&&f.Op==op).Body[0]==1;
        long Held(GameSession s)=>CharStore.GetInventory(s.Selected!).Where(i=>i.ItemId==CharStore.KingContractBox).Sum(i=>i.Count);
        void Fault(string sql){string db=new MySqlConnectionStringBuilder(MySqlNativeStorage.Connection(cfg)).Database;var p=new ProcessStartInfo("docker"){UseShellExecute=false,CreateNoWindow=true,RedirectStandardInput=true,RedirectStandardOutput=true,RedirectStandardError=true};
            foreach(string a in new[]{"exec","-i","dnf100-stage1-mysql","sh","-c","MYSQL_PWD=\"$MYSQL_ROOT_PASSWORD\" exec mysql -uroot "+db})p.ArgumentList.Add(a);
            using var child=Process.Start(p)!;child.StandardInput.WriteLine(sql);child.StandardInput.Close();child.StandardOutput.ReadToEnd();child.StandardError.ReadToEnd();if(!child.WaitForExit(20000)||child.ExitCode!=0)throw new InvalidOperationException("Owned original king-box fault setup failed");}
        try
        {
            test("the original weekly gold box buys one actual daily-expiring source and opens all four native contracts",()=>{
                var s=Role();var other=Role(s.Account,1);var before=s.Selected!;Send(s,64,Buy());
                check(Ack(s,64)&&Held(s)==1&&CharStore.GetGold(s.Selected!)==8500000&&CharStore.GetCera(s.Selected!)==CharStore.GetCera(before),"original product105773 charges1500000 gold and creates one real source without spending shared CERA");
                var expiry=store.PremiumExpirations(s.Account!);int source=CharStore.GetInventory(s.Selected!).Single(i=>i.ItemId==CharStore.KingContractBox).Slot;long low=DateTimeOffset.UtcNow.ToUnixTimeSeconds();
                Send(s,160,Open(source));long high=DateTimeOffset.UtcNow.ToUnixTimeSeconds();
                check(Ack(s,160)&&Held(s)==0,"the actual original booster C160 consumes the purchased contract box once");
                var saved=store.PremiumExpirations(s.Account!);check(new byte[]{22,27,84,97}.All(type=>saved.GetValueOrDefault(type)>=Math.Max(low,expiry.GetValueOrDefault(type))+3*86400&&
                    saved.GetValueOrDefault(type)<=Math.Max(high,expiry.GetValueOrDefault(type))+3*86400),"the original box actually grants all four three-day contracts to its real shared account");
                string paid=s.Selected!.StateJson;Send(s,160,Open(source));check(!Ack(s,160)&&s.Selected.StateJson==paid&&JsonSerializer.Serialize(store.PremiumExpirations(s.Account!).OrderBy(p=>p.Key))==JsonSerializer.Serialize(saved.OrderBy(p=>p.Key)),"a consumed original contract box cannot grant another set of shared durations");
                var beforeOther=other.Selected!;Send(other,64,Buy());check(!Ack(other,64)&&other.Selected!.StateJson==beforeOther.StateJson&&Held(other)==0,"the original one-per-account shop week cannot be bypassed through a second actual character");
                var reopened=new CharStore(cfg,log,output);check(reopened.FindCharacter(s.Selected.Id)!.StateJson==s.Selected.StateJson&&JsonSerializer.Serialize(reopened.PremiumExpirations(s.Account!).OrderBy(p=>p.Key))==JsonSerializer.Serialize(saved.OrderBy(p=>p.Key)),"the actual box consumption four account contracts and purchase limit survive reopening");
            });
            test("purchase and opening storage failures retain the actual gold box and all original account entitlements",()=>{
                var s=Role();var before=s.Selected!;Fault("CREATE TRIGGER audit_king_buy_reject BEFORE UPDATE ON cn100_world FOR EACH ROW SIGNAL SQLSTATE '45000' SET MESSAGE_TEXT='synthetic king box purchase failure';");
                try{Send(s,64,Buy());check(!Ack(s,64)&&s.Selected!.StateJson==before.StateJson&&Held(s)==0,"SQL purchase failure spends no gold source or weekly account allowance");}finally{Fault("DROP TRIGGER IF EXISTS audit_king_buy_reject;");}
                Send(s,64,Buy());check(Ack(s,64)&&Held(s)==1&&CharStore.GetGold(s.Selected!)==8500000,"the unchanged original weekly purchase succeeds once after SQL recovery");
                int source=CharStore.GetInventory(s.Selected!).Single(i=>i.ItemId==CharStore.KingContractBox).Slot;before=s.Selected!;var contracts=store.PremiumExpirations(s.Account!);
                Fault("CREATE TRIGGER audit_king_open_reject BEFORE UPDATE ON cn100_world FOR EACH ROW SIGNAL SQLSTATE '45000' SET MESSAGE_TEXT='synthetic king box opening failure';");
                try{Send(s,160,Open(source));check(!Ack(s,160)&&s.Selected!.StateJson==before.StateJson&&JsonSerializer.Serialize(store.PremiumExpirations(s.Account!).OrderBy(p=>p.Key))==JsonSerializer.Serialize(contracts.OrderBy(p=>p.Key)),"SQL opening failure retains the real box and every account expiration");}finally{Fault("DROP TRIGGER IF EXISTS audit_king_open_reject;");}
                Send(s,160,Open(source));check(Ack(s,160)&&Held(s)==0&&store.PremiumExpirations(s.Account!).Count==4,"the same native original source opens exactly one contract set after SQL recovery");
                check(new CharStore(cfg,log,output).FindCharacter(s.Selected!.Id)!.StateJson==s.Selected.StateJson,"the recovered actual box purchase and opening persist as one exact character state");
            });
            test("the original account-wide shop week resets at Monday0600 China across two actual characters",()=>{
                var a=Role();var b=Role(a.Account,1);var boundary=new DateTimeOffset(2026,12,21,6,0,0,TimeSpan.FromHours(8));
                var first=store.PurchaseKingBox(a.Selected!,1,boundary.AddSeconds(-1));check(first!=null,"original late-Sunday shop week can buy one real box");a.Selected=first!.Row;
                check(store.PurchaseKingBox(b.Selected!,1,boundary.AddSeconds(-1))==null,"another actual character cannot duplicate the previous shop week's one box");
                var second=store.PurchaseKingBox(b.Selected!,1,boundary);check(second!=null,"Monday0600 China opens one new original shop allowance");b.Selected=second!.Row;
                check(store.PurchaseKingBox(a.Selected!,1,boundary)==null,"the new original Monday week remains one shared box across both characters");
                var reopened=new CharStore(cfg,log,output);check(reopened.PurchaseKingBox(reopened.FindCharacter(a.Selected.Id)!,1,boundary)==null&&CharStore.GetGold(reopened.FindCharacter(a.Selected.Id)!)==8500000&&CharStore.GetGold(reopened.FindCharacter(b.Selected.Id)!)==8500000,
                    "the two actual weeks' gold purchases and one-account limits survive MySQL reopening");
            });
            test("competing original characters cannot both buy the same remaining weekly gold box",()=>{
                var a=Role();var b=Role(a.Account,1);var at=DateTimeOffset.UtcNow;
                var tasks=new[]{Task.Run(()=>store.PurchaseKingBox(a.Selected!,1,at)),Task.Run(()=>store.PurchaseKingBox(b.Selected!,1,at))};Task.WaitAll(tasks);
                check(tasks.Count(t=>t.Result!=null)==1,"one original account shop allowance accepts exactly one concurrent character purchase");a.Selected=store.FindCharacter(a.Selected!.Id)!;b.Selected=store.FindCharacter(b.Selected!.Id)!;
                check(Held(a)+Held(b)==1&&CharStore.GetGold(a.Selected)+CharStore.GetGold(b.Selected)==18500000,"competing weekly purchases save one real gold payment and one actual box across the account");
            });
        }
        finally{foreach(var s in players)online.TryRemove(s.Selected!.Id,out _);}
    }
}
