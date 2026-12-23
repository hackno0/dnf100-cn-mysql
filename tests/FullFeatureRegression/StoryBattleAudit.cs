using System.Reflection;
using FreshRoot;

internal static class StoryBattleAudit
{
    internal sealed record Observation(uint Quest,uint Dungeon,string State,int Rooms,int Kills,uint LastMap,string Detail);
    internal static bool NeedsScene(SirocoQuestChain.Layout route)=>StoryScene.For(route.Quest)!=null || route.Quest is 3146 or 3627 or 6032 ||
        StoryFullClear.Required(route.Quest)||QuestObjectsAuditLookup.Quests.Contains(route.Quest);
    internal static Observation Traverse(GameServer game,GameSession player,Func<GameSession,ushort,byte[],Task> dispatch,bool scenes=false,Action<GameSession>? afterRoom=null)
    {
        var route=player.ActiveDungeonRoute;
        if(route==null||route.Quest==0)return new(player.SirocoChainQuest,player.DungeonId,"dedicated",0,0,player.MapId,"native admission selected an operation-owned layout");
        if(!scenes&&NeedsScene(route))return new(route.Quest,route.Dungeon,"scene",0,0,player.MapId,"original passive-object, full-clear or cinematic route needs its dedicated report sequence");
        var roomMethod=typeof(GameServer).GetMethod("RoomMonstersFor",BindingFlags.Instance|BindingFlags.NonPublic)!;
        var visited=new HashSet<int>();int kills=0,rooms=0;uint goal=route.Target!=0?route.Target:route.Boss;
        var scene=StoryScene.For(route.Quest);
        if(scenes&&scene!=null)goal=scene.Map;
        var full=typeof(StoryFullClear).GetField("Paths",BindingFlags.Static|BindingFlags.NonPublic)!.GetValue(null) as Dictionary<uint,uint[]>;
        var path=full?.GetValueOrDefault(route.Quest);
        void Send(ushort op,byte[] body)=>dispatch(player,op,body).GetAwaiter().GetResult();
        bool Done()=>CharStore.GetCompletedQuests(player.Selected!).Contains(route.Quest)||CharStore.QuestRemaining(player.Selected!,route.Quest)==0;
        for(int step=0;step<128;step++)
        {
            if(player.Phase!="Dungeon")return new(route.Quest,route.Dungeon,"blocked",rooms,kills,player.MapId,"native active phase changed before next story room");
            if(visited.Add(player.Room))rooms++;
            byte[] Object(uint code){var body=new byte[70];BitConverter.GetBytes(code).CopyTo(body,0);body[4]=body[5]=255;body[37]=1;return body;}
            if(scenes)
            {
                foreach(var point in QuestObjectsAuditLookup.Placements.Where(point=>point.Dungeon==route.Dungeon&&point.Map==player.MapId&&
                    (point.Quest==route.Quest||EpicQuests.ParentOf(point.Quest)==route.Quest)))
                    for(int count=0;count<point.Count;count++)Send(39,Object(point.Code));
            }
            var actors=((ValueTuple<ushort,uint,byte,byte,byte,byte>[])roomMethod.Invoke(game,[player])!)
                .Where(actor=>actor.Item5!=1&&(!Packets.IsExtendedFriend(player.MapId,actor.Item1)||scenes&&route.Dungeon==PreyStoryTower.Dungeon&&actor.Item2==PreyStoryTower.Hidden)).ToArray();
            foreach(var actor in actors)
            {
                if(player.KilledByMap.TryGetValue(player.MapId,out var prior)&&prior.Contains(actor.Item1))continue;
                var death=new byte[scene is {Terminal:>0}||scenes&&route.Dungeon==PreyStoryTower.Dungeon?74:38];BitConverter.GetBytes((uint)actor.Item1).CopyTo(death,0);
                if(death.Length==74)death[68]=actor.Item2==scene?.Terminal||Packets.IsExtendedFriend(player.MapId,actor.Item1)?(byte)7:(byte)0;
                Send(39,death);
                if(player.KilledByMap.TryGetValue(player.MapId,out var dead)&&dead.Contains(actor.Item1))kills++;
            }
            if(scenes&&scene!=null)
            {
                if(scene.Object>0&&scene.Map==player.MapId)Send(39,Object(scene.Object));
                if(scene.Cinematic>0&&scene.CanReportCinematic(player))Send(33,[33,0,(byte)route.Quest,(byte)(route.Quest>>8),0,0]);
            }
            afterRoom?.Invoke(player);
            bool visitTowerFight=scenes&&route.Quest==6209&&!PreyStoryTower.FightFinished(player);
            if(player.MapId==goal&&!visitTowerFight)
            {
                if(player.SettlementStarted)
                {
                    Send(46,new byte[16]);
                    if(!player.SettlementPublished)return new(route.Quest,route.Dungeon,"blocked",rooms,kills,player.MapId,"native boss enabled clear but result did not persist");
                    Send(42,[]);
                    return new(route.Quest,route.Dungeon,player.Phase=="Town"?"completed":"blocked",rooms,kills,player.MapId,
                        "original goal enemy, native settlement, actual story progress and town return");
                }
                if(Done())
                {
                    Send(42,[]);
                    return new(route.Quest,route.Dungeon,player.Phase=="Town"?"objective":"blocked",rooms,kills,player.MapId,
                        "original map objective completed through native enemy reports; separate scene has no ordinary result");
                }
                return new(route.Quest,route.Dungeon,"blocked",rooms,kills,player.MapId,"all reported original goal actors did not enable objective or settlement");
            }
            uint targetMap=visitTowerFight?PreyStoryTower.Fight:path!=null && Array.IndexOf(path,player.MapId) is >=0 and var currentIndex && currentIndex<path.Length-1?path[currentIndex+1]:goal;
            var parents=new Dictionary<int,int>{{player.Room,-1}};var queue=new Queue<int>();queue.Enqueue(player.Room);
            int goalIndex=Array.FindIndex(route.Rooms,room=>room.Id==targetMap);
            while(queue.Count>0&&!parents.ContainsKey(goalIndex))
            {
                int origin=queue.Dequeue();var here=route.Rooms[origin];
                var model=new GameSession{Phase="Dungeon",DungeonId=route.Dungeon,ActiveDungeonRoute=route,SirocoChainQuest=route.Quest,Room=origin,MapId=here.Id};
                for(int candidate=0;candidate<route.Rooms.Length;candidate++)
                {
                    if(parents.ContainsKey(candidate))continue;var next=route.Rooms[candidate];
                    bool layer=here.X==next.X&&here.Y==next.Y&&SirocoQuestChain.NextLayer(route,here)==next || SirocoQuestChain.SameMapWarp(route,here,next);
                    bool adjacent=!next.Layer&&Math.Abs(here.X-next.X)+Math.Abs(here.Y-next.Y)==1;
                    bool warp=(route.Quest,here.Id,next.Id) is (3934,312075,312078) or (5934,292104867,292104869) or (5955,292105399,292105395) or (5955,292105395,292105399);
                    if((layer||adjacent||warp)&&StoryRouteDoors.CanMove(model,route,next)){parents[candidate]=origin;queue.Enqueue(candidate);}
                }
            }
            if(goalIndex<0||!parents.ContainsKey(goalIndex))return new(route.Quest,route.Dungeon,"blocked",rooms,kills,player.MapId,"original door/layer graph has no path to its declared native goal");
            int target=goalIndex;while(parents[target]!=player.Room)target=parents[target];var destination=route.Rooms[target];var current=route.Rooms[player.Room];
            var move=new byte[64];move[0]=destination.X;move[1]=destination.Y;if(current.X==destination.X&&current.Y==destination.Y)move[10]=1;
            uint old=player.MapId;int oldRoom=player.Room;Send(45,move);
            if(player.MapId==old&&player.Room==oldRoom)return new(route.Quest,route.Dungeon,"blocked",rooms,kills,player.MapId,"actual native movement rejected the original planned door/layer");
            Send(37,[]);
        }
        return new(route.Quest,route.Dungeon,"blocked",rooms,kills,player.MapId,"bounded original room traversal exceeded 128 native moves");
    }
}

