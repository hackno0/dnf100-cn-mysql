using System.Collections.Concurrent;
using System.Reflection;
using System.Text.Json;
using FreshRoot;

internal static class TutorialRunAuditCases
{
    internal static void Run(AppConfig cfg,CharStore store,FileLog log,string output,GameServer game,ConcurrentDictionary<int,GameSession> online,
        Action<string,Action> test,Action<bool,string> check,Func<GameSession,ushort,byte[],Task> dispatch,Func<GameSession,List<(byte Class,ushort Op,byte[] Body)>> frames)
    {
        string suffix=Guid.NewGuid().ToString("N")[..8];var results=new List<object>();
        void Send(GameSession player,ushort opcode,byte[] body)=>dispatch(player,opcode,body).GetAwaiter().GetResult();
        test("all sixteen original professions complete their native new-character tutorial and reconnect",()=>
        {
            foreach(var route in TutorialCatalog.Routes.Where(route=>!route.EventOnly).OrderBy(route=>route.Job))
            {
                string account="tutorial"+route.Job+suffix;store.CreateAccount(account,"synthetic-original-tutorial");var row=store.CreateCharacter(account,"初"+route.Job+suffix,route.Job,0,0)!;
                var player=new GameSession{Authed=true,Account=account,Roster=store.ListCharacters(account),Stream=new MemoryStream(),Phase="Roster",GamePort=10019};
                Send(player,4,[0,0]);check(player.Selected?.Id==row.Id&&player.Phase=="Town"&&!CharStore.IsTutorialFinished(player.Selected),"job "+route.Job+" selects its own actual new role before any tutorial-complete flag");
                uint weapon=route.Job==9?101010912u:CharStore.StarterWeaponForJob(route.Job);
                check(CharStore.GetEquipment(player.Selected!).Any(item=>item.EquipSlot==11&&item.ItemId==weapon),"original starter weapon belongs to the chosen profession's original CHR creation list");
                int fatigue=CharStore.GetFatigue(player.Selected!);Send(player,120,[]);
                check(player.Phase=="DungeonSelect"&&player.DungeonId==route.Dungeon,"job "+route.Job+" native ready event starts its actual original tutorial dungeon");
                var layout=TutorialCatalog.Find(route.Dungeon)!;int kills=0,rooms=0;var visited=new HashSet<uint>();
                while(++rooms<=32)
                {
                    Send(player,37,[]);visited.Add(player.MapId);
                    if(route.Dungeon==7115&&player.Room==2)
                    {
                        var potion=new byte[6];BitConverter.GetBytes(38u).CopyTo(potion,1);potion[5]=1;Send(player,143,potion);Send(player,143,potion);
                        check(CharStore.GetInventory(player.Selected!).Where(item=>item.ItemId==8474).Sum(item=>item.Count)==1,"fixed sword tutorial potion can be obtained only once");
                    }
                    var actors=Packets.BaseRoomMonsters(player.MapId).Where(actor=>actor.Item5!=1&&!Packets.IsExtendedFriend(player.MapId,actor.Item1));
                    if(route.Dungeon==7115)
                    {
                        var (start,count)=player.Room switch{0=>(402,3),1=>(405,3),2=>(408,5),3=>(416,5),_=>(0,0)};
                        actors=Enumerable.Range(start,count).Select(actor=>((ushort)actor,0u,(byte)1,(byte)0,(byte)0,(byte)255));
                    }
                    foreach(var actor in actors)
                    {
                        var death=new byte[38];BitConverter.GetBytes((uint)actor.Item1).CopyTo(death,0);Send(player,39,death);kills++;
                        check(player.KilledByMap.TryGetValue(player.MapId,out var dead)&&dead.Contains(actor.Item1),"original tutorial enemy report records the actual native actor once");
                    }
                    var current=layout.Rooms.First(room=>room.Id==player.MapId);if(current.X==layout.BossX&&current.Y==layout.BossY)break;
                    var goal=layout.Rooms.First(room=>room.X==layout.BossX&&room.Y==layout.BossY);
                    var parents=new Dictionary<uint,uint>{{player.MapId,0}};var queue=new Queue<uint>();queue.Enqueue(player.MapId);
                    while(queue.Count>0&&!parents.ContainsKey(goal.Id))
                    {
                        uint origin=queue.Dequeue();var cell=layout.Rooms.First(room=>room.Id==origin);foreach(var adjacent in layout.Rooms.Where(room=>Math.Abs(room.X-cell.X)+Math.Abs(room.Y-cell.Y)==1&&!parents.ContainsKey(room.Id)))
                        {parents[adjacent.Id]=cell.Id;queue.Enqueue(adjacent.Id);}
                    }
                    check(parents.ContainsKey(goal.Id),"original profession tutorial has a connected boss route");uint next=goal.Id;while(parents[next]!=player.MapId)next=parents[next];var target=layout.Rooms.First(room=>room.Id==next);
                    var move=new byte[64];move[0]=target.X;move[1]=target.Y;Send(player,45,move);check(player.MapId==next,"native tutorial door loads its original next room");
                }
                check(player.Op31Sent,"job "+route.Job+" actual original boss enables native tutorial completion");Send(player,46,new byte[16]);
                check(CharStore.IsTutorialFinished(player.Selected!),"job "+route.Job+" native finish saves tutorial completion");Send(player,42,[]);
                check(player.Phase=="Town"&&CharStore.GetFatigue(player.Selected!)==fatigue,"original tutorial returns to town without spending ordinary fatigue");
                var after=player.Selected!;Send(player,7,[]);player.Roster=store.ListCharacters(account);Send(player,4,[0,0]);int selectedPackets=frames(player).Count(frame=>frame.Class==1&&frame.Op==16);Send(player,120,[]);
                check(player.Phase=="Town"&&CharStore.IsTutorialFinished(player.Selected!)&&frames(player).Count(frame=>frame.Class==1&&frame.Op==16)==selectedPackets,"finished original tutorial does not auto-start again after return-selection and reconnect");
                check(CharStore.IsTutorialFinished(new CharStore(cfg,log,output).FindCharacter(after.Id)!),"tutorial completion survives a separate MySQL reader");
                results.Add(new{job=route.Job,route.Dungeon,rooms,kills,visited=visited.Order().ToArray(),level=player.Selected!.Level});online.TryRemove(row.Id,out _);
                File.WriteAllText(Path.Combine(output,"tutorial-native-runs.json"),JsonSerializer.Serialize(new{completed=false,runs=results},new JsonSerializerOptions{WriteIndented=true}));
            }
            File.WriteAllText(Path.Combine(output,"tutorial-native-runs.json"),JsonSerializer.Serialize(new{completed=true,passed=true,runs=results},new JsonSerializerOptions{WriteIndented=true}));
        });
    }
}
