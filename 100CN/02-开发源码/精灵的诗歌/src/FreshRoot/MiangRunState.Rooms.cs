#nullable enable
using System;
using System.Collections.Generic;
using System.Linq;
namespace FreshRoot;

public sealed partial class MiangRunState
{
    // Duplicate map resources are different rooms. Each member also has
    // their own kill sets, ground objects and remaining compass counters.
    private readonly Dictionary<int,HashSet<uint>> _defeated=new();
    internal readonly Dictionary<uint,int> DropRoom=new();
    private int _member;
    internal byte Maze {get;private set;}

    internal static (MiangCatalog.DungeonTemplate Layout,byte Maze) LayoutFor(
        MiangCatalog.DungeonTemplate basis,int roll)
    {
        if(!MiangVariants.Grids.TryGetValue(basis.DungeonId,out var grid) || roll<89)return (basis,0);
        // [maze chance rate] 89, 5, 3, 2, 1. The shared catalog stays immutable.
        byte maze=roll switch { <94=>1, <97=>2, <99=>3, _=>4 };
        var rooms=basis.Rooms.ToArray();
        rooms[grid.Slot]=rooms[grid.Slot] with {MapId=grid.Alternatives[maze-1]};
        return (basis with {Rooms=rooms},maze);
    }

    private bool IsBoss(int index) => Template.Rooms[index].X==Template.BossX && Template.Rooms[index].Y==Template.BossY;

    internal bool Active(GameSession s) =>
        s.MiangRun==this && s.Phase=="Dungeon" && s.DungeonId==Compass.DungeonId &&
        s.DungeonDifficulty==Compass.Difficulty && s.Selected is {} row && row.Id==_member &&
        s.Account==row.AccountId && s.Room>=0 && s.Room<Template.Rooms.Length &&
        Template.Rooms[s.Room].MapId==s.MapId && _defeated.TryGetValue(s.Room,out var dead) &&
        s.KilledByMap.GetValueOrDefault(s.MapId)==dead && CharStore.MiangAdmitted(row,Admission,Compass.DungeonId);

    internal void Begin(GameSession s)
    {
        _member=s.Selected!.Id;
        EnterCell(s,0);
    }

    private void EnterCell(GameSession s,int index)
    {
        s.Room=index;
        s.MapId=(uint)Template.Rooms[index].MapId;
        s.RoomKills.Clear();
        if(!_defeated.TryGetValue(index,out var dead))_defeated[index]=dead=new();
        s.KilledByMap[s.MapId]=dead;
    }

    private bool AllKilled(int index)=>_defeated.TryGetValue(index,out var dead) &&
        RoomMonsters[index].All(m=>dead.Contains(m.Actor));

    internal bool Move(GameSession s,byte x,byte y)
    {
        if(!Active(s) || s.SettlementStarted || Cleared || !AllKilled(s.Room))return false;
        var origin=Template.Rooms[s.Room];
        int destination=RoomAt(x,y).Index;
        if(destination<0)return false;
        var target=Template.Rooms[destination];
        (int side,int opposite)=(x-origin.X,y-origin.Y) switch
        {
            (1,0)=>(1,4), (0,-1)=>(2,8), (-1,0)=>(4,1), (0,1)=>(8,2), _=>(0,0)
        };
        if((origin.Gates&side)==0 || (target.Gates&opposite)==0)return false;
        EnterCell(s,destination);
        return true;
    }

    internal bool Won(GameSession s)=>Active(s) && IsBoss(s.Room) && AllKilled(s.Room) &&
        MonsterRoles[s.Room].ContainsValue("boss");
}
