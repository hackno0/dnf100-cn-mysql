using System.Collections.Concurrent;
using System.Text.Json;
using System.Diagnostics;
using MySqlConnector;
using FreshRoot;

internal static class BattlePassCartAuditCases
{
    internal static void Run(AppConfig cfg,CharStore store,FileLog log,string output,GameServer game,ConcurrentDictionary<int,GameSession> online,
        Action<string,Action> test,Action<bool,string> check,Func<GameSession,ushort,byte[],Task> dispatch,Func<GameSession,List<(byte Class,ushort Op,byte[] Body)>> frames)
    {
        var activities=store.ActivitySwitches;var settings=activities.Read();activities.Update(settings.Revision,true,settings.Events.Select(entry=>entry.Id==2520?entry with{Enabled=true}:entry).ToArray());
        string suffix=Guid.NewGuid().ToString("N")[..8];int index=0;var created=new List<GameSession>();
        GameSession Role()
        {
            string account="passcart"+(index++)+suffix;store.CreateAccount(account,"synthetic-pass-cart");var row=store.CreateCharacter(account,"探"+index+suffix,0,0,0)!;row=store.SetCera(account,row.Id,100000)!;
            var player=new GameSession{Authed=true,Account=account,Selected=row,Roster=store.ListCharacters(account),Stream=new MemoryStream(),Phase="Town",Town=38,Area=1,GamePort=10019};online.TryAdd(row.Id,player);created.Add(player);return player;
        }
        byte[] Cart(params uint[] products){var body=new byte[4+15*products.Length];body[2]=(byte)products.Length;for(int i=0;i<products.Length;i++)BitConverter.GetBytes(products[i]).CopyTo(body,7+15*i);return body;}
        void Send(GameSession player,byte[] body){((MemoryStream)player.Stream!).SetLength(0);dispatch(player,64,body).GetAwaiter().GetResult();}
        bool Accepted(GameSession player)=>frames(player).Where(frame=>frame.Class==1&&frame.Op==64).All(frame=>frame.Body[0]==1)&&frames(player).Any(frame=>frame.Class==1&&frame.Op==64);
        var cat=BattlePassCatalog.Value;var certificate=CashShopCatalog.Offers.First(pair=>pair.Value.Item==cat.Certificate&&pair.Value.Cera>0);var package=CashShopCatalog.Offers.First(pair=>pair.Value.Item==cat.Package&&pair.Value.Cera>0);
        var premium=Role();var deluxe=Role();
        test("native mixed cart can activate an original battle-pass certificate with ordinary goods atomically",()=>
        {
            var before=premium.Selected!;Send(premium,Cart(100014,certificate.Key));var pass=store.GetBattlePass(before.AccountId);
            check(Accepted(premium)&&pass.Premium&&!pass.LuxuryPurchased,"mixed ordinary item and original certificate activate the real premium account track");
            check(CharStore.GetCera(premium.Selected!)==CharStore.GetCera(before)-600-certificate.Value.Cera&&CharStore.GetInventory(premium.Selected!).Any(item=>item.ItemId==14&&item.Count==1),"exact mixed purchase price and original ordinary product commit together");
            check(pass.Daily.Count==6&&pass.Weekly.Count==6&&pass.Seasonal.Count==32&&frames(premium).Any(frame=>frame.Op==1850),"native pass panels refresh from complete actual account mission state");
            var reload=new CharStore(cfg,log,output);check(reload.GetBattlePass(before.AccountId).Premium&&reload.FindCharacter(before.Id)!.StateJson==premium.Selected!.StateJson,"complete account contract and wallet survive independent MySQL reopen");
        });
        test("native mixed deluxe activation uses original level fifty and rejects duplicate account effects",()=>
        {
            var before=deluxe.Selected!;Send(deluxe,Cart(package.Key,100018));var pass=store.GetBattlePass(before.AccountId);
            check(Accepted(deluxe)&&pass is {Premium:true,LuxuryPurchased:true,Level:50,Experience:0},"mixed deluxe package activates premium and original level fifty in one purchase");
            check(CharStore.GetCera(deluxe.Selected!)==CharStore.GetCera(before)-150-package.Value.Cera,"deluxe mixed purchase pays exact original two-product price");
            string paid=deluxe.Selected!.StateJson;long revision=pass.Revision;Send(deluxe,Cart(100014,package.Key));
            check(!Accepted(deluxe)&&store.FindCharacter(before.Id)!.StateJson==paid&&store.GetBattlePass(before.AccountId).Revision==revision,"repeated deluxe account effect cancels the whole new cart without buying its ordinary prefix");
        });
        test("duplicate premium contracts inside one native cart have no partial account activation",()=>
        {
            var player=Role();var before=player.Selected!;Send(player,Cart(100014,certificate.Key,certificate.Key));
            check(!Accepted(player)&&!store.GetBattlePass(before.AccountId).Premium&&store.FindCharacter(before.Id)!.StateJson==before.StateJson,"same contract repeated inside one cart rejects both account and character changes");
        });
        test("last-world SQL failure rolls back original account pass activation with its whole cash cart",()=>
        {
            var player=Role();var before=player.Selected!;var options=new MySqlConnectionStringBuilder(MySqlNativeStorage.Connection(cfg));
            void Fault(string sql)
            {
                var info=new ProcessStartInfo("docker"){UseShellExecute=false,CreateNoWindow=true,RedirectStandardInput=true,RedirectStandardOutput=true,RedirectStandardError=true};
                foreach(string part in new[]{"exec","-i","dnf100-stage1-mysql","sh","-c","MYSQL_PWD=\"$MYSQL_ROOT_PASSWORD\" exec mysql -uroot "+options.Database})info.ArgumentList.Add(part);
                using var process=Process.Start(info)!;process.StandardInput.WriteLine(sql);process.StandardInput.Close();process.StandardOutput.ReadToEnd();process.StandardError.ReadToEnd();
                if(!process.WaitForExit(20000)||process.ExitCode!=0)throw new InvalidOperationException("Synthetic mixed battle-pass trigger failed");
            }
            Fault("CREATE TRIGGER audit_pass_cart_reject BEFORE UPDATE ON cn100_world FOR EACH ROW SIGNAL SQLSTATE '45000' SET MESSAGE_TEXT='synthetic pass cart failure';");
            try
            {
                Send(player,Cart(100014,package.Key));var reload=new CharStore(cfg,log,output);
                check(!Accepted(player)&&reload.FindCharacter(before.Id)!.StateJson==before.StateJson&&!reload.GetBattlePass(before.AccountId).Premium,
                    "last account-ledger SQL write failure leaves goods wallet and pass activation completely unchanged");
            }
            finally{Fault("DROP TRIGGER IF EXISTS audit_pass_cart_reject;");}
            Send(player,Cart(100014,package.Key));check(Accepted(player)&&store.GetBattlePass(before.AccountId).LuxuryPurchased,
                "same original mixed cart retries one complete activation after SQL recovery");
        });
        test("closed original battle-pass activity never activates through a mixed cart",()=>
        {
            var player=Role();var before=player.Selected!;var current=activities.Read();activities.Update(current.Revision,true,current.Events.Select(entry=>entry.Id==2520?entry with{Enabled=false}:entry).ToArray());
            try{Send(player,Cart(100014,certificate.Key));check(!Accepted(player)&&store.FindCharacter(before.Id)!.StateJson==before.StateJson&&!store.GetBattlePass(before.AccountId).Premium,
                "the original activity switch rejects complete mixed purchase without a paid item prefix");}
            finally{current=activities.Read();activities.Update(current.Revision,true,current.Events.Select(entry=>entry.Id==2520?entry with{Enabled=true}:entry).ToArray());}
        });
        foreach(var player in created)online.TryRemove(player.Selected!.Id,out _);
    }
}
