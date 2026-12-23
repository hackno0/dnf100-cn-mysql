using System.Collections.Concurrent;
using System.Diagnostics;
using System.Reflection;
using System.Text.Json;
using System.Text.Json.Nodes;
using FreshRoot;
using MySqlConnector;

internal static class PlayerTradeAuditCases
{
    internal static void Run(AppConfig cfg,CharStore store,FileLog log,string output,GameServer game,
        ConcurrentDictionary<int,GameSession> online,Action<string,Action> test,Action<bool,string> check,
        Func<GameSession,ushort,byte[],Task> dispatch,
        Func<GameSession,List<(byte Class,ushort Op,byte[] Body)>> frames)
    {
        string suffix=Guid.NewGuid().ToString("N")[..8];
        GameSession Role(string tag) {
            string account="trade"+tag+suffix;store.CreateAccount(account,"synthetic-player-trade");var row=store.CreateCharacter(account,"易"+tag+suffix,0,0,0)!;
            row=store.SetLevel(account,row.Id,100)!;row=store.SetGold(account,row.Id,10000)!;
            var session=new GameSession{Authed=true,Account=account,Selected=row,Roster=store.ListCharacters(account),Stream=new MemoryStream(),Phase="Town",Town=39,Area=0,GamePort=10019};online.TryAdd(row.Id,session);return session;
        }
        var a=Role("a");var b=Role("b");var c=Role("c");var people=new[]{a,b,c};
        a.Selected=store.AddInventoryItem(a.Account!,a.Selected!.Id,3300,20).Row!;b.Selected=store.AddInventoryItem(b.Account!,b.Selected!.Id,3301,30).Row!;
        void Clear(){foreach(var player in people)((MemoryStream)player.Stream!).SetLength(0);}
        void Send(GameSession player,ushort opcode,byte[] body)=>dispatch(player,opcode,body).GetAwaiter().GetResult();
        byte[] Reply(GameSession player,ushort opcode)=>frames(player).Last(frame=>frame.Class==1&&frame.Op==opcode).Body;
        byte[] Invite(GameSession target){var body=new byte[11];BitConverter.GetBytes((ushort)target.Selected!.Id).CopyTo(body,0);body[2]=1;BitConverter.GetBytes(0x12345678u).CopyTo(body,3);return body;}
        byte[] Answer(GameSession origin,bool refuse=false){var body=new byte[refuse?9:7];BitConverter.GetBytes((ushort)origin.Selected!.Id).CopyTo(body,0);body[2]=1;if(refuse)body[7]=0x85;return body;}
        byte[] Move(int source,long item,long count,bool withdraw=false,int destination=0) {
            var body=new byte[32];body[0]=(byte)(withdraw?4:0);body[11]=(byte)(withdraw?0:4);BitConverter.GetBytes((ushort)source).CopyTo(body,1);
            BitConverter.GetBytes((uint)item).CopyTo(body,3);BitConverter.GetBytes((uint)count).CopyTo(body,7);BitConverter.GetBytes((ushort)destination).CopyTo(body,12);return body;
        }
        void Open(){Send(a,10,Invite(b));check(Reply(a,10)[0]==1,"native trade invitation accepted");Send(b,11,Answer(a));check(Reply(b,11)[0]==1,"native answer opens one trade pair");}
        void Finish(){Send(a,24,[5,0,0,0]);Send(b,24,[5,0,0,0]);Send(a,24,[1,0,0,0]);Send(b,24,[1,0,0,0]);}
        static long Held(CharRow row,long item)=>CharStore.GetInventory(row).Where(entry=>entry.ItemId==item).Sum(entry=>entry.Count);
        int Slot(GameSession player,long item)=>CharStore.GetInventory(player.Selected!).Single(entry=>entry.ItemId==item).Slot;
        test("native trade invitation refusal does not falsely open a window",()=>{
            Clear();Send(a,10,Invite(b));check(Reply(a,10)[0]==1&&frames(b).Any(frame=>frame.Op==7&&frame.Body[2]==1),"trade mode uses native request/notice kind one");
            Send(b,11,Answer(a,true));check(!frames(b).Any(frame=>frame.Class==1&&frame.Op==11&&frame.Body[0]==1)&&frames(a).Any(frame=>frame.Op==16),"refusal produces cancellation without native success-open ACK");
        });
        test("native trade quotes have no durable effects before two locks and confirms",()=>{
            Clear();Open();var beforeA=a.Selected!;var beforeB=b.Selected!;
            Send(a,19,Move(0,0,1000));check(Reply(a,19)[0]==1&&frames(b).Last(frame=>frame.Op==15).Body.Length==153,"gold quote is a native 153-byte row");
            Send(a,19,Move(Slot(a,3300),3300,5));check(Reply(a,19)[0]==1&&BitConverter.ToUInt16(Reply(a,19),9)==3,"first item owns stable native trade slot three");
            Send(b,19,Move(Slot(b,3301),3301,7));
            check(store.FindCharacter(beforeA.Id)!.StateJson==beforeA.StateJson&&store.FindCharacter(beforeB.Id)!.StateJson==beforeB.StateJson,"offering gold and items writes no partial debit");
            Send(a,24,[1,0,0,0]);check(Reply(a,24)[0]==0,"confirmation before both locks refused");
            Send(a,24,[5,0,0,0]);Send(a,19,Move(0,0,1));check(Reply(a,19)[0]==0,"locked player cannot change quote");
            Send(b,24,[5,0,0,0]);check(frames(a).Count(frame=>frame.Op==642)==1&&frames(b).Count(frame=>frame.Op==642)==1,"both native lock-complete notifications use opcode 642");
            Send(a,24,[1,0,0,0]);Send(a,24,[1,0,0,0]);check(Reply(a,24)[0]==0&&store.FindCharacter(beforeA.Id)!.StateJson==beforeA.StateJson,"duplicate first confirmation does not commit");
            Send(b,24,[1,0,0,0]);
            check(CharStore.GetGold(a.Selected!)==9000&&CharStore.GetGold(b.Selected!)==11000&&Held(a.Selected!,3300)==15&&Held(b.Selected!,3300)==5&&Held(a.Selected!,3301)==7&&Held(b.Selected!,3301)==23,"both gold and item sides commit exact conserved amounts");
            check(frames(a).Any(frame=>frame.Op==18)&&frames(b).Any(frame=>frame.Op==18),"both players receive native finish before refreshed inventory");
            var reload=new CharStore(cfg,log,output);check(reload.FindCharacter(beforeA.Id)!.StateJson==a.Selected!.StateJson&&reload.FindCharacter(beforeB.Id)!.StateJson==b.Selected!.StateJson,"both complete native roles survive reopening MySQL");
        });
        test("withdrawal cancellation location change and foreign confirmation preserve assets",()=>{
            Clear();Open();var before=a.Selected!;Send(a,19,Move(Slot(a,3300),3300,4));
            Send(a,19,Move(3,3300,2,true,55));check(Reply(a,19)[0]==1&&BitConverter.ToUInt16(Reply(a,19),9)==Slot(a,3300),"partial quote withdrawal always restores its original source slot");
            Send(c,24,[5,0,0,0]);check(Reply(c,24)[0]==0,"foreign player cannot lock another pair");
            Send(b,24,[0,0,0,0]);check(frames(a).Any(frame=>frame.Op==16)&&store.FindCharacter(before.Id)!.StateJson==before.StateJson,"cancel returns visual source without durable inventory mutation");
            Clear();Open();b.Area=1;Send(a,24,[5,0,0,0]);check(Reply(a,24)[0]==0&&frames(b).Any(frame=>frame.Op==16),"leaving the common scene retires the quote");b.Area=0;
        });
        test("concurrent source edit invalidates a native trade before assets move",()=>{
            Clear();Open();Send(a,19,Move(Slot(a,3300),3300,1));
            a.Selected=store.SetGold(a.Account!,a.Selected!.Id,12345)!;var before=a.Selected;
            Finish();check(!frames(a).Any(frame=>frame.Op==18)&&store.FindCharacter(before.Id)!.StateJson==before.StateJson,"newer role snapshot cannot be overwritten by old quote");
        });
        test("last-role MySQL failure rolls back both native trade participants",()=>{
            Clear();Open();Send(a,19,Move(0,0,100));Send(a,19,Move(Slot(a,3300),3300,1));var beforeA=a.Selected!;var beforeB=b.Selected!;
            var options=new MySqlConnectionStringBuilder(MySqlNativeStorage.Connection(cfg));
            void Fault(string sql) {
                var info=new ProcessStartInfo("docker"){UseShellExecute=false,CreateNoWindow=true,RedirectStandardInput=true,RedirectStandardOutput=true,RedirectStandardError=true};
                foreach(string part in new[]{"exec","-i","dnf100-stage1-mysql","sh","-c","MYSQL_PWD=\"$MYSQL_ROOT_PASSWORD\" exec mysql -uroot "+options.Database})info.ArgumentList.Add(part);
                using var child=Process.Start(info)!;child.StandardInput.WriteLine("DELIMITER $$");child.StandardInput.WriteLine(sql+"$$");child.StandardInput.Close();child.StandardOutput.ReadToEnd();child.StandardError.ReadToEnd();
                if(!child.WaitForExit(20000)||child.ExitCode!=0)throw new InvalidOperationException("Synthetic player-trade trigger setup failed");
            }
            Fault($"CREATE TRIGGER audit_trade_reject BEFORE UPDATE ON cn100_characters FOR EACH ROW BEGIN IF NEW.character_id={beforeB.Id} THEN SIGNAL SQLSTATE '45000' SET MESSAGE_TEXT='synthetic player trade failure'; END IF; END");
            try {
                Finish();var reload=new CharStore(cfg,log,output);
                check(!frames(a).Any(frame=>frame.Op==18)&&reload.FindCharacter(beforeA.Id)!.StateJson==beforeA.StateJson&&reload.FindCharacter(beforeB.Id)!.StateJson==beforeB.StateJson,"failure on second role publishes neither wallet nor item move");
            }finally{Fault("DROP TRIGGER IF EXISTS audit_trade_reject");}
            Clear();Open();Send(a,19,Move(0,0,100));Send(a,19,Move(Slot(a,3300),3300,1));Finish();
            check(frames(a).Any(frame=>frame.Op==18)&&CharStore.GetGold(a.Selected!)==CharStore.GetGold(beforeA)-100&&Held(a.Selected!,3300)==Held(beforeA,3300)-1,"fresh quote retries complete transaction once");
        });
        test("equipment trade preserves complete instance metadata and rejects bound goods",()=>{
            const long item=101011020;a.Selected=store.AddInventoryItem(a.Account!,a.Selected!.Id,item,1).Row!;int source=Slot(a,item);
            var root=JsonNode.Parse(a.Selected.StateJson)!.AsObject();var craft=new CharStore.CraftState(item,Upgrade:9,Forge:3,Quality:987654,EnchantCard:10153577,EnchantStage:1);
            (root["equipment_craft"]??=new JsonObject())[source.ToString()]=JsonSerializer.SerializeToNode(craft);(root["durability"]??=new JsonObject())[source.ToString()]=11;
            var commit=typeof(CharStore).GetMethod("CommitCharacterState",BindingFlags.Instance|BindingFlags.NonPublic,null,[typeof(CharRow),typeof(string)],null)!;
            a.Selected=(CharRow)commit.Invoke(store,[a.Selected,root.ToJsonString()])!;
            a.Selected=store.AddInventoryItem(a.Account!,a.Selected.Id,15,2).Row!;Clear();Open();
            Send(a,19,Move(Slot(a,15),15,1));check(Reply(a,19)[0]==0,"account-bound product cannot enter another account's quote");
            Send(a,19,Move(source,item,1));check(Reply(a,19)[0]==1,"freely tradable equipment may be quoted");Finish();
            var gained=CharStore.GetInventory(b.Selected!).Single(entry=>entry.ItemId==item);
            check(Held(a.Selected!,item)==0&&CharStore.GetCraftState(b.Selected!).GetValueOrDefault(gained.Slot)==craft&&CharStore.GetDurability(b.Selected!).GetValueOrDefault(gained.Slot)==11,"one real equipment copy moves with enhancement forge quality enchant and damaged durability");
        });
        test("full bags may exchange freed equipment slots atomically",()=>{
            var commit=typeof(CharStore).GetMethod("CommitCharacterState",BindingFlags.Instance|BindingFlags.NonPublic,null,[typeof(CharRow),typeof(string)],null)!;
            var beforeA=a.Selected!;var beforeB=b.Selected!;
            foreach(var player in new[]{a,b}) {
                var row=player.Selected!;var root=JsonNode.Parse(row.StateJson)!.AsObject();var bag=CharStore.GetInventory(row);var range=CharStore.BagRange(row,101011020);
                bag.RemoveAll(item=>item.Slot>=range.Start&&item.Slot<=range.End);
                for(int slot=range.Start;slot<=range.End;slot++)bag.Add((slot,player==a?101011020:100160672,1));
                root["inventory"]=JsonSerializer.SerializeToNode(bag.Select(item=>new long[]{item.Slot,item.ItemId,item.Count}));root.Remove("equipment_craft");
                player.Selected=(CharRow)commit.Invoke(store,[row,root.ToJsonString()])!;
            }
            Clear();Open();int first=CharStore.BagRange(a.Selected!,101011020).Start;
            Send(a,19,Move(first,101011020,1));Send(b,19,Move(first,100160672,1));Finish();
            check(frames(a).Any(frame=>frame.Op==18)&&frames(b).Any(frame=>frame.Op==18),"both full bags exchange outgoing slots rather than requiring an artificial extra vacancy");
            check(CharStore.GetInventory(a.Selected!).Single(item=>item.Slot==first).ItemId==100160672&&CharStore.GetInventory(b.Selected!).Single(item=>item.Slot==first).ItemId==101011020,"received equipment occupies each newly freed native slot");
            a.Selected=(CharRow)commit.Invoke(store,[a.Selected,beforeA.StateJson])!;b.Selected=(CharRow)commit.Invoke(store,[b.Selected,beforeB.StateJson])!;
        });
        test("full receiving inventory rejects trade without partial gold or item debit",()=>{
            var commit=typeof(CharStore).GetMethod("CommitCharacterState",BindingFlags.Instance|BindingFlags.NonPublic,null,[typeof(CharRow),typeof(string)],null)!;
            var old=b.Selected!;var root=JsonNode.Parse(old.StateJson)!.AsObject();var bag=CharStore.GetInventory(old);var range=CharStore.BagRange(old,3300);
            bag.RemoveAll(item=>item.Slot>=range.Start&&item.Slot<=range.End);
            for(int slot=range.Start;slot<=range.End;slot++)bag.Add((slot,3037,int.MaxValue));
            root["inventory"]=JsonSerializer.SerializeToNode(bag.Select(item=>new long[]{item.Slot,item.ItemId,item.Count}));b.Selected=(CharRow)commit.Invoke(store,[old,root.ToJsonString()])!;
            var beforeA=a.Selected!;var beforeB=b.Selected!;Clear();Open();Send(a,19,Move(Slot(a,3300),3300,1));Send(a,19,Move(0,0,50));Finish();
            check(!frames(a).Any(frame=>frame.Op==18)&&store.FindCharacter(beforeA.Id)!.StateJson==beforeA.StateJson&&store.FindCharacter(beforeB.Id)!.StateJson==beforeB.StateJson,"unplaceable incoming material cancels both complete transfer plans");
            b.Selected=(CharRow)commit.Invoke(store,[b.Selected,old.StateJson])!;
        });
        foreach(var player in people)online.TryRemove(player.Selected!.Id,out _);
    }
}
