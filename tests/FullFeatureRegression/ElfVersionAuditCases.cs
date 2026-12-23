using System.Collections.Concurrent;
using System.Reflection;
using System.Runtime.ExceptionServices;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Diagnostics;
using System.Numerics;
using FreshRoot;
using MySqlConnector;

internal static class ElfVersionAuditCases
{
    private const BindingFlags Hidden=BindingFlags.Instance|BindingFlags.Static|BindingFlags.NonPublic;
    private static object? Call(object? target,string method,params object?[] arguments)
    {
        try{return (target?.GetType()??typeof(GameServer)).GetMethod(method,Hidden)!.Invoke(target,arguments);}
        catch(TargetInvocationException error)when(error.InnerException!=null){ExceptionDispatchInfo.Capture(error.InnerException).Throw();throw;}
    }
    private static object Await(object task)
    {
        ((Task)task).GetAwaiter().GetResult();return task.GetType().GetProperty("Result")?.GetValue(task)!;
    }
    internal static void Run(AppConfig cfg,CharStore store,FileLog log,string output,GameServer game,
        ConcurrentDictionary<int,GameSession> online,Action<string,Action> test,Action<bool,string> check,
        Func<GameSession,ushort,byte[],Task> dispatch,
        Func<GameSession,List<(byte Class,ushort Op,byte[] Body)>> frames)
    {
        var activities=store.ActivitySwitches;
        var profile=JsonSerializer.Deserialize<ActivityControl.Snapshot>(File.ReadAllBytes("config/100cn-elf20220421.activities.json"))!;
        var before=activities.Read();
        var updates=before.Events.Select(entry=>profile.Events.FirstOrDefault(target=>target.Id==entry.Id)??entry with {Enabled=false}).ToArray();
        activities.Update(before.Revision,true,updates);
        string suffix=Guid.NewGuid().ToString("N")[..8],account="elf"+suffix;
        store.CreateAccount(account,"synthetic-elf-only");var role=store.CreateCharacter(account,"森"+suffix,0,0,0)!;
        role=store.SetLevel(account,role.Id,100)!;
        var session=new GameSession{Authed=true,Account=account,Selected=role,Stream=new MemoryStream(),Phase="Town",Town=WorldTreeStory.Town,Area=0,X=594,Y=237,GamePort=10019};
        online.TryAdd(role.Id,session);
        void Clear()=>((MemoryStream)session.Stream!).SetLength(0);
        void Invoke(string method,params object?[] args)=>Await(Call(game,method,args)!);
        object Market()=>Await(Call(game,"EnsureAuctionStateAsync")!);
        JsonObject View()=>JsonSerializer.SerializeToNode(Market(),Market().GetType())!.AsObject();
        JsonObject Festival()=>View()["Festivals"]?[account]?.DeepClone().AsObject()??new JsonObject();
        int Day()=> (int)Call(null,"FestivalDay",DateTimeOffset.UtcNow)!;
        void Seed(Action<JsonObject> edit) {
            var market=Market();var change=Call(null,"BeginAuctionChange",market,0UL)!;
            var accountState=Festival();edit(accountState);
            var added=change.GetType().GetProperty("Added")!.GetValue(change)!;
            var festivals=(System.Collections.IDictionary)added.GetType().GetProperty("Festivals")!.GetValue(added)!;
            var festivalType=typeof(GameServer).GetNestedType("Festival",BindingFlags.NonPublic)!;
            festivals[account]=JsonSerializer.Deserialize(accountState.ToJsonString(),festivalType)!;
            check((bool)Call(game,"CommitAuctionChange",market,change,Array.Empty<CharStore.AuctionEdit>())!,"synthetic activity fixture uses the real journal commit");
        }
        void Fault(string sql) {
            var options=new MySqlConnectionStringBuilder(MySqlNativeStorage.Connection(cfg));
            var info=new ProcessStartInfo("docker"){UseShellExecute=false,CreateNoWindow=true,RedirectStandardInput=true,RedirectStandardOutput=true,RedirectStandardError=true};
            foreach(string part in new[]{"exec","-i","dnf100-stage1-mysql","sh","-c","MYSQL_PWD=\"$MYSQL_ROOT_PASSWORD\" exec mysql -uroot "+options.Database})info.ArgumentList.Add(part);
            using var child=Process.Start(info)!;child.StandardInput.WriteLine(sql);child.StandardInput.Close();child.StandardOutput.ReadToEnd();child.StandardError.ReadToEnd();
            if(!child.WaitForExit(20000)||child.ExitCode!=0)throw new InvalidOperationException("Synthetic elf fault setup failed");
        }
        void Event(uint id,int a,int? b=null) {
            using var bytes=new MemoryStream();using var writer=new BinaryWriter(bytes);writer.Write(id);writer.Write(a);if(b!=null)writer.Write(b.Value);
            dispatch(session,681,bytes.ToArray()).GetAwaiter().GetResult();
        }
        long Held(long item)=>CharStore.GetInventory(session.Selected!).Where(row=>row.ItemId==item).Sum(row=>row.Count);
        test("elf profile exposes matching town and activity aliases",()=>{
            var ids=activities.VisibleEventIds();
            check(new ushort[]{4180,4181,4179,4182,4188,10003,2535,2552,2615,368,851}.All(ids.Contains),"target version town and four activity entry points are visible together");
            check(!ids.Contains((ushort)601)&&!ids.Contains((ushort)4171)&&!ids.Contains((ushort)2403),"unrelated optional minigames are not activated by the version profile");
            var reopened=new ActivityControl(store.StateDir);check(reopened.Read().MasterEnabled&&reopened.VisibleEventIds().SequenceEqual(ids),"profile persists through reload");
        });
        test("all twenty forest stages have a reachable original goal",()=>{
            check(ElfForest.Stages.Count()==20&&ElfForest.Daily==1&&ElfForest.Capacity==3,"official forest stage count and accumulated reward chances");
            foreach(var stage in ElfForest.Stages.OrderBy(stage=>stage.Index)) {
                var reachable=new HashSet<uint>{stage.Start};var queue=new Queue<ElfForest.Room>();queue.Enqueue(stage.Rooms.Single(room=>room.Map==stage.Start));
                while(queue.TryDequeue(out var room))foreach(var next in stage.Rooms.Where(room.LeadsTo))if(reachable.Add(next.Map))queue.Enqueue(next);
                check(reachable.Contains(stage.Finish),$"forest stage {stage.Index+1} goal reachable by original doors/warps");
                check(stage.Rooms.Select(room=>room.Map).Distinct().Count()==stage.Rooms.Length&&stage.Rooms.Count(room=>room.Goal)==1,$"forest stage {stage.Index+1} map identity and single goal");
                check(stage.Unlocked(stage.Previous<0?0:1u<<stage.Previous)&&!stage.Unlocked(stage.Previous<0?uint.MaxValue:0)==(stage.Previous>=0),$"forest stage {stage.Index+1} prerequisite gate");
            }
        });
        test("forest display initializes only one chance without spending entry",()=>{
            Clear();Invoke("PublishForestAsync",session.Stream,session);
            var reply=frames(session).Single(frame=>frame.Op==2162).Body;
            check(reply.Length==24&&BitConverter.ToInt32(reply,20)==1&&reply.Take(20).All(value=>value==0),"first native display includes exactly one reward chance and no invented clears");
            var state=Festival()["Forest"]!;check(state["Chances"]!.GetValue<int>()==1&&state["Revision"]!.GetValue<long>()==0,"display starts the accumulation clock without a paid run");
            Clear();Invoke("PublishForestAsync",session.Stream,session);
            check(BitConverter.ToInt32(frames(session).Single(frame=>frame.Op==2162).Body,20)==1,"repeat display cannot refill chances");
            var progress=typeof(GameServer).GetNestedType("ForestProgress",BindingFlags.NonPublic)!;
            object restored=JsonSerializer.Deserialize(new JsonObject{["Day"]=Day()-10,["Chances"]=0}.ToJsonString(),progress)!;
            check((int)Call(restored,"Available",Day())! ==3,"ten missed days cap at three accumulated chances");
        });
        test("forest failures and duplicate wins cannot spend a reward twice",()=>{
            var stage=ElfForest.Stages.OrderBy(stage=>stage.Index).First();
            var run=new ElfForest.Run(account,role.Id,stage,0);
            var festivalType=typeof(GameServer).GetNestedType("Festival",BindingFlags.NonPublic)!;
            object initial=JsonSerializer.Deserialize(Festival().ToJsonString(),festivalType)!;
            check(Call(initial,"FinishForest",run,Day(),true)==null,"unfinished forest run does not consume chance");
            run.Won=true;
            var finish=Call(initial,"FinishForest",run,Day(),true)!;
            var next=finish.GetType().GetField("Item1")!.GetValue(finish)!;
            uint box=(uint)finish.GetType().GetField("Item2")!.GetValue(finish)!;
            var nextJson=JsonSerializer.SerializeToNode(next,festivalType)!;
            check(box==stage.FirstBox&&nextJson["Forest"]!["Chances"]!.GetValue<int>()==0,"first successful clear earns native first box and spends one chance");
            check(Call(next,"FinishForest",run,Day(),true)==null,"same run identifier cannot advance or grant twice");
            var noChance=new ElfForest.Run(account,role.Id,stage,1){Won=true};
            var second=Call(next,"FinishForest",noChance,Day(),true)!;
            check((uint)second.GetType().GetField("Item2")!.GetValue(second)! ==0,"another clear with no reward chance creates no reward box");
        });
        test("world tree rule table matches original daily weekly and challenge rewards",()=>{
            check(FestivalRules.TreeMissions.Length==18&&FestivalRules.TreePoints.Length==12,"official tree mission and point reward counts");
            check(FestivalRules.TreeMissions.Where(rule=>rule.Group=="daily").Select(rule=>(rule.Goal,rule.Points,rule.Count)).SequenceEqual(new[]{(3,10,10),(1,30,25),(1,30,25),(1,30,25)}),"four original daily requirements, points and leaves");
            check(FestivalRules.TreeMissions.Single(rule=>rule.Group=="challenge"&&rule.Kind=="raid clear").Goal==6&&
                FestivalRules.TreeMissions.Single(rule=>rule.Group=="challenge"&&rule.Kind=="defense play").Goal==20,"six raid clears and twenty distinct defense days");
            check(FestivalRules.TreePoints.Select(rule=>rule.Threshold).SequenceEqual(new[]{200,800,1000,1200,1800,2000,2200,2400,3000,3200,3400,4100}),"original point milestones retained");
            check(FestivalRules.ElderShop.Single(rule=>rule.Item==490026072) is {Price:1,Period:"daily",Cap:3},"original additional-entry coupon price and limit");
        });
        test("native elf town panels publish their own independent fields",()=>{
            Clear();Invoke("PublishSong03Async",session.Stream,session);Invoke("PublishWorldTree03Async",session.Stream,session);
            check(frames(session).Any(frame=>frame.Op==2149)&&frames(session).Any(frame=>frame.Op==2163&&frame.Body.Length==238),"defense and tree native panels both respond");
            var progress=typeof(GameServer).GetNestedType("TreeFacts",BindingFlags.NonPublic)!;
            int day=Day();var facts=JsonSerializer.Deserialize(new JsonObject{["Day"]=day-1,["Week"]=(day-3)/7,["ProperToday"]=3,["Points"]=200,["LoginAll"]=7,["PointMask"]=1}.ToJsonString(),progress)!;
            var rolled=Call(facts,"At",day)!;var json=JsonSerializer.SerializeToNode(rolled,progress)!;
            check(json["ProperToday"]!.GetValue<int>()==0&&json["Points"]!.GetValue<int>()==200&&json["LoginAll"]!.GetValue<int>()==7&&json["PointMask"]!.GetValue<uint>()==1,"daily reset keeps accumulated points, login facts and paid milestones");
        });
        test("tree mission claim atomically crosses a point milestone once",()=>{
            Seed(state=>state["Tree"]=new JsonObject{["Day"]=Day(),["Week"]=(Day()-3)/7,["ProperToday"]=3,["Points"]=190});
            int beforeCount=View()["Mails"]!.AsArray().Count;Clear();Event(4182,1,0);
            var tree=Festival()["Tree"]!;var mails=View()["Mails"]!.AsArray().Skip(beforeCount).ToArray();
            check(frames(session).Any(frame=>frame.Class==1&&frame.Op==681&&frame.Body[0]==1),"actual world-tree native claim accepted");
            check(tree["Points"]!.GetValue<int>()==200&&(tree["DailyMask"]!.GetValue<uint>()&1)==1&&(tree["PointMask"]!.GetValue<uint>()&1)==1,"daily claim and crossed 200-point milestone persist together");
            check(mails.Length==2&&mails.Any(mail=>mail!["Items"]![0]!["ItemId"]!.GetValue<long>()==490025698)&&mails.Any(mail=>mail!["Items"]![0]!["ItemId"]!.GetValue<long>()==490025663),"mission leaves and contract milestone are two durable native mails");
            Clear();Event(4182,1,0);check(View()["Mails"]!.AsArray().Count==beforeCount+2&&frames(session).Any(frame=>frame.Class==1&&frame.Op==681&&frame.Body[0]==0),"repeated claim adds neither mail nor points");
        });
        test("tree claim storage failure retains points and original claim bit",()=>{
            Seed(state=>{state["Tree"]!["CraftToday"]=1;});int mails=View()["Mails"]!.AsArray().Count;var beforeTree=Festival()["Tree"]!.ToJsonString();
            Fault("CREATE TRIGGER audit_elf_reject BEFORE UPDATE ON cn100_documents FOR EACH ROW SIGNAL SQLSTATE '45000' SET MESSAGE_TEXT='synthetic elf failure';");
            try {Clear();Event(4182,1,3);check(Festival()["Tree"]!.ToJsonString()==beforeTree&&View()["Mails"]!.AsArray().Count==mails,"failed activity document write grants no points or mail");}
            finally{Fault("DROP TRIGGER IF EXISTS audit_elf_reject;");}
            Clear();Event(4182,1,3);check(Festival()["Tree"]!["Points"]!.GetValue<int>()==230&&View()["Mails"]!.AsArray().Count==mails+1,"same unconsumed daily mission retries once after recovery");
        });
        test("elder original weekly shop commits leaves goods and account limit",()=>{
            session.Selected=store.AddInventoryItem(account,role.Id,WorldTreeStory.Reward,1000).Row!;
            long before=Held(WorldTreeStory.Reward);
            var item=Await(Call(game,"BuyElderAsync",session,490025695u,1u)!);
            check(item!=null,"real native elder exchange accepts supported reward");session.Selected=store.FindCharacter(role.Id)!;
            check(Held(WorldTreeStory.Reward)==before-100&&Held(490025695)==1,"exchange charges 100 native leaves and grants selected gem box");
            var state=session.Selected.StateJson;var repeat=Await(Call(game,"BuyElderAsync",session,490025695u,1u)!);
            check(repeat==null&&store.FindCharacter(role.Id)!.StateJson==state,"account weekly repeat leaves inventory and currency intact");
            check(JsonNode.Parse(store.ReadNativeDocument("auction-mailbox")!)!["Festivals"]![account]!["Elder"]!["490025695"]!["Quantity"]!.GetValue<int>()==1,"weekly shop receipt is in durable MySQL document");
        });
        test("all thirty-five native jewel combinations use real gems and preserve album",()=>{
            check(ModCatalog.HasRepair("elf-jewel-enchant-v1")&&ModCatalog.HasRepair("4181"),"live matching client includes both native jewel repair resources");
            session.Selected=store.EnsureStarterEquipment(account,role.Id).Row!;
            foreach(var gem in FestivalRules.Gems)session.Selected=store.AddInventoryItem(account,role.Id,gem.Item,40).Row!;
            session.X=285;session.Y=268;
            check((bool)Call(null,"CanWearJewel03",session.Selected)!,"actual equipped role can carry a reversible native jewel overlay");
            var before=FestivalRules.Gems.ToDictionary(gem=>gem.Item,gem=>Held(gem.Item));
            foreach(var set in FestivalRules.Sets) {
                int mask=set.Key.Aggregate(0,(current,letter)=>current|(1<<(letter-'A')));Clear();Event(4179,mask);
                var accountState=Festival();
                check(frames(session).Any(frame=>frame.Class==1&&frame.Op==681&&frame.Body[0]==1),$"native jewel {set.Key} accepts actual supported composition");
                check(accountState["ActiveRing"]!["Set"]!.GetValue<int>()==set.Id,$"native jewel {set.Key} selects its own effect");
                string paid=store.FindCharacter(role.Id)!.StateJson;Clear();Event(4179,mask);
                check(frames(session).Any(frame=>frame.Class==1&&frame.Op==681&&frame.Body[0]==0)&&store.FindCharacter(role.Id)!.StateJson==paid,$"native jewel {set.Key} cannot charge again while active");
                Clear();Event(4179,0);check(frames(session).Any(frame=>frame.Class==1&&frame.Op==681&&frame.Body[0]==1),$"native jewel {set.Key} can be removed");
            }
            check(FestivalRules.Gems.All(gem=>Held(gem.Item)==before[gem.Item]-15),"35 combinations consume each of seven gems exactly fifteen times");
            check(BitOperations.PopCount(Festival()["FoundSets"]!.GetValue<ulong>())==35&&Festival()["Tree"]!["CraftAll"]!.GetValue<int>()>=35,"album retains all 35 sets and tree crafting facts after removing effects");
        });
        online.TryRemove(role.Id,out _);
    }
}
