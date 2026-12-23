using System.Collections.Concurrent;
using System.Reflection;
using System.Text.Json;
using System.Text.Json.Nodes;
using FreshRoot;

internal static class ForestRunAuditCases
{
    private readonly record struct Node(int Room,int Taken,int Defeated,bool Spice);
    private static int[] Route(ElfForest.Stage stage,bool supply)
    {
        var monsters=stage.Rooms.Select((room,index)=>(room,index)).Where(pair=>pair.room.Monster==ElfForest.SpiceMonster).Select(pair=>pair.index).ToArray();
        Node Resolve(Node node)
        {
            var room=stage.Rooms[node.Room];int pot=ElfForest.SpiceIndex(stage.Dungeon,room.Map);
            if(pot>=0 && !node.Spice && (node.Taken&(1<<pot))==0)node=node with {Spice=true,Taken=node.Taken|(1<<pot)};
            int enemy=Array.IndexOf(monsters,node.Room);
            if(enemy>=0 && (node.Defeated&(1<<enemy))==0 && node.Spice)node=node with {Spice=false,Defeated=node.Defeated|(1<<enemy)};
            return node;
        }
        var start=Resolve(new(stage.StartRoom,0,0,supply));var parents=new Dictionary<Node,Node?>{{start,null}};var queue=new Queue<Node>();queue.Enqueue(start);Node? final=null;
        while(queue.TryDequeue(out var here))
        {
            if(stage.Rooms[here.Room].Goal){final=here;break;}
            int monster=Array.IndexOf(monsters,here.Room);
            if(monster>=0 && (here.Defeated&(1<<monster))==0)continue;
            for(int next=0;next<stage.Rooms.Length;next++)if(stage.Rooms[here.Room].LeadsTo(stage.Rooms[next]))
            {
                var target=Resolve(here with {Room=next});if(parents.TryAdd(target,here))queue.Enqueue(target);
            }
        }
        if(final==null)throw new InvalidDataException("Original forest stage has no legal spice/door route: "+stage.Index);
        var path=new List<int>();for(Node? at=final;at!=null;at=parents[at.Value])path.Add(at.Value.Room);path.Reverse();return path.ToArray();
    }
    internal static void Run(AppConfig cfg,CharStore store,FileLog log,string output,GameServer game,ConcurrentDictionary<int,GameSession> online,
        Action<string,Action> test,Action<bool,string> check,Func<GameSession,ushort,byte[],Task> dispatch,Func<GameSession,List<(byte Class,ushort Op,byte[] Body)>> frames)
    {
        var activities=store.ActivitySwitches;var source=JsonSerializer.Deserialize<ActivityControl.Snapshot>(File.ReadAllBytes("config/100cn-elf20220421.activities.json"))!;
        var previous=activities.Read();activities.Update(previous.Revision,true,previous.Events.Select(entry=>source.Events.FirstOrDefault(item=>item.Id==entry.Id)??entry with{Enabled=false}).ToArray());
        string suffix=Guid.NewGuid().ToString("N")[..8],account="forest"+suffix;store.CreateAccount(account,"synthetic-forest-paths");
        var row=store.CreateCharacter(account,"林"+suffix,0,0,0)!;row=store.SetLevel(account,row.Id,100)!;row=store.SetTutorialFinished(account,row.Id)!;
        var player=new GameSession{Authed=true,Account=account,Selected=row,Roster=store.ListCharacters(account),Stream=new MemoryStream(),Phase="Town",Town=WorldTreeStory.Town,Area=WorldTreeStory.Area,GamePort=10019};online.TryAdd(row.Id,player);
        void Send(ushort op,byte[] body)=>dispatch(player,op,body).GetAwaiter().GetResult();
        void Clear()=>((MemoryStream)player.Stream!).SetLength(0);
        JsonObject Market()=>JsonNode.Parse(store.ReadNativeDocument("auction-mailbox")!)!.AsObject();
        JsonNode Forest()=>Market()["Festivals"]![account]!["Forest"]!;
        byte[] Select(uint id){var body=new byte[25];BitConverter.GetBytes(id).CopyTo(body,0);return body;}
        byte[] Death(uint actor,bool passive=false)
        {
            var body=new byte[passive?70:38];BitConverter.GetBytes(actor).CopyTo(body,0);
            if(passive){body[4]=body[5]=255;body[37]=1;}return body;
        }
        long Spice()=>CharStore.GetInventory(player.Selected!).Where(item=>item.ItemId==ElfForest.Spice).Sum(item=>item.Count);
        var stages=ElfForest.Stages.OrderBy(stage=>stage.Index).ToArray();var completed=new List<object>();
        test("native forest rejects locked stages without charging fatigue or inventing an account clear",()=>
        {
            string state=player.Selected!.StateJson;Send(16,Select(stages[1].Dungeon));
            check(player.Phase=="Town"&&player.ForestRun==null&&player.Selected!.StateJson==state,"second stage needs the real saved first-stage prerequisite");
        });
        test("all twenty native forest stages run through doors warps spice deaths and durable completion",()=>
        {
            int fatigue=CharStore.GetFatigue(player.Selected!),gold=CharStore.GetGold(player.Selected!);ulong exp=CharStore.GetExp(player.Selected!);
            foreach(var stage in stages)
            {
                Clear();Send(15,[]);Send(16,Select(stage.Dungeon));
                check(player.Phase=="DungeonSelect"&&player.ForestRun?.Stage==stage&&player.MapId==stage.Start,"stage "+(stage.Index+1)+" enters its actual native starting map");
                Send(37,[]);check(player.ForestRun!.Clock.IsRunning&&frames(player).Count(frame=>frame.Op==1474)==1,"stage timer starts exactly once on actual first loading completion");
                long firstElapsed=player.ForestRun.Clock.ElapsedTicks;Send(37,[]);
                check(player.ForestRun.Clock.ElapsedTicks>=firstElapsed&&frames(player).Count(frame=>frame.Op==1474)==1,"repeated native loading cannot reset the stage timer");
                uint startMap=player.MapId;Send(45,[255,255]);check(player.MapId==startMap,"out-of-map forest coordinates cannot skip a native wall or goal");
                var path=Route(stage,Spice()>0);int collected=0,thrown=0;
                foreach(int roomIndex in path)
                {
                    var room=stage.Rooms[roomIndex];
                    if(player.Room!=roomIndex)
                    {
                        Send(45,[room.X,room.Y]);check(player.MapId==room.Map&&player.Room==roomIndex,"stage "+(stage.Index+1)+" follows an original door or warp");Send(37,[]);
                    }
                    int pot=ElfForest.SpiceIndex(stage.Dungeon,room.Map);
                    if(pot>=0&&!player.ForestRun!.Taken.Contains(pot)&&Spice()==0)
                    {
                        Send(39,Death(ElfForest.SpiceObject,true));check(Spice()==1&&player.ForestRun.Taken.Contains(pot),"native passive-object report grants one dated forest spice");
                        Send(39,Death(ElfForest.SpiceObject,true));check(Spice()==1,"same original spice object cannot issue a second supply");collected++;
                    }
                    if(room.Monster==0 || player.KilledByMap.TryGetValue(room.Map,out var prior)&&prior.Contains(ElfForest.Actor(roomIndex)))continue;
                    if(room.Monster==ElfForest.SpiceMonster)
                    {
                        Send(39,Death(ElfForest.Actor(roomIndex)));check(!player.KilledByMap.TryGetValue(room.Map,out var blocked)||!blocked.Contains(ElfForest.Actor(roomIndex)),"spice monster cannot be cleared before actual item use");
                        var item=CharStore.GetInventory(player.Selected!).Single(entry=>entry.ItemId==ElfForest.Spice);var use=new byte[15];BitConverter.GetBytes((ushort)item.Slot).CopyTo(use,0);BitConverter.GetBytes(1234u).CopyTo(use,3);BitConverter.GetBytes(ElfForest.Spice).CopyTo(use,7);
                        if(player.ForestRun!.Clock.ElapsedMilliseconds<player.ForestRun.NextThrow)
                        {
                            Send(44,use);check(Spice()==1&&player.ForestRun.ThrownAt!=room.Map,"original spice cooldown rejects a premature second throw without consuming the new supply");
                            int remaining=checked((int)Math.Max(0,player.ForestRun.NextThrow-player.ForestRun.Clock.ElapsedMilliseconds));
                            Task.Delay(remaining+5).GetAwaiter().GetResult();
                        }
                        Send(44,use);check(player.ForestRun!.ThrownAt==room.Map&&Spice()==0,"native spice use consumes the dated supply in its corresponding room");thrown++;
                    }
                    Send(39,Death(ElfForest.Actor(roomIndex)));
                    check(player.KilledByMap.TryGetValue(room.Map,out var dead)&&dead.Contains(ElfForest.Actor(roomIndex)),"native stage monster report records the original per-room actor once");
                }
                check(player.ForestRun is {Won:true,Paid:true}&&player.SettlementStarted&&player.MapId==stage.Finish,"stage "+(stage.Index+1)+" finishes and saves through its actual goal actor");
                uint cleared=Forest()["Cleared"]!.GetValue<uint>();int letters=Market()["Mails"]!.AsArray().Count;
                Send(39,Death(ElfForest.Actor(player.Room)));Send(46,[]);Send(46,[]);
                check(player.SettlementPublished&&Forest()["Cleared"]!.GetValue<uint>()==cleared&&Market()["Mails"]!.AsArray().Count==letters,"duplicate forest death and result do not advance or mail the same win twice");
                Send(42,[]);check(player.Phase=="Town"&&player.ForestRun==null&&player.Town==WorldTreeStory.Town,"native forest return retires the completed run in its original village");
                check(CharStore.GetFatigue(player.Selected!)==fatigue&&CharStore.GetGold(player.Selected!)==gold&&CharStore.GetExp(player.Selected!)==exp,"forest path does not award ordinary EXP gold or spend ordinary fatigue");
                completed.Add(new{stage=stage.Index+1,stage.Dungeon,rooms=path.Length,collected,thrown,cleared,letters});
                File.WriteAllText(Path.Combine(output,"forest-native-progress.json"),JsonSerializer.Serialize(new{completed=false,stages=completed},new JsonSerializerOptions{WriteIndented=true}));
            }
            var final=Forest();check(final["Cleared"]!.GetValue<uint>()==0xfffff&&final["Chances"]!.GetValue<int>()==0,"all twenty native completion bits persist while a single daily reward chance is consumed once");
            check(Market()["Mails"]!.AsArray().Count(mail=>mail!["ToCharId"]!.GetValue<int>()==row.Id&&mail["Items"]!.AsArray().Any(item=>item!["ItemId"]!.GetValue<long>()==stages[0].FirstBox))==1,"the first native box is mailed exactly once despite all twenty same-day stage wins");
            var reload=new CharStore(cfg,log,output);check(JsonNode.DeepEquals(JsonNode.Parse(reload.ReadNativeDocument("auction-mailbox")!),JsonNode.Parse(store.ReadNativeDocument("auction-mailbox")!)),"complete forest progress and reward chance survive a separate MySQL reader");
            File.WriteAllText(Path.Combine(output,"forest-native-progress.json"),JsonSerializer.Serialize(new{completed=true,passed=true,stages=completed},new JsonSerializerOptions{WriteIndented=true}));
        });
        test("real forest timer expiration rejects late doors and forged goal reports without a reward",()=>
        {
            var stage=stages.MinBy(stage=>stage.Seconds)!;int letters=Market()["Mails"]!.AsArray().Count;uint completedMask=Forest()["Cleared"]!.GetValue<uint>();
            Send(16,Select(stage.Dungeon));Send(37,[]);var run=player.ForestRun!;uint before=player.MapId;
            Console.WriteLine("Validating actual forest timeout: "+stage.Seconds+" seconds, original stage "+(stage.Index+1));
            Task.Delay(TimeSpan.FromSeconds(stage.Seconds)+TimeSpan.FromMilliseconds(80)).GetAwaiter().GetResult();
            var goal=stage.Rooms.Single(room=>room.Goal);Send(45,[goal.X,goal.Y]);Send(39,Death(ElfForest.Actor(Array.IndexOf(stage.Rooms,goal))));Send(46,[]);
            check(!run.Timely&&!run.Won&&!player.SettlementPublished&&player.MapId==before,"expired actual stage cannot move to its goal or settle a forged distant actor");
            check(Forest()["Cleared"]!.GetValue<uint>()==completedMask&&Market()["Mails"]!.AsArray().Count==letters,"a real elapsed deadline adds no account progress or reward letter");
            Send(42,[]);check(player.Phase=="Town"&&player.ForestRun==null,"expired stage can still return to its original town");
        });
        online.TryRemove(row.Id,out _);
    }
}
