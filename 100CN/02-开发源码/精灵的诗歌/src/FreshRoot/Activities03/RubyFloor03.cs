#nullable enable
using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.CompilerServices;
using static FreshRoot.SirocoQuestChain;
using Spawn = (ushort Actor,uint Code,byte Level,byte Type,byte Object,byte Rank);

namespace FreshRoot;

// 普通 60 层可续层，伪墓只能从本次已经通关的普通层选择。
internal static partial class RubyFloor03
{
    internal const uint First=9700;
    internal const int Cost=2;
    internal const int NormalStone=10312077, BrightStone=490025972;

    internal static bool Regular(uint id) => id is >=9700 and <=9749 or >=100000630 and <=100000639;
    internal static bool Hidden(uint id) => id is >=100000640 and <=100000650;
    internal static uint Next(int cleared) => cleared>=0 && cleared<Floors.Length ? Floors[cleared].Dungeon : 0;

    private static readonly ConditionalWeakTable<Layout,Run> Bound = new();
    internal static Run? Find(GameSession s)
    {
        if (s.ActiveDungeonRoute is {} route && route.Dungeon==s.DungeonId &&
            Managed(route.Dungeon) && Bound.TryGetValue(route,out var run) &&
            s.Selected?.Id==run.Character && s.Account==run.Account) return run;
        return null;
    }

    // 每次入层只选一次迷宫、各图、领主房和箱种，重进房间、重发清关不重抽。
    internal static Run? Plan(CharRow row,int cleared,string week)
    {
        if (Next(cleared)==0) return null;
        var rule=Floors[cleared];
        byte maze=(byte)Random.Shared.Next(rule.Mazes.Length);
        var cells=Grids[rule.Mazes[maze]];
        var bossCells=cells.Where(c=>c.CanBeBoss).ToArray();
        var boss=bossCells[Random.Shared.Next(bossCells.Length)];
        var rooms=cells.Select(c=>new Room(c.Maps[Random.Shared.Next(c.Maps.Length)],c.X,c.Y,false)).ToArray();
        var end=rooms[Array.IndexOf(cells,boss)].Id;
        var layout=new Layout(0,rule.Dungeon,rooms[0].Id,end,0,rooms,maze);
        var run=new Run(row.Id,row.AccountId,week,cleared+1,layout,DrawBox(cleared+1));
        for (int i=0;i<rooms.Length;i++)
        {
            var room=rooms[i];
            var native=Placements[room.Id];
            var leaders=room.Id==end ? rule.Bosses : Array.Empty<uint>();
            if (leaders.Length!=0 && native.Length==0) return null;
            var actors=new Spawn[native.Length+leaders.Length];
            for (int j=0;j<actors.Length;j++)
            {
                bool extra=j>=native.Length;
                // 追加随机领主，复用原图中部的生成点。第 58 层三名领主分别有独立编号。
                actors[j]=(checked((ushort)(402+i*32+j)),extra?leaders[j-native.Length]:native[j],
                    135,(byte)(extra?3:0),0,255);
            }
            run.Actors.Add(room.Id,actors);
            run.Doors.Add(room.Id,cells[i].Doors);
        }
        Bound.Add(layout,run);
        return run;
    }

    // 原地图文件没有固定领主行。只为随机领主给出有效原站位，保留全体普通怪。
    internal static uint? BossAnchor(uint map,ushort actor,byte type)
    {
        if (type!=3 || actor<402 || !Placements.TryGetValue(map,out var codes) || codes.Length==0)
            return null;
        int extra=(actor-402)%32-codes.Length;
        return extra is >=0 and <3 ? (uint)((codes.Length/2+extra)%codes.Length) : null;
    }

    internal static bool ValidBox(int floor,int item)
    {
        if (!BoxRates.TryGetValue(floor,out var rates)) return item==0;
        int index=Array.IndexOf(Boxes,item);
        return index>=0 && rates[index]>0;
    }

    private static int DrawBox(int floor)
    {
        if (!BoxRates.TryGetValue(floor,out var rates)) return 0;
        int draw=Random.Shared.Next(rates.Sum());
        for (int i=0;i<rates.Length;i++) if ((draw-=rates[i])<0) return Boxes[i];
        return 0;
    }

    internal sealed class Run(int character,string account,string week,int floor,Layout layout,int box)
    {
        internal int Character { get; }=character;
        internal string Account { get; }=account;
        internal string Week { get; }=week;
        internal int Floor { get; }=floor;
        internal int Box { get; }=box;
        internal bool IsTomb => Hidden(Route.Dungeon);
        internal uint Portal { get; set; }
        internal int[] TombBoxes { get; init; }=[];
        internal bool OfferedSelector { get; set; }
        internal string Receipt { get; }=Guid.NewGuid().ToString("N");
        internal Layout Route { get; }=layout;
        internal readonly Dictionary<uint,Spawn[]> Actors=new();
        internal readonly Dictionary<uint,int> Doors=new();
        internal readonly HashSet<ushort> Rolled=new();

        internal bool InRoom(GameSession s) => !s.PlayerDead && AtFloor(s);

        // The floor's no-coin rule still permits a fallen character to return.
        internal bool AtFloor(GameSession s) =>
            Find(s)==this && s.SpecialRunKind==0 && s.Phase=="Dungeon" &&
            s.Room>=0 && s.Room<Route.Rooms.Length && Route.Rooms[s.Room].Id==s.MapId &&
            s.DungeonDifficulty==2 && s.DungeonEnteredAt!=default;

        private bool Cleared(GameSession s)
        {
            s.KilledByMap.TryGetValue(s.MapId,out var killed);
            return Actors[s.MapId].All(a=>killed?.Contains(a.Actor)==true);
        }

        internal bool Won(GameSession s) =>
            InRoom(s) && s.MapId==Route.Boss && Actors[s.MapId].Any(a=>a.Type==3) && Cleared(s);

        internal bool CanMove(GameSession s,Room next)
        {
            if (!InRoom(s) || s.SettlementStarted || s.SettlementPublished || !Cleared(s) ||
                !Doors.TryGetValue(next.Id,out int incoming)) return false;
            var at=Route.Rooms[s.Room];
            int direction=(next.X-at.X,next.Y-at.Y) switch
            {
                (1,0)=>1,(0,-1)=>2,(-1,0)=>4,(0,1)=>8,_=>0
            };
            int opposite=(direction>>2)|((direction&3)<<2);
            return (Doors[at.Id]&direction)!=0 && (incoming&opposite)!=0;
        }

        internal byte[] Map(uint id,HashSet<uint>? dead)
        {
            var room=Route.Rooms.Single(r=>r.Id==id);
            var packet=Packets.StartMap(id,523124044u,dead,0,Actors[id]);
            packet[0]=room.X;
            packet[1]=room.Y;
            return packet;
        }
    }
}
