using System.Collections.Concurrent;
using System.Diagnostics;
using System.Reflection;
using System.Text.Json;
using System.Text.Json.Nodes;
using FreshRoot;
using MySqlConnector;

internal static class AvatarCraftAuditCases
{
    internal static void Run(AppConfig cfg,CharStore store,FileLog log,string output,GameServer game,
        ConcurrentDictionary<int,GameSession> online,Action<string,Action> test,Action<bool,string> check,
        Func<GameSession,ushort,byte[],Task> dispatch,Func<GameSession,List<(byte Class,ushort Op,byte[] Body)>> frames)
    {
        string suffix=Guid.NewGuid().ToString("N")[..8];var people=new Dictionary<int,GameSession>();var coverage=new List<object>();
        var commit=typeof(CharStore).GetMethod("CommitCharacterState",BindingFlags.NonPublic|BindingFlags.Instance,null,[typeof(CharRow),typeof(string)],null)!;
        var lazy=typeof(AvatarCraftCatalog).GetField("Data",BindingFlags.NonPublic|BindingFlags.Static)!.GetValue(null)!;
        var catalog=lazy.GetType().GetProperty("Value")!.GetValue(lazy)!;
        var entries=(Dictionary<long,AvatarCraftCatalog.Entry>)catalog.GetType().GetProperty("Entries")!.GetValue(catalog)!;
        void Seed(GameSession s,Action<JsonObject> edit){var root=JsonNode.Parse(s.Selected!.StateJson)!.AsObject();edit(root);s.Selected=(CharRow)commit.Invoke(store,[s.Selected,root.ToJsonString()])!;}
        GameSession Role(int job=0)
        {
            if(people.TryGetValue(job,out var s))return s;
            string account="avcraft"+job+suffix;store.CreateAccount(account,"synthetic-avatar-craft-only");var row=store.CreateCharacter(account,"合"+job.ToString("X")+suffix,job,0,0)!;
            s=new GameSession{Authed=true,Account=account,Selected=row,Stream=new MemoryStream(),Phase="Town",Town=38,Area=1,GamePort=10019};people[job]=s;online.TryAdd(row.Id,s);return s;
        }
        static AvatarCraftCatalog.Formula Recipe(int job,int part)=>AvatarCraftCatalog.For(job,part)??throw new InvalidOperationException("Missing original avatar formula");
        static long Material(int job,int part)=>Recipe(job,part).Advanced.Select(p=>p.Item).First(item=>AvatarServices.Material(job,item) is {Grade:2});
        int Prepare(GameSession s,long tool,int part,int count,int firstPeriod=3,long? firstStart=null,int secondPeriod=3,long? secondStart=null)
        {
            long item=Material(s.Selected!.Job,part),now=DateTimeOffset.UtcNow.ToUnixTimeSeconds();int ability=Recipe(s.Selected.Job,part).Standard[0];
            Seed(s,r=>{
                r["inventory"]=new JsonArray();r["avatar_inventory"]=JsonSerializer.SerializeToNode(Enumerable.Range(0,count).Select(n=>new long[]{n,item,n==0?firstPeriod:secondPeriod,n==0?firstStart??now:secondStart??now,1,ability}));
                foreach(string name in new[]{"avatar_dyes","avatar_locks","inventory_locks","sort_lock"})r.Remove(name);
            });
            var added=store.AddInventoryItem(s.Account!,s.Selected!.Id,tool,2);s.Selected=added.Row!;return added.Slot;
        }
        void Send(GameSession s,ushort op,byte[] body){((MemoryStream)s.Stream!).SetLength(0);dispatch(s,op,body).GetAwaiter().GetResult();}
        bool Ack(GameSession s,ushort op)=>frames(s).Last(f=>f.Class==1&&f.Op==op).Body[0]==1;
        byte[] Two(GameSession s,int toolSlot,int part)
        {
            long item=Material(s.Selected!.Job,part);var recipe=Recipe(s.Selected.Job,part);var b=new byte[22];
            BitConverter.GetBytes((ushort)toolSlot).CopyTo(b,0);BitConverter.GetBytes((ushort)0).CopyTo(b,2);BitConverter.GetBytes((uint)item).CopyTo(b,4);
            BitConverter.GetBytes((ushort)1).CopyTo(b,8);BitConverter.GetBytes((uint)item).CopyTo(b,10);BitConverter.GetBytes((uint)item).CopyTo(b,14);
            BitConverter.GetBytes((ushort)recipe.Standard[0]).CopyTo(b,18);return b;
        }
        byte[] Absolute(GameSession s,int toolSlot,int part,int count)
        {
            var recipe=Recipe(s.Selected!.Job,part);var b=new byte[144];BitConverter.GetBytes((ushort)toolSlot).CopyTo(b,13);BitConverter.GetBytes((uint)recipe.Fixed).CopyTo(b,16);
            BitConverter.GetBytes((ushort)recipe.Abilities[0]).CopyTo(b,20);BitConverter.GetBytes((ushort)count).CopyTo(b,22);
            for(int n=0;n<count;n++){BitConverter.GetBytes((ushort)n).CopyTo(b,24+6*n);BitConverter.GetBytes((uint)Material(s.Selected.Job,part)).CopyTo(b,26+6*n);}return b;
        }
        void Unchanged(GameSession s,ushort op,byte[] body,string label)
        {
            var before=s.Selected!;Send(s,op,body);check(!Ack(s,op)&&s.Selected!.StateJson==before.StateJson&&new CharStore(cfg,log,output).FindCharacter(before.Id)!.StateJson==before.StateJson,label);
        }
        void Fault(string sql)
        {
            string db=new MySqlConnectionStringBuilder(MySqlNativeStorage.Connection(cfg)).Database;
            var info=new ProcessStartInfo("docker"){UseShellExecute=false,CreateNoWindow=true,RedirectStandardInput=true,RedirectStandardOutput=true,RedirectStandardError=true};
            foreach(string p in new[]{"exec","-i","dnf100-stage1-mysql","sh","-c","MYSQL_PWD=\"$MYSQL_ROOT_PASSWORD\" exec mysql -uroot "+db})info.ArgumentList.Add(p);
            using var child=Process.Start(info)!;child.StandardInput.WriteLine(sql);child.StandardInput.Close();child.StandardOutput.ReadToEnd();child.StandardError.ReadToEnd();
            if(!child.WaitForExit(20000)||child.ExitCode!=0)throw new InvalidOperationException("Owned avatar craft fault setup failed");
        }
        try
        {
            test("all original job and ordinary avatar part recipes consume exactly their native two inputs",()=>{
                for(int job=0;job<16;job++)for(int part=0;part<8;part++)
                {
                    var s=Role(job);int source=Prepare(s,21,part,2);long material=Material(job,part);var recipe=Recipe(job,part);Send(s,99,Two(s,source,part));
                    check(Ack(s,99),$"original avatar recipe {job}/{part} accepts its real compatible advanced inputs");var items=CharStore.GetAvatarInventory(s.Selected!);
                    check(items.Count is 1 or 2&&items.Any(a=>a.Slot==0&&a.ItemId==material&&a.Count==1)&&items.All(a=>a.Slot is 0 or 1&&a.Period==3&&a.Count==1&&
                        (a.Slot==0?recipe.Advanced.Any(p=>p.Item==a.ItemId):recipe.Rare.Any(p=>p.Item==a.ItemId))),$"original avatar recipe {job}/{part} replaces its two cells with only declared base and optional rare results");
                    check(CharStore.GetInventory(s.Selected!).Single(i=>i.Slot==source).Count==1&&new CharStore(cfg,log,output).FindCharacter(s.Selected!.Id)!.StateJson==s.Selected.StateJson,
                        $"original avatar recipe {job}/{part} consumes one real tool and keeps its exact result after MySQL reopen");
                    coverage.Add(new{job,part,material,products=items.Select(a=>a.ItemId).ToArray()});
                }
                File.WriteAllText(Path.Combine(output,"original-avatar-craft-coverage.json"),JsonSerializer.Serialize(coverage,new JsonSerializerOptions{WriteIndented=true}));
            });
            test("all original jobs use the four and eight material native absolute forms without extra consumption",()=>{
                for(int job=0;job<16;job++)foreach(var (tool,count) in new(long,int)[]{(490706390,4),(490710163,8)})
                {
                    const int part=3;var s=Role(job);int source=Prepare(s,tool,part,count);var recipe=Recipe(job,part);Send(s,1113,Absolute(s,source,part,count));
                    check(Ack(s,1113)&&CharStore.GetAvatarInventory(s.Selected!) is [{Slot:0,Count:1} item]&&item.ItemId==recipe.Fixed&&item.Ability==recipe.Abilities[0],
                        $"original absolute recipe {job}/{count} grants the original fixed rare outfit and requested legal ability");
                    var ack=frames(s).Last(f=>f.Class==1&&f.Op==1113).Body;
                    check(ack.Length==55&&Enumerable.Range(0,count).All(n=>BitConverter.ToUInt16(ack,15+2*n)==n)&&CharStore.GetInventory(s.Selected!).Where(i=>i.ItemId==tool).Sum(i=>i.Count)==1,
                        $"original absolute recipe {job}/{count} acknowledges every actual consumed material position and one tool");
                }
            });
            test("time-limited two-piece crafting conserves the two original remaining durations",()=>{
                var s=Role();long now=DateTimeOffset.UtcNow.ToUnixTimeSeconds(),first=now-2*86400,second=now-2*86400;
                int source=Prepare(s,899,3,2,1,first,2,second);long low=DateTimeOffset.UtcNow.ToUnixTimeSeconds();Send(s,99,Two(s,source,3));long high=DateTimeOffset.UtcNow.ToUnixTimeSeconds();
                check(Ack(s,99),"two valid original 7/30-day pieces use the native golden tool");
                long summedEnds=first+7*86400+second+30*86400;
                foreach(var avatar in CharStore.GetAvatarInventory(s.Selected!))
                {
                    long end=Packets.AvatarExpiry(avatar.Period,avatar.PurchasedAt,high).ExpiresAt;
                    check(end>=summedEnds-high&&end<=summedEnds-low,"each actual result preserves only the combined remaining seconds rather than issuing a new full period");
                }
                check(new CharStore(cfg,log,output).FindCharacter(s.Selected!.Id)!.StateJson==s.Selected.StateJson,"the conserved original expiry persists across MySQL reopening");
            });
            test("all native jobs and eight parts use rare and unique clone coupons through their original C507 form",()=>{
                foreach(var (tool,grade) in new(long,int)[]{(490710134,3),(490706392,4)})for(int job=0;job<16;job++)for(int part=0;part<8;part++)
                {
                    var s=Role(job);int source=Prepare(s,tool,part,1);
                    var candidate=entries.OrderBy(p=>p.Key).First(p=>p.Value.Grade==grade&&p.Value.Part==part&&p.Value.CloneItem!=0&&p.Key!=p.Value.CloneItem&&
                        AvatarCraftCatalog.Find(job,p.Key)!=null&&AvatarCraftCatalog.Find(job,p.Value.CloneItem)?.Grade==grade);
                    int ability=Recipe(job,part).Abilities.First(a=>AvatarOptionRules.CanWear(s.Selected!,candidate.Key,a)&&AvatarOptionRules.CanWear(s.Selected!,candidate.Value.CloneItem,a));
                    long now=DateTimeOffset.UtcNow.ToUnixTimeSeconds();Seed(s,r=>r["avatar_inventory"]=new JsonArray(new JsonArray(0,candidate.Key,3,now,1,ability)));
                    var body=new byte[19];BitConverter.GetBytes((ushort)source).CopyTo(body,0);BitConverter.GetBytes(65u).CopyTo(body,7);BitConverter.GetBytes(1u).CopyTo(body,11);
                    Send(s,507,body);
                    check(Ack(s,507)&&CharStore.GetAvatarInventory(s.Selected!) is [{Slot:0,Count:1} item]&&item.ItemId==candidate.Value.CloneItem&&item.Ability==ability,
                        $"original clone coupon {tool} for {job}/{part} retains the selected ability and replaces the actual original outfit");
                    check(CharStore.GetInventory(s.Selected!).Where(i=>i.ItemId==tool).Sum(i=>i.Count)==1&&new CharStore(cfg,log,output).FindCharacter(s.Selected!.Id)!.StateJson==s.Selected.StateJson,
                        $"original clone coupon {tool} for {job}/{part} consumes one physical coupon and persists the exact native result");
                }
            });
            test("mixed expired locked and repeated material positions keep every actual source unchanged",()=>{
                var s=Role();int source=Prepare(s,21,3,2,1,DateTimeOffset.UtcNow.ToUnixTimeSeconds()-8*86400,1);
                Unchanged(s,99,Two(s,source,3),"an expired selected avatar cannot consume its tool or the other avatar");source=Prepare(s,21,3,2,1,null,3);
                Unchanged(s,99,Two(s,source,3),"a permanent and temporary outfit cannot silently merge");source=Prepare(s,21,3,2);Seed(s,r=>r["avatar_locks"]=new JsonObject{["1"]=true});
                Unchanged(s,99,Two(s,source,3),"a locked selected outfit preserves both inputs");source=Prepare(s,21,3,2);var duplicate=Two(s,source,3);duplicate[8]=duplicate[9]=0;
                Unchanged(s,99,duplicate,"duplicate avatar positions cannot synthesize a second material");
            });
            test("avatar crafting SQL failure retains both outfits and the tool for a real native retry",()=>{
                var s=Role();int source=Prepare(s,21,3,2);byte[] body=Two(s,source,3);
                Fault("CREATE TRIGGER audit_avatar_craft_reject BEFORE UPDATE ON cn100_world FOR EACH ROW SIGNAL SQLSTATE '45000' SET MESSAGE_TEXT='synthetic avatar craft failure';");
                try{Unchanged(s,99,body,"last-ledger SQL failure cannot consume avatars or grant a craft result");}
                finally{Fault("DROP TRIGGER IF EXISTS audit_avatar_craft_reject;");}
                Send(s,99,body);check(Ack(s,99)&&CharStore.GetInventory(s.Selected!).Single(i=>i.Slot==source).Count==1,"the same actual native form succeeds once after SQL recovers");
            });
            test("two avatar craft plans against one original source commit one tool and result only",()=>{
                var s=Role();int source=Prepare(s,21,3,2);var before=s.Selected!;long item=Material(0,3);int ability=Recipe(0,3).Standard[0];
                var tasks=Enumerable.Range(0,2).Select(n=>Task.Run(()=>store.CraftAvatar(before,source,21,[0,1],[item,item],3,item,ability,out _))).ToArray();Task.WaitAll(tasks);
                check(tasks.Count(t=>t.Result!=null)==1,"one physical avatar source accepts one concurrent crafting plan");s.Selected=store.FindCharacter(before.Id)!;
                check(CharStore.GetInventory(s.Selected).Single(i=>i.Slot==source).Count==1&&new CharStore(cfg,log,output).FindCharacter(before.Id)!.StateJson==s.Selected.StateJson,
                    "the concurrent losing plan consumes no spare tool and leaves one durable result");
            });
        }
        finally{foreach(var s in people.Values)online.TryRemove(s.Selected!.Id,out _);}
    }
}
