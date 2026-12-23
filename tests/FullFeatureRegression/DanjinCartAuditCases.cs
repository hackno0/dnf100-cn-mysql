using System.Collections.Concurrent;
using System.Diagnostics;
using System.Text.Json;
using FreshRoot;
using MySqlConnector;

internal static class DanjinCartAuditCases
{
    internal static void Run(AppConfig cfg,CharStore store,FileLog log,string output,GameServer game,
        ConcurrentDictionary<int,GameSession> online,Action<string,Action> test,Action<bool,string> check,
        Func<GameSession,ushort,byte[],Task> dispatch,Func<GameSession,List<(byte Class,ushort Op,byte[] Body)>> frames)
    {
        var activity=store.ActivitySwitches;var old=activity.Read();void Enabled(bool value){var current=activity.Read();activity.Update(current.Revision,true,[new(2636,"土罐经典",value)]);}
        string suffix=Guid.NewGuid().ToString("N")[..8],account="danjincart"+suffix;store.CreateAccount(account,"synthetic-original-danjin-cart");var row=store.CreateCharacter(account,"罐"+suffix,0,0,0)!;row=store.SetGold(account,row.Id,100000000)!;row=store.SetCera(account,row.Id,1000000)!;
        var s=new GameSession{Authed=true,Account=account,Selected=row,Stream=new MemoryStream(),Phase="Town",Town=38,Area=1,GamePort=10019};online.TryAdd(row.Id,s);
        static byte[] Cart(params uint[] products){var b=new byte[4+15*products.Length];b[2]=(byte)products.Length;for(int n=0;n<products.Length;n++)BitConverter.GetBytes(products[n]).CopyTo(b,7+15*n);return b;}
        void Send(byte[] b){((MemoryStream)s.Stream!).SetLength(0);dispatch(s,64,b).GetAwaiter().GetResult();}
        long Held(long item)=>CharStore.GetInventory(s.Selected!).Where(i=>i.ItemId==item).Sum(i=>i.Count);
        void Reject(byte[] b,string label){var before=s.Selected!;Send(b);var reply=frames(s).Single(f=>f.Class==1&&f.Op==64).Body;
            check(reply[0]==0&&s.Selected!.StateJson==before.StateJson&&new CharStore(cfg,log,output).FindCharacter(row.Id)!.StateJson==before.StateJson,label);
            int total=b[2]>1?b[2]:0;check(BitConverter.ToUInt32(reply,12)==total&&BitConverter.ToUInt32(reply,16)==total,label+" completes the same rejected native row count");}
        void Fault(string sql){string db=new MySqlConnectionStringBuilder(MySqlNativeStorage.Connection(cfg)).Database;var p=new ProcessStartInfo("docker"){UseShellExecute=false,CreateNoWindow=true,RedirectStandardInput=true,RedirectStandardOutput=true,RedirectStandardError=true};
            foreach(string a in new[]{"exec","-i","dnf100-stage1-mysql","sh","-c","MYSQL_PWD=\"$MYSQL_ROOT_PASSWORD\" exec mysql -uroot "+db})p.ArgumentList.Add(a);
            using var child=Process.Start(p)!;child.StandardInput.WriteLine(sql);child.StandardInput.Close();child.StandardOutput.ReadToEnd();child.StandardError.ReadToEnd();if(!child.WaitForExit(20000)||child.ExitCode!=0)throw new InvalidOperationException("Owned original Danjin cart fault setup failed");}
        try
        {
            Enabled(true);
            test("all five original Danjin products pay their original gold or CERA and grant every native bonus",()=>{
                foreach(uint product in Enumerable.Range(106198,5).Select(i=>(uint)i))
                {
                    var offer=CharStore.DanjinSale(product);var before=s.Selected!;long potion=Held(490711012),notes=Held(490711013),keys=Held(490711014);Send(Cart(product));
                    check(frames(s).Single(f=>f.Class==1&&f.Op==64).Body[0]==1&&CharStore.GetGold(s.Selected!)==CharStore.GetGold(before)-offer.Gold&&CharStore.GetCera(s.Selected!)==CharStore.GetCera(before)-offer.Cera,$"original Danjin product {product} charges its exact original wallet component");
                    check(Held(490711012)==potion+(offer.Item==490711012?offer.Count:0)&&Held(490711013)==notes+(offer.Item==490711012?offer.Count:0)&&Held(490711014)==keys+offer.Count,$"original Danjin product {product} actually grants the complete potion notebook and key quantities");
                    check(new CharStore(cfg,log,output).FindCharacter(row.Id)!.StateJson==s.Selected.StateJson,$"original Danjin product {product} complete purchased assets survive MySQL reopening");
                }
            });
            test("a mixed original Danjin basket acknowledges the complete native row count only after every group",()=>{
                Send(Cart(106198,106199,106199,106202));var replies=frames(s).Where(f=>f.Class==1&&f.Op==64).ToArray();
                check(replies.Length==3&&replies.All(f=>f.Body[0]==1&&BitConverter.ToUInt32(f.Body,10)==4)&&
                    replies.Select(f=>BitConverter.ToUInt32(f.Body,14)).SequenceEqual(new uint[]{1,3,4}),"the original four-row mixed Danjin basket reports one shared total and processed1/3/4 rather than declaring each group complete early");
            });
            test("the original Danjin activity and native cart metadata reject unavailable purchases without payment",()=>{
                Enabled(false);Reject(Cart(106198,106199),"closed original Danjin activity cannot charge its basket");Enabled(true);
                var b=Cart(106198);b[0]=1;Reject(b,"unsupported native wallet cannot charge a Danjin basket");b=Cart(106198);b[4]=1;Reject(b,"unsupported per-row payment cannot charge a Danjin product");
                s.SpecialRunKind=11;Reject(Cart(106198),"an active special run cannot charge a Danjin basket");s.SpecialRunKind=0;
            });
            test("Danjin and ordinary original goods share their actual complete checkout without losing bonuses",()=>{
                var before=s.Selected!;long keys=Held(490711014),potion=Held(490711012),notes=Held(490711013),ordinary=Held(15);Send(Cart(106198,100018,106199));
                var replies=frames(s).Where(f=>f.Class==1&&f.Op==64).ToArray();check(replies.Length==3&&replies.All(f=>f.Body[0]==1&&BitConverter.ToUInt32(f.Body,10)==3)&&BitConverter.ToUInt32(replies[^1].Body,14)==3,
                    "mixed native Danjin/ordinary checkout publishes the real whole-order completion");
                check(Held(490711014)==keys+11&&Held(490711012)==potion+11&&Held(490711013)==notes+11&&Held(15)==ordinary+1&&CharStore.GetCera(s.Selected!)==CharStore.GetCera(before)-3250,
                    "mixed original checkout grants every actual bonus and one ordinary item for the exact combined price");
                Enabled(false);Reject(Cart(106198,100018),"closed original Danjin activity cannot be circumvented by mixing an ordinary product");Enabled(true);
            });
            test("Danjin mixed-cart SQL failure retains the complete order and bonuses for its exact original retry",()=>{
                byte[] body=Cart(106198,106199,106202);Fault("CREATE TRIGGER audit_danjin_cart_reject BEFORE UPDATE ON cn100_world FOR EACH ROW SIGNAL SQLSTATE '45000' SET MESSAGE_TEXT='synthetic Danjin cart failure';");
                try{Reject(body,"last-ledger SQL failure keeps all potion bonuses keys and both wallets unchanged");}finally{Fault("DROP TRIGGER IF EXISTS audit_danjin_cart_reject;");}
                var before=s.Selected!;long potion=Held(490711012),notes=Held(490711013),keys=Held(490711014);Send(body);
                check(Held(490711012)==potion+11&&Held(490711013)==notes+11&&Held(490711014)==keys+12&&CharStore.GetGold(s.Selected!)==CharStore.GetGold(before)-1200000&&CharStore.GetCera(s.Selected!)==CharStore.GetCera(before)-3100,"the unchanged original mixed order retries its exact twelve keys eleven potions/notebooks and original prices");
            });
            test("concurrent original Danjin baskets keep one complete purchase from one expected wallet",()=>{
                var before=s.Selected!;long keys=Held(490711014);var tasks=Enumerable.Range(0,2).Select(n=>Task.Run(()=>store.PurchaseDanjin(before,[106198,106199],out _))).ToArray();Task.WaitAll(tasks);
                check(tasks.Count(t=>t.Result!=null)==1,"one expected original Danjin wallet accepts exactly one concurrent basket");s.Selected=store.FindCharacter(row.Id)!;
                check(Held(490711014)==keys+11&&CharStore.GetCera(s.Selected)==CharStore.GetCera(before)-3100&&new CharStore(cfg,log,output).FindCharacter(row.Id)!.StateJson==s.Selected.StateJson,"concurrent original Danjin plans save one complete set of bonuses and one actual payment");
            });
        }
        finally{online.TryRemove(row.Id,out _);var current=activity.Read();activity.Update(current.Revision,old.MasterEnabled,old.Events);}
    }
}
