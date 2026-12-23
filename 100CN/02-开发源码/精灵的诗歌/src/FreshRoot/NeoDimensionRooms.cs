#nullable enable
using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;

namespace FreshRoot;

internal static partial class NeoDimensionCN
{
    internal sealed record Entry(Guid Token,HashSet<uint> Collected,bool Cleared=false);
    internal static Cell Room(uint map) => Rooms.Single(x=>x.Map==map);
    internal static int FirstActor(uint map) => 402+Array.FindIndex(Rooms,x=>x.Map==map)*32;

    internal sealed class Run(Maze source,int stage,CharRow owner,int rating,int day)
    {
        internal Maze Source {get;}=source;
        internal int Stage {get;}=stage;
        internal int Tier {get;}=rating;
        internal int Day {get;}=day;
        internal Guid Token {get;}=Guid.NewGuid();
        internal SirocoQuestChain.Layout Layout {get;}=new(0,source.Dungeon,source.First,source.Boss,0,
            source.Maps.Select(Room).Select(r=>new SirocoQuestChain.Room(r.Map,r.X,r.Y,false)).ToArray(),source.Index);
        internal int Coins {get;set;}
        internal bool Settled {get;set;}
        private uint loaded;
        private bool bossKilled;
        internal bool Current(GameSession s) => s.Neo==this && s.Selected?.Id==owner.Id &&
            s.Selected.AccountId==owner.AccountId && s.Account==owner.AccountId &&
            s.PartyId==0 && s.SpecialRunKind==0 && s.DungeonId==Source.Dungeon && s.ActiveDungeonRoute==Layout &&
            s.DungeonEnteredAt!=default && s.Phase=="Dungeon" && SirocoQuestChain.CurrentRoom(Layout,s)!=null;
        internal void Loaded(GameSession s)
        {
            if (Current(s) && !s.SettlementStarted) loaded=s.MapId;
        }
        internal bool Ready(GameSession s) => Current(s) && !s.PlayerDead && loaded==s.MapId;
        internal int Monster(GameSession s,uint actor)
        {
            if (!Ready(s)) return 0;
            int index=(int)actor-FirstActor(loaded);
            var npcs=Room(loaded).Actors;
            return (uint)index<(uint)npcs.Length ? npcs[index] : 0;
        }
        internal void Defeat(GameSession s,uint actor)
        {
            if (loaded==Source.Boss && Monster(s,actor)<0 &&
                s.KilledByMap.TryGetValue(loaded,out var defeated) && defeated.Contains(actor)) bossKilled=true;
        }
        internal bool Won(GameSession s) => Ready(s) && bossKilled && loaded==Source.Boss;
        internal bool CanMove(GameSession s,SirocoQuestChain.Room to)
        {
            if (!Ready(s) || s.SettlementStarted || bossKilled || !GameServer.StoryRoomCleared(s,loaded)) return false;
            var here=Room(loaded);
            var next=Room(to.Id);
            var (outlet,inlet)=(next.X-here.X,next.Y-here.Y) switch
            {
                (1,0)=>(1,4),(0,-1)=>(2,8),(-1,0)=>(4,1),(0,1)=>(8,2),_=>(0,0)
            };
            return (here.Doors&outlet)!=0 && (next.Doors&inlet)!=0;
        }
        internal void MapInfo(byte[] packet) =>
            BinaryPrimitives.WriteUInt16LittleEndian(packet.AsSpan(5),checked((ushort)Stage));
    }
}

public static partial class Packets
{
    private static void LoadNeoRooms(Dictionary<uint,ExtendedRoom> rooms)
    {
        foreach (var cell in NeoDimensionCN.Rooms)
        {
            int first=NeoDimensionCN.FirstActor(cell.Map);
            int level=NeoDimensionCN.Routes.First(m=>m.Maps.Contains(cell.Map)).Level;
            var actors=cell.Actors.Select((code,i)=>new long[]{
                first+i,Math.Abs(code),level,code<0?3:0,0,255}).ToArray();
            rooms.TryAdd(cell.Map,new ExtendedRoom(cell.Map,cell.X,cell.Y,actors,
                Enumerable.Range(first,actors.Length).ToArray(),
                Indexes:Enumerable.Range(0,actors.Length).ToDictionary(i=>first+i,i=>(uint)i)));
        }
    }
}

public sealed partial class CharStore
{
    internal static AuctionEdit? PayNeo(CharRow row,DateTimeOffset now)
    {
        int fatigue=GetFatigueAt(row,now);
        if (row.Level<100 || !GmPanelRates.FreeFatigue && fatigue<1 || !GetCompletedQuests(row).Contains(8891u)) return null;
        // 原 DGN 为入场至少 1 点，仅进图时消耗 8 点。尾疲劳只扣实际剩余量。
        const int amount=8;
        var charge=ChargeFatigueInState(row.StateJson,amount,now);
        return fatigue-charge.Remaining==Math.Min(fatigue,GmPanelRates.Cost(amount)) ? new(row,row with {StateJson=charge.State}) : null;
    }
}
