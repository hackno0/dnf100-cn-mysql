using System.Collections.Concurrent;
using System.Diagnostics;
using System.Text.Json;
using FreshRoot;
using MySqlConnector;

internal static class SewingCartAuditCases
{
    internal static void Run(AppConfig cfg,CharStore store,FileLog log,string output,GameServer game,
        ConcurrentDictionary<int,GameSession> online,Action<string,Action> test,Action<bool,string> check,
        Func<GameSession,ushort,byte[],Task> dispatch,Func<GameSession,List<(byte Class,ushort Op,byte[] Body)>> frames)
    {
        var activities=store.ActivitySwitches;var original=activities.Read();
        void Enabled(bool enabled) {var current=activities.Read();activities.Update(current.Revision,true,[new(427,"奇迹缝纫机",enabled)]);}
        string suffix=Guid.NewGuid().ToString("N")[..8],account="sewcart"+suffix;
        store.CreateAccount(account,"synthetic-sewing-cart-only");var role=store.CreateCharacter(account,"缝"+suffix,0,0,0)!;
        role=store.SetCera(account,role.Id,100000)!;
        var player=new GameSession{Authed=true,Account=account,Selected=role,Stream=new MemoryStream(),Phase="Town",Town=38,Area=1,GamePort=10019};
        online.TryAdd(role.Id,player);
        static byte[] Cart(params uint[] products) {
            var body=new byte[4+15*products.Length];body[2]=(byte)products.Length;
            for(int i=0;i<products.Length;i++)BitConverter.GetBytes(products[i]).CopyTo(body,7+15*i);
            return body;
        }
        void Send(byte[] body){((MemoryStream)player.Stream!).SetLength(0);dispatch(player,64,body).GetAwaiter().GetResult();}
        long Held(long item)=>CharStore.GetInventory(player.Selected!).Where(row=>row.ItemId==item).Sum(row=>row.Count);
        CharRow Reopen()=>new CharStore(cfg,log,output).FindCharacter(role.Id)!;
        void Rejected(byte[] body,string name) {
            var before=player.Selected!;Send(body);
            check(frames(player).Single(frame=>frame.Class==1&&frame.Op==64).Body[0]==0,name+" returns native rejection");
            check(player.Selected!.StateJson==before.StateJson&&Reopen().StateJson==before.StateJson,name+" preserves wallet and both item containers");
        }
        var database=new MySqlConnectionStringBuilder(MySqlNativeStorage.Connection(cfg)).Database;
        void Fault(string sql) {
            var start=new ProcessStartInfo("docker"){UseShellExecute=false,CreateNoWindow=true,RedirectStandardInput=true,RedirectStandardOutput=true,RedirectStandardError=true};
            foreach(string part in new[]{"exec","-i","dnf100-stage1-mysql","sh","-c","MYSQL_PWD=\"$MYSQL_ROOT_PASSWORD\" exec mysql -uroot "+database})start.ArgumentList.Add(part);
            using var child=Process.Start(start)!;child.StandardInput.WriteLine(sql);child.StandardInput.Close();child.StandardOutput.ReadToEnd();child.StandardError.ReadToEnd();
            if(!child.WaitForExit(20000)||child.ExitCode!=0)throw new InvalidOperationException("Owned sewing-cart SQL fault setup failed");
        }
        try
        {
            Enabled(true);
            test("sewing checkout preserves the actual requested payment and complete native rows",()=>{
                foreach(var (field,value,name) in new[]{(0,1,"unsupported currency"),(4,1,"coupon payment"),(5,1,"avatar attribute on ordinary thread"),(6,1,"avatar period on ordinary thread")}) {
                    var body=Cart(1999002);body[field]=(byte)value;Rejected(body,name);
                }
                Rejected(Cart(1999001,1999002)[..^1],"truncated thread row");
                Rejected([..Cart(1999001),0],"unclaimed checkout suffix");
            });
            test("sewing basket replies complete the entire mixed-quantity checkout once",()=>{
                var before=player.Selected!;long machines=Held(CharStore.SewingMachine),threads=Held(CharStore.SewingThread);
                Send(Cart(1999001,1999002,1999002));var replies=frames(player).Where(frame=>frame.Class==1&&frame.Op==64).ToArray();
                check(replies.Length==2&&replies.All(frame=>frame.Body[0]==1),"each distinct sewing product receives a native success");
                check(replies.All(frame=>BitConverter.ToUInt32(frame.Body,10)==3)&&BitConverter.ToUInt32(replies[^1].Body,14)==3,
                    "native completion counters refer to all three checkout rows");
                check(CharStore.GetCera(player.Selected!)==CharStore.GetCera(before)-3300&&Held(CharStore.SewingMachine)==machines+1&&Held(CharStore.SewingThread)==threads+2,
                    "one machine and two threads use their exact original catalog prices and containers");
                check(Reopen().StateJson==player.Selected!.StateJson,"sewing checkout persists exact contents and debit after reopening MySQL");
            });
            test("sewing and ordinary goods share their complete checkout and activity eligibility",()=>{
                var before=player.Selected!;long machines=Held(CharStore.SewingMachine),ordinary=Held(15);
                Send(Cart(1999001,100018));
                check(frames(player).Count(frame=>frame.Class==1&&frame.Op==64&&frame.Body[0]==1)==2&&Held(CharStore.SewingMachine)==machines+1&&Held(15)==ordinary+1,
                    "enabled sewing and ordinary goods arrive together");
                check(CharStore.GetCera(player.Selected!)==CharStore.GetCera(before)-450,"mixed checkout pays the sum of both original prices");
                Enabled(false);Rejected(Cart(1999001,100018),"closed sewing activity in a mixed cart");
                before=player.Selected!;
                check(store.PurchaseCashCart(before,NativeCashCart.Read(Cart(1999001,100018))!,DateTimeOffset.UtcNow,out _)==null&&Reopen().StateJson==before.StateJson,
                    "direct native purchase planning also preserves assets while sewing is closed");
                Enabled(true);player.SpecialRunKind=11;
                try{Rejected(Cart(1999001,100018),"sewing checkout in a special run");}finally{player.SpecialRunKind=0;}
            });
            test("sewing checkout SQL failure preserves the whole order and permits one recovered retry",()=>{
                Fault("CREATE TRIGGER audit_sewing_cart_reject BEFORE UPDATE ON cn100_world FOR EACH ROW SIGNAL SQLSTATE '45000' SET MESSAGE_TEXT='synthetic sewing checkout failure';");
                try{Rejected(Cart(1999001,1999002,1999002),"failed sewing journal write");}
                finally{Fault("DROP TRIGGER IF EXISTS audit_sewing_cart_reject;");}
                var before=player.Selected!;long machines=Held(CharStore.SewingMachine),threads=Held(CharStore.SewingThread);Send(Cart(1999001,1999002,1999002));
                check(Held(CharStore.SewingMachine)==machines+1&&Held(CharStore.SewingThread)==threads+2&&CharStore.GetCera(player.Selected!)==CharStore.GetCera(before)-3300,
                    "recovered original checkout grants only its exact order and charge");
            });
            test("competing sewing checkout plans cannot duplicate an order or spend a stale wallet",()=>{
                var before=player.Selected!;long machines=Held(CharStore.SewingMachine);var cart=NativeCashCart.Read(Cart(1999001,1999002))!;
                var attempts=Task.WhenAll(Enumerable.Range(0,2).Select(ordinal=>Task.Run(()=>store.PurchaseCashCart(before,cart,DateTimeOffset.UtcNow,out _)))).GetAwaiter().GetResult();
                check(attempts.Count(row=>row!=null)==1,"only one competing original snapshot commits its checkout");player.Selected=store.FindCharacter(role.Id)!;
                check(Held(CharStore.SewingMachine)==machines+1&&CharStore.GetCera(player.Selected)==CharStore.GetCera(before)-1800&&Reopen().StateJson==player.Selected.StateJson,
                    "the surviving order has one durable charge and one machine copy");
            });
        }
        finally
        {
            online.TryRemove(role.Id,out _);activities.Update(activities.Read().Revision,original.MasterEnabled,original.Events);
        }
    }
}
