using System.Collections.Concurrent;
using System.Diagnostics;
using System.Reflection;
using System.Text.Json;
using System.Text.Json.Nodes;
using FreshRoot;
using MySqlConnector;

internal static class AvatarDyeAuditCases
{
    internal static void Run(AppConfig cfg,CharStore store,FileLog log,string output,GameServer game,
        ConcurrentDictionary<int,GameSession> online,Action<string,Action> test,Action<bool,string> check,
        Func<GameSession,ushort,byte[],Task> dispatch,Func<GameSession,List<(byte Class,ushort Op,byte[] Body)>> frames)
    {
        string suffix=Guid.NewGuid().ToString("N")[..8],account="dye"+suffix;store.CreateAccount(account,"synthetic-avatar-dye-only");
        var row=store.CreateCharacter(account,"染"+suffix,0,0,0)!;
        var s=new GameSession{Authed=true,Account=account,Selected=row,Stream=new MemoryStream(),Phase="Town",Town=38,Area=1,GamePort=10019};online.TryAdd(row.Id,s);
        var commit=typeof(CharStore).GetMethod("CommitCharacterState",BindingFlags.NonPublic|BindingFlags.Instance,null,[typeof(CharRow),typeof(string)],null)!;
        var lazy=typeof(AvatarCraftCatalog).GetField("Data",BindingFlags.NonPublic|BindingFlags.Static)!.GetValue(null)!;var catalog=lazy.GetType().GetProperty("Value")!.GetValue(lazy)!;
        var entries=(Dictionary<long,AvatarCraftCatalog.Entry>)catalog.GetType().GetProperty("Entries")!.GetValue(catalog)!;
        void Seed(Action<JsonObject> edit){var r=JsonNode.Parse(s.Selected!.StateJson)!.AsObject();edit(r);s.Selected=(CharRow)commit.Invoke(store,[s.Selected,r.ToJsonString()])!;}
        long Style(bool rare)=>entries.First(p=>p.Value.Part==0&&AvatarCraftCatalog.Find(0,p.Key)!=null&&AvatarDyes.Color(rare?490704716:490704669,p.Key,0,0)>0).Key;
        int Prepare(long dye,bool rare=false,int period=3,long? at=null)
        {
            long item=Style(rare),now=at??DateTimeOffset.UtcNow.ToUnixTimeSeconds();Seed(r=>{
                r["inventory"]=new JsonArray();r["avatar_inventory"]=new JsonArray(new JsonArray(0,item,period,now,1,0),new JsonArray(1,item,period,now,1,0));
                foreach(string k in new[]{"avatar_dyes","avatar_locks","inventory_locks","sort_lock"})r.Remove(k);
            });var added=store.AddInventoryItem(account,row.Id,dye,2);s.Selected=added.Row!;return added.Slot;
        }
        void Send(ushort op,byte[] body){((MemoryStream)s.Stream!).SetLength(0);dispatch(s,op,body).GetAwaiter().GetResult();}
        static byte[] Request(int material,int target=0)=>[..BitConverter.GetBytes((ushort)material),..BitConverter.GetBytes((ushort)target)];
        bool Ack()=>frames(s).Last(f=>f.Class==1&&f.Op==490).Body[0]==1;
        void Reject(int source,string label){var before=s.Selected!;Send(490,Request(source));check(!Ack()&&s.Selected!.StateJson==before.StateJson&&new CharStore(cfg,log,output).FindCharacter(row.Id)!.StateJson==before.StateJson,label);}
        void Fault(string sql)
        {
            string db=new MySqlConnectionStringBuilder(MySqlNativeStorage.Connection(cfg)).Database;var info=new ProcessStartInfo("docker"){UseShellExecute=false,CreateNoWindow=true,RedirectStandardInput=true,RedirectStandardOutput=true,RedirectStandardError=true};
            foreach(string p in new[]{"exec","-i","dnf100-stage1-mysql","sh","-c","MYSQL_PWD=\"$MYSQL_ROOT_PASSWORD\" exec mysql -uroot "+db})info.ArgumentList.Add(p);
            using var child=Process.Start(info)!;child.StandardInput.WriteLine(sql);child.StandardInput.Close();child.StandardOutput.ReadToEnd();child.StandardError.ReadToEnd();
            if(!child.WaitForExit(20000)||child.ExitCode!=0)throw new InvalidOperationException("Owned avatar dye fault setup failed");
        }
        try
        {
            test("every original normal and rare dye uses its native color and leaves the second same-model copy alone",()=>{
                for(long dye=490704669;dye<=490704737;dye++)
                {
                    int source=Prepare(dye,dye>=490704716);var before=s.Selected!;long item=Style(dye>=490704716);int color=AvatarDyes.Color(dye,item,0,0);Send(490,Request(source));
                    var reply=frames(s).Last(f=>f.Class==1&&f.Op==490).Body;
                    check(Ack()&&reply.Length==11&&BitConverter.ToUInt16(reply,1)==0&&BitConverter.ToUInt32(reply,3)==4&&BitConverter.ToUInt16(reply,7)==color,
                        $"original dye {dye} returns the exact original native optional-color structure");
                    var tints=CharStore.AvatarTints(s.Selected!);check(tints.Count==1&&tints[0].Item==item&&tints[0].Color==color&&
                        CharStore.GetAvatarInventory(s.Selected!).SequenceEqual(CharStore.GetAvatarInventory(before))&&CharStore.GetInventory(s.Selected!).Single(i=>i.Slot==source).Count==1,
                        $"original dye {dye} consumes one material and colors only the selected physical copy");
                    check(new CharStore(cfg,log,output).FindCharacter(row.Id)!.StateJson==s.Selected.StateJson,$"original dye {dye} exact item expiry ability and tint survive MySQL reopening");
                    Reject(source,$"original dye {dye} repeating the same color preserves its remaining material");
                }
            });
            test("the original dye remover clears only the selected color and cannot be wasted twice",()=>{
                int source=Prepare(490704669);Send(490,Request(source));var tint=CharStore.AvatarTints(s.Selected!)[0];
                var added=store.AddInventoryItem(account,row.Id,490704668,2);s.Selected=added.Row!;source=added.Slot;Send(490,Request(source));
                check(Ack()&&CharStore.AvatarTints(s.Selected).Count==0&&CharStore.GetInventory(s.Selected!).Single(i=>i.Slot==source).Count==1,"one original remover clears its actual selected dye without deleting the outfit");
                Reject(source,"an already undyed source cannot waste a second remover");
            });
            test("native dye rejects expired and locked outfits before consuming a color",()=>{
                int source=Prepare(490704669,false,1,DateTimeOffset.UtcNow.ToUnixTimeSeconds()-8*86400);Reject(source,"an expired selected outfit cannot be dyed");
                source=Prepare(490704669);Seed(r=>r["avatar_locks"]=new JsonObject{["0"]=true});Reject(source,"a locked original outfit retains its selected dye material");
                source=Prepare(490704669);Seed(r=>r["inventory_locks"]=new JsonObject{[source.ToString()]=true});Reject(source,"a locked original dye cannot change an outfit");
                source=Prepare(490704669);s.Phase="Dungeon";Reject(source,"a dungeon session cannot apply a town dye transaction");s.Phase="Town";
            });
            test("a dyed physical copy retains its exact color through bag movement",()=>{
                int source=Prepare(490704669);Send(490,Request(source));var first=CharStore.GetAvatarInventory(s.Selected!)[0];var tint=CharStore.AvatarTints(s.Selected!)[0];
                var moved=store.MoveAvatar(s.Selected!,1,0,(uint)first.ItemId,1,2,uint.MaxValue,1);check(moved!=null,"the actual dyed original copy can move into another legal avatar position");s.Selected=moved!.Row;
                var colors=CharStore.AvatarTints(s.Selected);check(colors.Count==1&&!colors.ContainsKey(0)&&colors[2]==tint&&
                    CharStore.GetAvatarInventory(s.Selected).Any(a=>a.Slot==1&&a.ItemId==first.ItemId),"only the moved physical copy carries its dye while the identical second copy remains independent");
                byte[] packet=AvatarTintRows.Bag(Packets.AvatarRow168(2,first.ItemId,first.Period,first.PurchasedAt,first.Ability,DateTimeOffset.UtcNow.ToUnixTimeSeconds()),colors);
                check(packet.Length==172&&BitConverter.ToUInt32(packet,160)==4&&BitConverter.ToUInt16(packet,164)==tint.Color,"the native bag refresh serializes the moved copy's real optional-color bytes");
                var worn=store.MoveAvatar(s.Selected!,1,2,(uint)first.ItemId,3,0,uint.MaxValue,1);check(worn!=null,"the same dyed original hat can actually be worn");s.Selected=worn!.Row;
                check(CharStore.AvatarTints(s.Selected).GetValueOrDefault(65536)==tint&&!CharStore.AvatarTints(s.Selected).ContainsKey(2),"wearing moves the exact dye receipt from its physical bag position to the real actor part");
                var scene=(byte[])typeof(GameServer).GetMethod("UserInfo637For",BindingFlags.NonPublic|BindingFlags.Instance)!.Invoke(game,[s,(byte)2,false])!;
                int rows=151+BitConverter.ToInt32(scene,147)+6;
                check(scene[rows]==0&&BitConverter.ToUInt32(scene,rows+1)==first.ItemId&&BitConverter.ToUInt32(scene,rows+5)==4&&BitConverter.ToUInt16(scene,rows+9)==tint.Color,
                    "the actual native scene profile publishes the worn hat's optional dye bytes");
                var restored=store.MoveAvatar(s.Selected!,3,0,(uint)first.ItemId,1,2,uint.MaxValue,1);check(restored!=null,"the actual dyed actor part can return to its real bag position");s.Selected=restored!.Row;
                check(CharStore.AvatarTints(s.Selected).GetValueOrDefault(2)==tint&&!CharStore.AvatarTints(s.Selected).ContainsKey(65536)&&new CharStore(cfg,log,output).FindCharacter(row.Id)!.StateJson==s.Selected.StateJson,
                    "taking off and reopening the actual outfit retains its one physical tint without a stale actor copy");
            });
            test("SQL failure and concurrent dye requests retain one durable color and one consumed material",()=>{
                int source=Prepare(490704669);byte[] body=Request(source);Fault("CREATE TRIGGER audit_dye_reject BEFORE UPDATE ON cn100_world FOR EACH ROW SIGNAL SQLSTATE '45000' SET MESSAGE_TEXT='synthetic dye failure';");
                try{Reject(source,"last-ledger SQL rejection preserves the exact original outfit and dye");}
                finally{Fault("DROP TRIGGER IF EXISTS audit_dye_reject;");}
                Send(490,body);check(Ack()&&CharStore.AvatarTints(s.Selected!).Count==1,"the same native dye request succeeds once after SQL recovery");
                source=Prepare(490704669);var before=s.Selected!;int selectedSource=source;var tasks=Enumerable.Range(0,2).Select(n=>Task.Run(()=>store.DyeAvatar(before,(ushort)selectedSource,0))).ToArray();Task.WaitAll(tasks);
                check(tasks.Count(t=>t.Result!=null)==1,"one original physical outfit snapshot accepts one concurrent dye plan");s.Selected=store.FindCharacter(row.Id)!;
                check(CharStore.AvatarTints(s.Selected).Count==1&&CharStore.GetInventory(s.Selected!).Single(i=>i.Slot==source).Count==1&&new CharStore(cfg,log,output).FindCharacter(row.Id)!.StateJson==s.Selected.StateJson,
                    "concurrent original dye plans leave one exact saved color and the unspent second material");
            });
        }
        finally{online.TryRemove(row.Id,out _);}
    }
}
