using System.Collections.Concurrent;
using System.IO.Compression;
using System.Diagnostics;
using System.Reflection;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using FreshRoot;
using MySqlConnector;

internal static class GiftAuditCases
{
    internal static void Run(AppConfig cfg,CharStore store,FileLog log,string output,GameServer game,
        ConcurrentDictionary<int,GameSession> online,Action<string,Action> test,Action<bool,string> check,
        Func<GameSession,ushort,byte[],Task> dispatch,
        Func<GameSession,List<(byte Class,ushort Op,byte[] Body)>> frames)
    {
        string suffix=Guid.NewGuid().ToString("N")[..8],account="gift"+suffix;store.CreateAccount(account,"synthetic-gift-only");
        var role=store.CreateCharacter(account,"盒"+suffix,0,0,0)!;role=store.SetLevel(account,role.Id,100)!;
        var session=new GameSession{Authed=true,Account=account,Selected=role,Roster=store.ListCharacters(account),Stream=new MemoryStream(),Phase="Town",Town=38,Area=1,GamePort=10019};online.TryAdd(role.Id,session);
        using var stream=typeof(GiftCatalog).Assembly.GetManifestResourceStream("FreshRoot.gift-resources.json.gz")!;
        using var gzip=new GZipStream(stream,CompressionMode.Decompress);var definitions=JsonSerializer.Deserialize<Dictionary<long,string>>(gzip)!;
        var results=new List<object>();var failures=new List<object>();long now=DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        static byte[] Open(int slot,ushort opcode,int count=1)=>opcode==510?[(byte)slot,(byte)(slot>>8),0]:[(byte)slot,(byte)(slot>>8),..BitConverter.GetBytes(count)];
        test("every fixed or random cash-shop gift can plan a complete native opening",()=>{
            foreach(var (product,offer) in CashShopCatalog.Offers.Where(pair=>pair.Value.Cera>0&&definitions.ContainsKey(pair.Value.Item))) {
                string text=definitions[offer.Item];
                bool fixedPackage=text.Contains("`[usable cera package]`",StringComparison.Ordinal);
                bool random=text.Contains("`[booster]`",StringComparison.Ordinal)||text.Contains("`[booster random]`",StringComparison.Ordinal);
                if(!fixedPackage&&!random)continue;
                var minimum=Regex.Match(text,@"(?m)^\[minimum level\]\s*\r?\n\s*(\d+)");
                var maximum=Regex.Match(text,@"(?m)^\[maximum level\]\s*\r?\n\s*(\d+)");
                int level=Math.Clamp(maximum.Success?int.Parse(maximum.Groups[1].Value):100,minimum.Success?Math.Clamp(int.Parse(minimum.Groups[1].Value),1,100):1,100);
                if(session.Selected!.Level!=level)session.Selected=store.SetLevel(account,role.Id,level)!;
                var before=session.Selected!;var added=store.AddInventoryItem(account,role.Id,offer.Item,1);session.Selected=added.Row!;
                if(session.Selected==null){failures.Add(new{product,offer.Item,reason="gift fixture delivery rejected"});continue;}
                ushort opcode=fixedPackage?(ushort)510:(ushort)160;
                try {
                    var plan=GiftCatalog.Build(session.Selected,Open(added.Slot,opcode),opcode,now,0);
                    check(plan.Source==offer.Item&&plan.OpenCount==1&&plan.Rewards.Count>0,$"product {product} plans its original positive contents");
                    var original=CharStore.GetInventory(session.Selected).Where(item=>item.ItemId==offer.Item).Sum(item=>item.Count);
                    var remaining=plan.Inventory.Where(item=>item.ItemId==offer.Item).Sum(item=>item.Count);
                    check(remaining==original-1,$"product {product} consumes one source and preserves the rest of its stack");
                    var preview=CharStore.PreviewGift(session.Selected,plan);
                    check(preview!=null&&store.FindCharacter(role.Id)!.StateJson==session.Selected.StateJson,$"product {product} planning does not persist partial rewards");
                    results.Add(new{product,offer.Item,opcode,rewards=plan.Rewards.Count});
                }catch(Exception error){failures.Add(new{product,offer.Item,opcode,reason=error.GetBaseException().Message});}
            }
            File.WriteAllText(Path.Combine(output,"cash-gift-plans.json"),JsonSerializer.Serialize(new{results,failures},new JsonSerializerOptions{WriteIndented=true}));
            check(failures.Count==0,"all original currently priced fixed/random gift entries produce a complete source/reward plan");
        });
        test("native batch gift consumes only its selected source stack",()=>{
            const long item=490710158;var added=store.AddInventoryItem(account,role.Id,item,5);session.Selected=added.Row!;
            var original=session.Selected!;
            var plan=GiftCatalog.Build(original,Open(added.Slot,160,5),160,now,0);
            long held=CharStore.GetInventory(original).Where(row=>row.ItemId==item).Sum(row=>row.Count);
            check(plan.OpenCount==5&&plan.Source==item&&plan.Inventory.Where(row=>row.ItemId==item).Sum(row=>row.Count)==held-5,"five openings consume five original source items");
            var saved=store.CommitGift(original,plan);check(saved!=null&&store.CommitGift(original,plan)==null,"whole batch commits once against its expected native revision");session.Selected=saved!;
            check(new CharStore(cfg,log,output).FindCharacter(role.Id)!.StateJson==saved!.StateJson,"batch rewards and source remainder persist together");
        });
        test("a full native bag leaves fixed-package source and all rewards untouched",()=>{
            const long item=490710138;session.Selected=store.AddInventoryItem(account,role.Id,item,1).Row!;
            var source=CharStore.GetInventory(session.Selected).First(row=>row.ItemId==item);var original=session.Selected!;
            var root=JsonNode.Parse(original.StateJson)!.AsObject();var inventory=CharStore.GetInventory(original);
            var range=CharStore.BagRange(original,item);inventory.RemoveAll(row=>row.Slot is >=3 and <=8||row.Slot>=range.Start&&row.Slot<=range.End);
            for(int slot=range.Start;slot<=range.End;slot++)inventory.Add((slot,slot==range.Start?item:21,1));
            for(int slot=3;slot<=8;slot++)inventory.Add((slot,21,1));
            root["inventory"]=JsonSerializer.SerializeToNode(inventory.Select(row=>new long[]{row.Slot,row.ItemId,row.Count}));
            var commit=typeof(CharStore).GetMethod("CommitCharacterState",BindingFlags.Instance|BindingFlags.NonPublic,null,[typeof(CharRow),typeof(string)],null)!;
            session.Selected=(CharRow)commit.Invoke(store,[original,root.ToJsonString()])!;string full=session.Selected.StateJson;
            dispatch(session,510,Open(range.Start,510)).GetAwaiter().GetResult();
            check(frames(session).Last(frame=>frame.Class==1&&frame.Op==510).Body[0]==0&&store.FindCharacter(role.Id)!.StateJson==full,"three-output fixed package cannot consume its source when only one freed slot fits");
            session.Selected=(CharRow)commit.Invoke(store,[session.Selected,original.StateJson])!;
        });
        test("MySQL failure preserves fixed gift for one successful retry",()=>{
            const long item=490710857;var added=store.AddInventoryItem(account,role.Id,item,1);session.Selected=added.Row!;var before=session.Selected;
            var plan=GiftCatalog.Build(before!,Open(added.Slot,510),510,now,0);
            var options=new MySqlConnectionStringBuilder(MySqlNativeStorage.Connection(cfg));
            void Fault(string sql) {
                var info=new ProcessStartInfo("docker"){UseShellExecute=false,CreateNoWindow=true,RedirectStandardInput=true,RedirectStandardOutput=true,RedirectStandardError=true};
                foreach(string part in new[]{"exec","-i","dnf100-stage1-mysql","sh","-c","MYSQL_PWD=\"$MYSQL_ROOT_PASSWORD\" exec mysql -uroot "+options.Database})info.ArgumentList.Add(part);
                using var child=Process.Start(info)!;child.StandardInput.WriteLine(sql);child.StandardInput.Close();child.StandardOutput.ReadToEnd();child.StandardError.ReadToEnd();
                if(!child.WaitForExit(20000)||child.ExitCode!=0)throw new InvalidOperationException("Synthetic gift trigger setup failed");
            }
            Fault("CREATE TRIGGER audit_gift_reject BEFORE UPDATE ON cn100_characters FOR EACH ROW SIGNAL SQLSTATE '45000' SET MESSAGE_TEXT='synthetic gift failure';");
            try{check(store.CommitGift(before!,plan)==null&&store.FindCharacter(role.Id)!.StateJson==before!.StateJson,"failed 11-item package write leaves exact source and inventory intact");}
            finally{Fault("DROP TRIGGER IF EXISTS audit_gift_reject;");}
            session.Selected=store.CommitGift(before!,plan)!;
            check(session.Selected!=null&&store.CommitGift(before!,plan)==null,"same fixed package plan succeeds once after storage recovers");
        });
        test("ordinary fixed gift cannot be opened through a replaced connection",()=>{
            const long item=490710857;
            var added=store.AddInventoryItem(account,role.Id,item,1);session.Selected=added.Row!;
            var stale=new GameSession{Authed=true,Account=account,Selected=session.Selected,Roster=session.Roster,Stream=new MemoryStream(),Phase="Town",Town=38,Area=1,GamePort=10019};
            string before=session.Selected!.StateJson;dispatch(stale,510,Open(added.Slot,510)).GetAwaiter().GetResult();
            check(store.FindCharacter(role.Id)!.StateJson==before,"old game connection cannot consume package or grant its contents");
        });
        online.TryRemove(role.Id,out _);
    }
}
