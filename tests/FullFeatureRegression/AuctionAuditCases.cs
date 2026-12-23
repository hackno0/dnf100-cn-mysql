using System.Collections.Concurrent;
using System.Diagnostics;
using System.Reflection;
using System.Text.Json;
using System.Text.Json.Nodes;
using FreshRoot;
using MySqlConnector;

internal static class AuctionAuditCases
{
    internal static void Run(AppConfig cfg,CharStore store,FileLog log,string output,GameServer game,
        ConcurrentDictionary<int,GameSession> online,Action<string,Action> test,Action<bool,string> check,
        Func<GameSession,ushort,byte[],Task> dispatch,
        Func<GameSession,List<(byte Class,ushort Op,byte[] Body)>> frames)
    {
        cfg.Market.Enabled=true;cfg.Market.RegistrationDeposit=10000;
        string suffix=Guid.NewGuid().ToString("N")[..8];
        GameSession Role(string tag) {
            string account="auction"+tag+suffix;store.CreateAccount(account,"synthetic-auction-only");
            var row=store.CreateCharacter(account,"拍"+tag+suffix,0,0,0)!;row=store.SetLevel(account,row.Id,100)!;row=store.SetGold(account,row.Id,10000000)!;
            var session=new GameSession{Authed=true,Account=account,Selected=row,Stream=new MemoryStream(),Phase="Town",Town=1,Area=1,GamePort=10019};online.TryAdd(row.Id,session);return session;
        }
        var a=Role("a");var b=Role("b");var c=Role("c");var people=new[]{a,b,c};
        a.Selected=store.AddInventoryItem(a.Account!,a.Selected!.Id,3300,100).Row!;
        void Clear(){foreach(var session in people)((MemoryStream)session.Stream!).SetLength(0);}
        void Send(GameSession actor,ushort op,byte[] body)=>dispatch(actor,op,body).GetAwaiter().GetResult();
        byte[] Reply(GameSession actor,ushort op)=>frames(actor).Last(frame=>frame.Class==1&&frame.Op==op).Body;
        static byte[] Register(int slot,int item,int quantity,int starting,int buyout,int hours=24) {
            var packet=new byte[40];BitConverter.GetBytes((ushort)slot).CopyTo(packet,2);
            foreach(var (at,value) in new[]{(4,item),(8,quantity),(12,starting),(16,buyout),(20,buyout<0?-1:buyout/quantity),(24,hours)})BitConverter.GetBytes(value).CopyTo(packet,at);
            return packet;
        }
        static byte[] Query(int item) {
            var packet=new byte[191];packet[7]=1;BitConverter.GetBytes(item).CopyTo(packet,10);return packet;
        }
        static byte[] Buy(ulong key,int amount,int quantity,int item) {
            var packet=new byte[20];BitConverter.GetBytes(amount).CopyTo(packet,0);BitConverter.GetBytes(quantity).CopyTo(packet,4);
            BitConverter.GetBytes(key).CopyTo(packet,8);BitConverter.GetBytes(item).CopyTo(packet,16);return packet;
        }
        static byte[] Cancel(ulong key)=>[0,..BitConverter.GetBytes(key)];
        static byte[] Bid(ulong key,uint amount,uint template)=>[0,..BitConverter.GetBytes(amount),..BitConverter.GetBytes(key),..BitConverter.GetBytes(template)];
        JsonObject Market()=>JsonNode.Parse(store.ReadNativeDocument("auction-mailbox")!)!.AsObject();
        JsonObject Listing(long item)=>Market()["Listings"]!.AsArray().Single(row=>row!["ItemId"]!.GetValue<long>()==item&&row["SellerCharId"]!.GetValue<int>()==a.Selected!.Id)!.AsObject();
        static long Held(CharRow row,long item)=>CharStore.GetInventory(row).Where(entry=>entry.ItemId==item).Sum(entry=>entry.Count);
        ulong Key(JsonObject listing)=>NativeAuction.Key(listing["Id"]!.GetValue<ulong>(),listing["ExpiresAt"]!.GetValue<long>());
        void Claim(GameSession recipient) {
            var own=Market()["Mails"]!.AsArray().Where(mail=>mail!["ToCharId"]!.GetValue<int>()==recipient.Selected!.Id&&!mail["Claimed"]!.GetValue<bool>()).ToArray();
            using var bytes=new MemoryStream();using var writer=new BinaryWriter(bytes);writer.Write((uint)own.Length);
            foreach(var mail in own)writer.Write(mail!["Id"]!.GetValue<ulong>());
            if(own.Length>0)Send(recipient,95,bytes.ToArray());
        }
        test("native auction listing unit-price field is independent of starting total and previous bid",()=>{
            foreach(bool own in new[]{false,true})
            {
                var row=NativeAuction.Row(NativeAuction.Key(10,DateTimeOffset.UtcNow.AddDays(1).ToUnixTimeSeconds()),3300,10,1000,2000,1500,null,own);
                check(BitConverter.ToUInt32(row,own?8:12)==200,"native public and own row show buyout per unit instead of total starting bid");
            }
        });
        test("native auction register reads exact slot quantity and price fields",()=>{
            var before=a.Selected!;var source=CharStore.GetInventory(before).Single(row=>row.ItemId==3300);
            Clear();Send(a,183,Register(source.Slot,3300,10,1000,2000));
            check(Reply(a,183).SequenceEqual(new byte[]{1,0}),"native registration uses success and mode only");
            check(Held(a.Selected!,3300)==90&&CharStore.GetGold(a.Selected!)==CharStore.GetGold(before)-10000,"only quoted source quantity and explicit deposit are held");
            var listing=Listing(3300);check(listing["Count"]!.GetValue<long>()==10&&listing["TotalPrice"]!.GetValue<uint>()==2000&&listing["SourceSlot"]!.GetValue<int>()==source.Slot,"durable listing retains source identity and total buyout");
            check(new CharStore(cfg,log,output).FindCharacter(before.Id)!.StateJson==a.Selected!.StateJson,"escrow removal and debit durable in MySQL");
        });
        test("native auction average public search and own records use separate layouts",()=>{
            Clear();Send(b,182,[0,..BitConverter.GetBytes(3300u)]);
            check(Reply(b,182).Length==58&&BitConverter.ToUInt32(Reply(b,182),2)==200,"average reply retains full native vectors and price location");
            Send(b,186,Query(3300));var search=Reply(b,186);
            check(search.Length>=216&&search[0]==1&&BitConverter.ToInt32(search,2)>=1&&search.Length==8+208*BitConverter.ToUInt16(search,6),"public page has bounded 208-byte native listing records");
            check(BitConverter.ToUInt32(search,8+27)==3300&&BitConverter.ToUInt32(search,8+32)==10,"public row holds original template and quantity at native offsets");
            Send(a,188,[0]);var own=Reply(a,188);check(own.Length==212&&own[3]==1&&BitConverter.ToUInt32(own,4+32)==3300,"own listings use distinct header and item offset");
            check(Enumerable.Range(0,BitConverter.ToUInt16(search,6)).Any(index=>BitConverter.ToUInt64(search,8+208*index)==Key(Listing(3300)))&&BitConverter.ToUInt64(own,4)==Key(Listing(3300)),"all list views preserve the complete 64-bit id and expiry key");
        });
        test("stale auction key price and seller identity cannot move assets",()=>{
            Clear();var listed=Listing(3300);ulong key=Key(listed);var before=b.Selected!;
            Send(b,334,Buy(key^(1UL<<40),400,2,3300));check(Reply(b,334)[0]==0&&store.FindCharacter(before.Id)!.StateJson==before.StateJson,"altered high key is rejected despite matching low listing id");
            Send(b,334,Buy(key,399,2,3300));check(Reply(b,334)[0]==0&&Listing(3300)["Count"]!.GetValue<long>()==10,"changed total quote rejected");
            Send(a,334,Buy(key,2000,10,3300));check(Reply(a,334)[0]==0&&Listing(3300)["Count"]!.GetValue<long>()==10,"seller cannot purchase own listing");
        });
        test("native partial auction purchase and mail receipts preserve quantities",()=>{
            Clear();var before=b.Selected!;ulong key=Key(Listing(3300));Send(b,334,Buy(key,400,2,3300));
            check(Reply(b,334).SequenceEqual(new byte[]{1})&&CharStore.GetGold(b.Selected!)==CharStore.GetGold(before)-400,"native partial buy pays exact selected amount");
            check(Listing(3300)["Count"]!.GetValue<long>()==8&&Listing(3300)["TotalPrice"]!.GetValue<uint>()==1600,"remaining escrow count and buyout decrease together");
            Send(c,186,Query(3300));var page=Reply(c,186);int shown=BitConverter.ToUInt16(page,6);
            int rowIndex=Enumerable.Range(0,shown).Single(index=>BitConverter.ToUInt64(page,8+208*index)==key);
            check(BitConverter.ToUInt32(page,8+208*rowIndex+32)==8,"post-purchase search refresh shows remaining quantity rather than original escrow snapshot");
            check(Market()["Mails"]!.AsArray().Any(mail=>mail!["ToCharId"]!.GetValue<int>()==a.Selected!.Id&&mail["Gold"]!.GetValue<long>()==380),"seller receives exact proceeds after original five-percent deal fee");
            Claim(b);check(Held(b.Selected!,3300)==Held(before,3300)+2,"buyer can claim the exact native item mail");
            string paid=b.Selected!.StateJson;Claim(b);check(store.FindCharacter(before.Id)!.StateJson==paid,"mail replay cannot duplicate purchased stack");
            Claim(a);check(CharStore.GetGold(a.Selected!)==9990000+380,"seller claim credits proceeds once");
        });
        test("native withdrawal returns escrow without a second reward",()=>{
            Clear();ulong key=Key(Listing(3300));Send(b,184,Cancel(key));check(Reply(b,184)[0]==0,"foreign account cannot withdraw");
            Send(a,184,Cancel(key));check(Reply(a,184).SequenceEqual(new byte[]{1,0})&&Held(a.Selected!,3300)==98,"seller receives only eight remaining escrow units");
            check(!Market()["Listings"]!.AsArray().Any(row=>row!["SellerCharId"]!.GetValue<int>()==a.Selected!.Id),"withdrawal removes this seller's active listing");
            string after=a.Selected!.StateJson;Send(a,184,Cancel(key));check(Reply(a,184)[0]==0&&store.FindCharacter(a.Selected.Id)!.StateJson==after,"repeated cancellation cannot return escrow again");
        });
        test("account-bound and malformed native auction registration never debit",()=>{
            a.Selected=store.AddInventoryItem(a.Account!,a.Selected!.Id,15,5).Row!;var bound=CharStore.GetInventory(a.Selected).Single(row=>row.ItemId==15);var before=a.Selected!;Clear();
            Send(a,183,Register(bound.Slot,15,1,100,200));check(Reply(a,183)[0]==0&&store.FindCharacter(before.Id)!.StateJson==before.StateJson,"same-version binding catalog prevents auctioning account goods");
            Send(a,183,Register(bound.Slot,3300,1,100,200));check(Reply(a,183)[0]==0&&store.FindCharacter(before.Id)!.StateJson==before.StateJson,"template mismatching selected source cannot be substituted");
            Send(a,183,Register(bound.Slot,15,1,100,200)[..^1]);check(Reply(a,183)[0]==0,"truncated option descriptor body refused");
        });
        test("auctioned equipment keeps enhancement durability seal and options",()=>{
            const long item=101011020;
            a.Selected=store.AddInventoryItem(a.Account!,a.Selected!.Id,item,1).Row!;
            var source=CharStore.GetInventory(a.Selected).Single(row=>row.ItemId==item);
            var root=JsonNode.Parse(a.Selected.StateJson)!.AsObject();
            var craft=new CharStore.CraftState(item,Upgrade:7,Quality:765432,Forge:2,EnchantCard:10153577,EnchantStage:1);
            (root["equipment_craft"]??=new JsonObject())[source.Slot.ToString()]=JsonSerializer.SerializeToNode(craft);
            (root["durability"]??=new JsonObject())[source.Slot.ToString()]=17;
            (root["unsealed"]??=new JsonObject())[source.Slot.ToString()]=new JsonObject{["count"]=1,["ids"]=new JsonArray(1),["w1"]=new JsonArray(2),["w2"]=new JsonArray(3)};
            var commit=typeof(CharStore).GetMethod("CommitCharacterState",BindingFlags.Instance|BindingFlags.NonPublic,null,[typeof(CharRow),typeof(string)],null)!;
            a.Selected=(CharRow)commit.Invoke(store,[a.Selected,root.ToJsonString()])!;
            Clear();Send(a,183,Register(source.Slot,(int)item,1,500,1000));check(Reply(a,183)[0]==1,"original freely tradable equipment can enter exact-slot custody");
            check(!CharStore.GetCraftState(a.Selected!).ContainsKey(source.Slot)&&Held(a.Selected!,item)==0,"escrow removes equipment and its per-slot metadata together");
            ulong key=Key(Listing(item));Send(b,334,Buy(key,1000,1,(int)item));check(Reply(b,334)[0]==1,"buyer purchases same equipment identity");
            Claim(b);var received=CharStore.GetInventory(b.Selected!).Single(row=>row.ItemId==item);
            var saved=CharStore.GetCraftState(b.Selected!).GetValueOrDefault(received.Slot);
            check(saved==craft&&CharStore.GetDurability(b.Selected!).GetValueOrDefault(received.Slot)==17,"enhancement quality forge enchant and damaged durability survive mail delivery");
            var seal=CharStore.GetUnsealed(b.Selected!).GetValueOrDefault(received.Slot);
            check(seal.Count==1&&seal.Ids.SequenceEqual(new byte[]{1})&&seal.W1.SequenceEqual(new byte[]{2})&&seal.W2.SequenceEqual(new byte[]{3}),"original magic-seal option bytes follow the delivered instance");
            check(new CharStore(cfg,log,output).FindCharacter(b.Selected!.Id)!.StateJson==b.Selected.StateJson,"complete equipment payload is durable in MySQL");
        });
        test("last MySQL journal write failure cannot duplicate an auction sale",()=>{
            var material=CharStore.GetInventory(a.Selected!).Single(row=>row.ItemId==3300);Clear();
            Send(a,183,Register(material.Slot,3300,3,300,600));var listed=Listing(3300);var buyer=b.Selected!;
            var options=new MySqlConnectionStringBuilder(MySqlNativeStorage.Connection(cfg));
            void Fault(string sql) {
                var info=new ProcessStartInfo("docker"){UseShellExecute=false,CreateNoWindow=true,RedirectStandardInput=true,RedirectStandardOutput=true,RedirectStandardError=true};
                foreach(string part in new[]{"exec","-i","dnf100-stage1-mysql","sh","-c","MYSQL_PWD=\"$MYSQL_ROOT_PASSWORD\" exec mysql -uroot "+options.Database})info.ArgumentList.Add(part);
                using var child=Process.Start(info)!;child.StandardInput.WriteLine(sql);child.StandardInput.Close();child.StandardOutput.ReadToEnd();child.StandardError.ReadToEnd();
                if(!child.WaitForExit(20000)||child.ExitCode!=0)throw new InvalidOperationException("Synthetic auction fault setup failed");
            }
            Fault("CREATE TRIGGER audit_auction_reject BEFORE UPDATE ON cn100_characters FOR EACH ROW SIGNAL SQLSTATE '45000' SET MESSAGE_TEXT='synthetic auction failure';");
            try {
                Send(b,334,Buy(Key(listed),600,3,3300));
                check(Reply(b,334)[0]==0&&new CharStore(cfg,log,output).FindCharacter(buyer.Id)!.StateJson==buyer.StateJson,"failed native buyer debit keeps original wallet and no sale");
                check(Listing(3300)["Count"]!.GetValue<long>()==3,"failed sale retains escrow quantity");
            }finally{Fault("DROP TRIGGER IF EXISTS audit_auction_reject;");}
            Clear();Send(b,334,Buy(Key(listed),600,3,3300));check(Reply(b,334)[0]==1&&CharStore.GetGold(b.Selected!)==CharStore.GetGold(buyer)-600,"same quote commits once after database recovery");
            long gold=CharStore.GetGold(b.Selected!);Send(b,334,Buy(Key(listed),600,3,3300));check(Reply(b,334)[0]==0&&CharStore.GetGold(b.Selected!)==gold,"repeated full-sale request cannot debit again");
        });
        test("fractional native auction totals preserve remainders and exact per-sale proceeds",()=>{
            var source=CharStore.GetInventory(a.Selected!).Single(row=>row.ItemId==3300);Clear();Send(a,183,Register(source.Slot,3300,3,500,1001));
            check(Reply(a,183)[0]==1,"native total 1001 quantity three may register with its original unit quotient");
            ulong key=Key(Listing(3300));Send(b,186,Query(3300));var first=Reply(b,186);int index=Enumerable.Range(0,BitConverter.ToUInt16(first,6)).Single(i=>BitConverter.ToUInt64(first,8+208*i)==key);
            check(BitConverter.ToUInt32(first,8+208*index+12)==333&&BitConverter.ToUInt32(first,8+208*index+16)==1001,"native public row retains full total and the integer per-unit display");
            int oldGold=CharStore.GetGold(b.Selected!);Send(b,334,Buy(key,333,1,3300));check(Reply(b,334)[0]==1&&CharStore.GetGold(b.Selected!)==oldGold-333,"partial request debits the original client quotient");
            var left=Listing(3300);check(left["Count"]!.GetValue<long>()==2&&left["TotalPrice"]!.GetValue<uint>()==668&&left["UnitPrice"]!.GetValue<uint>()==334,"unsold quantity keeps the complete uncharged remainder");
            Send(c,334,Buy(key,668,2,3300));check(Reply(c,334)[0]==1,"whole remaining lot uses its exact saved total");
            var receipts=Market()["Mails"]!.AsArray().Where(mail=>mail!["ToCharId"]!.GetValue<int>()==a.Selected!.Id).ToArray();
            check(receipts.Any(mail=>mail!["Gold"]!.GetValue<long>()==316)&&receipts.Any(mail=>mail!["Gold"]!.GetValue<long>()==634),"original five-percent sale proceeds round down after each completed sale");
            Claim(b);Claim(c);
        });
        test("native bid-only listing escrows outbids refunds and expires to one actual winner",()=>{
            var source=CharStore.GetInventory(a.Selected!).Single(row=>row.ItemId==3300);Clear();Send(a,183,Register(source.Slot,3300,2,1000,-1));
            check(Reply(a,183)[0]==1,"native -1 buyout and unit sentinel preserves a pure bidding listing");
            var listed=Listing(3300);ulong key=Key(listed);int buyerGold=CharStore.GetGold(b.Selected!),otherGold=CharStore.GetGold(c.Selected!);
            Send(b,186,Query(3300));var page=Reply(b,186);int index=Enumerable.Range(0,BitConverter.ToUInt16(page,6)).Single(i=>BitConverter.ToUInt64(page,8+208*i)==key);
            check(BitConverter.ToUInt32(page,8+208*index+16)==uint.MaxValue&&BitConverter.ToUInt32(page,8+208*index+12)==500,"pure bidding row retains the native no-buyout sentinel and unit starting price");
            Send(b,334,Buy(key,1000,2,3300));check(Reply(b,334)[0]==0&&CharStore.GetGold(b.Selected!)==buyerGold,"quantity buy cannot convert pure bidding into an immediate purchase");
            Send(a,185,Bid(key,1000,3300));check(Reply(a,185)[0]==0,"seller cannot fund its own bid");
            Send(b,185,Bid(key,1000,3300));check(Reply(b,185)[0]==1&&CharStore.GetGold(b.Selected!)==buyerGold-1000,"first native bid removes exactly its held amount");
            Send(c,185,Bid(key,1200,3300));check(Reply(c,185)[0]==1&&CharStore.GetGold(c.Selected!)==otherGold-1200,"new bidder escrows its actual full bid");
            Claim(b);check(CharStore.GetGold(b.Selected!)==buyerGold,"outbid amount returns once through the actual MySQL mailbox receipt");
            Send(c,185,Bid(key,1200,3300));check(Reply(c,185)[0]==0&&CharStore.GetGold(c.Selected!)==otherGold-1200,"repeating the current top bid cannot debit the winner again");
            var state=typeof(GameServer).GetField("_auctionState",BindingFlags.Instance|BindingFlags.NonPublic)!.GetValue(game)!;
            var liveListings=(System.Collections.IEnumerable)state.GetType().GetProperty("Listings")!.GetValue(state)!;
            var live=liveListings.Cast<object>().Single(row=>(ulong)row.GetType().GetProperty("Id")!.GetValue(row)! == listed["Id"]!.GetValue<ulong>());
            live.GetType().GetProperty("ExpiresAt")!.SetValue(live,DateTimeOffset.UtcNow.AddSeconds(-1).ToUnixTimeSeconds());
            check((bool)typeof(GameServer).GetMethod("SaveAuctionState",BindingFlags.Instance|BindingFlags.NonPublic)!.Invoke(game,[state])!,"synthetic expiry timestamp is durably prepared");
            void Sweep()=>((Task)typeof(GameServer).GetMethod("AuctionBotTickAsync",BindingFlags.Instance|BindingFlags.NonPublic)!.Invoke(game,null)!).GetAwaiter().GetResult();
            long held=Held(c.Selected!,3300);Sweep();int letters=Market()["Mails"]!.AsArray().Count;Sweep();
            check(Market()["Mails"]!.AsArray().Count==letters&&!Market()["Listings"]!.AsArray().Any(row=>row!["Id"]!.GetValue<ulong>()==listed["Id"]!.GetValue<ulong>()),"expiry retires one listing and repeated sweep cannot create new winner letters");
            Claim(c);check(Held(c.Selected!,3300)==held+2&&CharStore.GetGold(c.Selected!)==otherGold-1200,"one winner receives exact escrow goods and keeps exactly one bid charge");
            check(Market()["Mails"]!.AsArray().Any(mail=>mail!["ToCharId"]!.GetValue<int>()==a.Selected!.Id&&mail["Gold"]!.GetValue<long>()==1140),"seller receives the original five-percent proceeds for the winning bid");
        });
        foreach(var session in people)online.TryRemove(session.Selected!.Id,out _);
    }
}