internal static class QuestObjectsAuditLookup
{
    internal sealed record Point(uint Dungeon,uint Map,uint Code,uint Quest,int Count,bool Collection);
    internal static readonly Point[] Placements=Load();
    private static Point[] Load()
    {
        var dictionary=(System.Collections.IDictionary)typeof(QuestObjects).GetField("Rooms",BindingFlags.Static|BindingFlags.NonPublic)!.GetValue(null)!;
        var result=new List<Point>();
        foreach(System.Collections.DictionaryEntry entry in dictionary)
        {
            var key=((uint,uint,uint))entry.Key;var value=entry.Value!;var type=value.GetType();
            result.Add(new(key.Item1,key.Item2,key.Item3,(uint)type.GetProperty("Quest")!.GetValue(value)!,(int)type.GetProperty("Count")!.GetValue(value)!,(bool)type.GetProperty("Collection")!.GetValue(value)!));
        }
        return result.ToArray();
    }
    internal static readonly HashSet<uint> Quests=Build();
    private static HashSet<uint> Build()
    {
        var field=typeof(QuestObjects).GetField("Rooms",BindingFlags.Static|BindingFlags.NonPublic);
        if(field?.GetValue(null) is not System.Collections.IDictionary rows)return [];
        var result=new HashSet<uint>();
        foreach(var placement in rows.Values)
        {
            if(placement==null)continue;var property=placement.GetType().GetProperty("Quest");
            if(property?.GetValue(placement) is uint quest)result.Add(quest);
        }
        return result;
    }
}
