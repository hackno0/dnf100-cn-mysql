#nullable enable
using System;
using System.Collections.Generic;
using System.Linq;

namespace FreshRoot;

internal static partial class AbaddonCN
{
    internal sealed record Cell(uint Map,byte X,byte Y,int Links,int Limit,int[] Monsters);
    internal sealed record Area(uint Dungeon,uint First,uint Boss,int Level,int Fatigue,Cell[] Cells)
    {
        internal bool Deep => Dungeon>=100000159;
        internal byte Stage => (byte)(Dungeon-100000156);
        internal SirocoQuestChain.Layout Layout() => new(0,Dungeon,First,Boss,0,
            Cells.Select(c=>new SirocoQuestChain.Room(c.Map,c.X,c.Y,false)).ToArray(),0);
    }

    internal static bool Is(uint id) => id is >=100000157 and <=100000161;

    // 两个入口自己的 [difficulty another dungeon]，也接受已经展开的子图编号。
    internal static Area? Resolve(uint id,byte difficulty)
    {
        if(!Is(id)) return null;
        uint first=id<100000159 ? 100000157u : 100000159u;
        if(difficulty>(first==100000157 ? 1 : 2) ||
           (id!=first && difficulty!=0 && id!=first+difficulty)) return null;
        return Dungeons.SingleOrDefault(x=>x.Dungeon==(id==first ? first+difficulty : id));
    }

    internal sealed class Run(Area area,int character,string account,int day,byte difficulty)
    {
        internal Area Source {get;}=area;
        internal int Character {get;}=character;
        internal string Account {get;}=account;
        internal int Day {get;}=day;
        internal Guid Entry {get;}=Guid.NewGuid();
        internal SirocoQuestChain.Layout Route {get;}=area.Layout();
        private uint loaded;
        private long began,deadline;
        private bool expired;
        internal int Elapsed {get;private set;}
        internal int Depth {get;private set;}
        internal int Persisted {get;set;}
        internal bool Published {get;set;}

        internal bool Current(GameSession s) =>
            s.Abaddon==this && s.Account==Account && s.Selected?.Id==Character &&
            s.Selected.AccountId==Account && s.SpecialRunKind==0 && s.PartyId==0 &&
            s.DungeonId==Source.Dungeon && s.ActiveDungeonRoute==Route &&
            s.DungeonDifficulty==difficulty && s.Phase=="Dungeon" && s.DungeonEnteredAt!=default &&
            SirocoQuestChain.CurrentRoom(Route,s)!=null;

        // 以本房首次 C17 为起点，重复加载包不能重置计时。
        internal void Loaded(GameSession s)
        {
            if(!Current(s) || loaded==s.MapId || expired || s.SettlementStarted) return;
            var cell=Source.Cells.Single(x=>x.Map==s.MapId);
            var now=Environment.TickCount64;
            if(loaded==0) began=now;
            loaded=cell.Map;
            deadline=cell.Limit==0 || GameServer.StoryRoomCleared(s,loaded) ? 0 : now+cell.Limit;
        }

        internal bool Ready(GameSession s)
        {
            if(!Current(s) || loaded!=s.MapId || s.PlayerDead || s.SettlementStarted || expired) return false;
            if(deadline==0) return true;
            // 服务端没有逐段血量通知。只把尚未击败的怪物能触发的时间算作上界，
            // 不给重复击杀加时，房间结束后不再计时。原表允许 7000ms 通信余量。
            long allowance=Source.Cells.Single(c=>c.Map==loaded).Monsters
                .Select((code,j)=>(code,j)).Where(p=>!Defeated(s,p.j))
                .Sum(p=>HealthAllowance(Source.Dungeon,Math.Abs(p.code)));
            var now=Environment.TickCount64;
            expired=now>Math.Min(deadline+allowance,deadline+60000)+7000;
            return !expired;
        }

        private bool Defeated(GameSession s,int placement) =>
            s.KilledByMap.TryGetValue(loaded,out var killed) && killed.Contains(Actor(loaded,placement));

        internal void NoteKill(GameSession s,uint sid)
        {
            if(!Current(s) || loaded!=s.MapId || expired || deadline==0) return;
            var cell=Source.Cells.Single(c=>c.Map==loaded);
            int index=(int)sid-(int)Actor(loaded,0);
            if(index<0 || index>=cell.Monsters.Length || !Defeated(s,index)) return;
            int code=Math.Abs(cell.Monsters[index]);
            long now=Environment.TickCount64;
            deadline=Math.Min(now+60000,deadline+DefeatTime(Source.Dungeon,code)+HealthAllowance(Source.Dungeon,code));
            if(!GameServer.StoryRoomCleared(s,loaded)) return;
            deadline=0;
            if(!Source.Deep) Depth=Math.Max(Depth,(int)cell.X);
            if(loaded==Source.Boss) Elapsed=(int)Math.Clamp(now-began,1L,int.MaxValue);
        }

        internal bool CanMove(GameSession s,SirocoQuestChain.Room to)
        {
            if(!Ready(s) || !GameServer.StoryRoomCleared(s,loaded) || Elapsed!=0) return false;
            var here=Source.Cells.Single(c=>c.Map==loaded);
            var next=Source.Cells.Single(c=>c.Map==to.Id);
            if(loaded==100000273 && to.Id==100000284) return true; // 第四狱 [warp map condition]
            var (outlet,inlet)=(next.X-here.X,next.Y-here.Y) switch
            {
                (1,0)=>(1,4), (0,-1)=>(2,8), (-1,0)=>(4,1), (0,1)=>(8,2), _=>(0,0)
            };
            return (here.Links&outlet)!=0 && (next.Links&inlet)!=0;
        }

        internal bool Won(GameSession s) => Current(s) && !expired && !s.PlayerDead &&
            Elapsed>0 && loaded==Source.Boss && s.MapId==loaded && GameServer.StoryRoomCleared(s,loaded);
    }

    // 同一局中各图角色号互不重叠，原图刷怪条件另按位置序号匹配。
    internal static uint Actor(uint map,int index) => checked((uint)(402+(map-100000229)*32+index));
}

public static partial class Packets
{
    private static void LoadAbaddonRooms(Dictionary<uint,ExtendedRoom> rooms)
    {
        foreach(var area in AbaddonCN.Dungeons)
        foreach(var cell in area.Cells)
        {
            int start=(int)AbaddonCN.Actor(cell.Map,0);
            var actors=cell.Monsters.Select((code,j)=>new long[]{
                start+j,Math.Abs(code),area.Level,code<0?3:0,0,255}).ToArray();
            rooms.Add(cell.Map,new ExtendedRoom(cell.Map,cell.X,cell.Y,actors,
                Enumerable.Range(start,actors.Length).ToArray(),
                Indexes:Enumerable.Range(0,actors.Length).ToDictionary(j=>start+j,j=>(uint)j)));
        }
    }
}
