using System.Collections.Concurrent;
using System.Reflection;
using System.Text.Json;
using System.Text.Json.Nodes;
using FreshRoot;

internal static class Level100PartyAuditCases
{
    internal static void Run(AppConfig cfg,CharStore store,FileLog log,string output,GameServer game,ConcurrentDictionary<int,GameSession> online,
        Action<string,Action> test,Action<bool,string> check,Func<GameSession,ushort,byte[],Task> dispatch,Func<GameSession,List<(byte Class,ushort Op,byte[] Body)>> frames)
    {
        string suffix=Guid.NewGuid().ToString("N")[..8];int sequence=0;
        var hub=(PartyHub)typeof(GameServer).GetField("_parties",BindingFlags.Instance|BindingFlags.NonPublic)!.GetValue(game)!;
        var commit=typeof(CharStore).GetMethod("CommitCharacterState",BindingFlags.Instance|BindingFlags.NonPublic,null,[typeof(CharRow),typeof(string)],null)!;
        var all=new List<GameSession>();var report=new List<object>();
        GameSession[] Party(int count)
        {
            uint party=0;var people=new List<GameSession>();
            for(int i=0;i<count;i++)
            {
                string account="mine"+(sequence++)+suffix;store.CreateAccount(account,"synthetic-native-level100-party");var row=store.CreateCharacter(account,"矿"+sequence+suffix,0,0,0)!;
                row=store.SetLevel(account,row.Id,100)!;row=store.SetTutorialFinished(account,row.Id)!;
                var root=JsonNode.Parse(row.StateJson)!.AsObject();root["completed_quests"]=new JsonArray(12126,12143,12185);
                row=(CharRow)commit.Invoke(store,[row,root.ToJsonString()])!;
                var player=new GameSession{Authed=true,Account=account,Selected=row,Roster=store.ListCharacters(account),Stream=new MemoryStream(),Phase="Town",Town=80,Area=1,GamePort=10019};
                online.TryAdd(row.Id,player);party=hub.Join(party,account,(uint)row.Id).PartyId;player.PartyId=party;people.Add(player);all.Add(player);
            }
            return people.ToArray();
        }
        void Send(GameSession player,ushort opcode,byte[] body)=>dispatch(player,opcode,body).GetAwaiter().GetResult();
        byte[] Select(uint dungeon,byte difficulty){var body=new byte[25];BitConverter.GetBytes(dungeon).CopyTo(body,0);body[4]=difficulty;return body;}
        test("original level-100 ordinary mines retain their complete two- and four-player routes",()=>
        {
            foreach(int members in new[]{2,4})foreach(uint dungeon in new uint[]{100000176,100000177,100000178,100000179,100000180,100000181})
            {
                var people=Party(members);var leader=people[0];byte difficulty=(byte)(dungeon<=100000177?1:2);
                Send(leader,16,Select(dungeon,difficulty));
                check(people.All(player=>player.Phase=="DungeonSelect"&&player.DungeonId==dungeon&&player.MapId==leader.MapId),"original mine "+dungeon+" enters the complete "+members+"-member party");
                check(people.All(player=>CharStore.GetFatigue(player.Selected!)==148),"original mine entry charges eight fatigue once for each actual member");
                var route=leader.ActiveDungeonRoute;
                check(route!=null&&people.All(player=>ReferenceEquals(player.ActiveDungeonRoute,route)),"all original mine rooms share one actual chosen CN100 maze");
                foreach(var player in people)Send(player,37,[]);
                int rooms=0,kills=0;
                while(!leader.SettlementStarted && ++rooms<=64)
                {
                    foreach(var actor in Packets.BaseRoomMonsters(leader.MapId).Where(actor=>actor.Item5!=1&&!Packets.IsExtendedFriend(leader.MapId,actor.Item1)))
                    {
                        var death=new byte[38];BitConverter.GetBytes((uint)actor.Item1).CopyTo(death,0);Send(people[kills++%people.Length],39,death);
                        check(people.All(player=>player.KilledByMap.TryGetValue(player.MapId,out var dead)&&dead.Contains(actor.Item1)),"original mine native enemy dies once in each member's shared room");
                    }
                    if(leader.SettlementStarted)break;
                    var cells=route!.Rooms.Where(room=>!room.Layer).ToArray();var parents=new Dictionary<uint,uint>{{leader.MapId,0}};var queue=new Queue<uint>();queue.Enqueue(leader.MapId);
                    while(queue.Count>0&&!parents.ContainsKey(route.Boss))
                    {
                        uint here=queue.Dequeue();var cell=cells.Single(room=>room.Id==here);
                        foreach(var next in cells.Where(room=>Math.Abs(room.X-cell.X)+Math.Abs(room.Y-cell.Y)==1&&!parents.ContainsKey(room.Id)))
                        {parents[next.Id]=here;queue.Enqueue(next.Id);}
                    }
                    check(parents.ContainsKey(route.Boss),"original chosen CN100 mine maze has a reachable boss");
                    uint nextMap=route.Boss;while(parents[nextMap]!=leader.MapId)nextMap=parents[nextMap];var nextRoom=cells.Single(room=>room.Id==nextMap);
                    var move=new byte[64];move[0]=nextRoom.X;move[1]=nextRoom.Y;Send(leader,45,move);
                    check(people.All(player=>player.MapId==nextMap),"all mine party members follow the original valid door");foreach(var player in people)Send(player,37,[]);
                }
                check(people.All(player=>player.SettlementStarted)&&rooms>1,"actual original mine boss kill enables all "+members+" results");Send(leader,46,new byte[16]);
                check(people.All(player=>player.SettlementPublished),"each original mine member receives its own saved native clear");
                Send(leader,42,[]);check(people.All(player=>player.Phase=="Town"&&player.Town==80&&player.Area==1&&player.OrdinaryRun==null),"complete original mine party returns to Chester's original entry");
                var reload=new CharStore(cfg,log,output);check(people.All(player=>reload.FindCharacter(player.Selected!.Id)!.StateJson==player.Selected.StateJson),"complete original level-100 mine rewards survive independent MySQL reload");
                report.Add(new{dungeon,difficulty,members,rooms,kills,maze=route!.Maze,first=route.First,boss=route.Boss});
                File.WriteAllText(Path.Combine(output,"level100-party-routes.json"),JsonSerializer.Serialize(new{completed=false,runs=report},new JsonSerializerOptions{WriteIndented=true}));
                foreach(var player in people){hub.Leave(player.PartyId,player.Account!);online.TryRemove(player.Selected!.Id,out _);}
            }
            File.WriteAllText(Path.Combine(output,"level100-party-routes.json"),JsonSerializer.Serialize(new{completed=true,passed=true,runs=report},new JsonSerializerOptions{WriteIndented=true}));
        });
        test("one mine party member missing the original quest cannot charge any other member",()=>
        {
            var people=Party(4);var root=JsonNode.Parse(people[3].Selected!.StateJson)!.AsObject();root["completed_quests"]=new JsonArray(12126,12143);
            people[3].Selected=(CharRow)commit.Invoke(store,[people[3].Selected,root.ToJsonString()])!;var before=people.Select(player=>player.Selected!).ToArray();Send(people[0],16,Select(100000178,2));
            check(people.All(player=>player.Phase=="Town")&&before.All(row=>store.FindCharacter(row.Id)!.StateJson==row.StateJson),"mine original 12185 quest gate rejects entire party before any eight-point debit");
            Send(people[0],16,Select(100000199,0));check(people.All(player=>player.Phase=="Town")&&before.All(row=>store.FindCharacter(row.Id)!.StateJson==row.StateJson),"original single-player mine challenge cannot be widened into a four-player route");
        });
        test("original ordinary SkyCastle uses its dedicated gate without losing native party synchronization",()=>
        {
            foreach(int count in new[]{2,4})
            {
                var people=Party(count);
                foreach(var player in people)
                {
                    var root=JsonNode.Parse(player.Selected!.StateJson)!.AsObject();root["completed_quests"]=new JsonArray(3161,3167);
                    player.Selected=(CharRow)commit.Invoke(store,[player.Selected,root.ToJsonString()])!;player.Town=40;player.Area=7;
                }
                Send(people[0],16,Select(10,0));check(people.All(player=>player.Phase=="DungeonSelect"&&player.DungeonId==10&&player.MapId==people[0].MapId),"original SkyCastle ordinary entry synchronizes all actual native party members");
                check(people.All(player=>CharStore.GetFatigue(player.Selected!)==155),"each SkyCastle party member spends only the original one-point admission");
                foreach(var player in people)Send(player,37,[]);
                check(people.All(player=>player.Phase=="Dungeon"&&player.SpecialPeerActorsInitialized),"each native SkyCastle participant loads its actual ordinary peer roster");Send(people[0],42,[]);
                check(people.All(player=>player.Phase=="Town"&&player.Town==40&&player.Area==7),"ordinary SkyCastle party returns to its real dedicated source gate");
            }
        });
        foreach(var player in all)online.TryRemove(player.Selected!.Id,out _);
    }
}
