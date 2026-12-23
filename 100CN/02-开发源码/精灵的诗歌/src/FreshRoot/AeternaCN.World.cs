#nullable enable
using System;
using System.Collections.Generic;
using System.Linq;

namespace FreshRoot;

internal static partial class AeternaCN
{
    internal sealed record MonsterGroup(int Id,int Experience,uint Dungeon,int RequiredLevel,
        int Cost,uint Target,uint[] Actors);
    internal sealed record Point(int Id,int X,int Y,int Type,int Motion);
    internal sealed record Spawn(int Id,int Type,int Limit,int Initial,int MinPeriod,int MaxPeriod,
        int Duration,int Minute,int Npc,int[] Groups)
    {
        internal int Delay() => Random.Shared.Next(MinPeriod,MaxPeriod+1)*1000;
    }
    internal sealed record Zone(uint Field, uint[] Neighbors, Point[] Points, Spawn[] Spawns);
    internal sealed record Cell(uint Map,byte X,byte Y,int Doors);
    internal sealed record Maze(byte Index,uint Start,uint Final,Cell[] Cells)
    {
        internal SirocoQuestChain.Layout Layout(Arena arena) =>
            new(0,arena.Id,Start,Final,0,
                Cells.Select(c=>new SirocoQuestChain.Room(c.Map,c.X,c.Y,false)).ToArray(),Index);

        internal bool Connects(uint current,uint target)
        {
            var a=Array.Find(Cells,c=>c.Map==current);
            var b=Array.Find(Cells,c=>c.Map==target);
            if(a==null || b==null) return false;
            return (b.X-a.X,b.Y-a.Y) switch
            {
                (1,0)  => (a.Doors&1)!=0 && (b.Doors&4)!=0,
                (0,-1) => (a.Doors&2)!=0 && (b.Doors&8)!=0,
                (-1,0) => (a.Doors&4)!=0 && (b.Doors&1)!=0,
                (0,1)  => (a.Doors&8)!=0 && (b.Doors&2)!=0,
                _ => false
            };
        }
    }
    internal sealed record Arena(string Name,uint Id,uint Area,byte Difficulty,int Fatigue,
        int Seconds,Maze[] Routes);

    internal sealed record Encounter(Point Point,Spawn Origin,MonsterGroup Group,Arena Arena,int Started);
    internal sealed class Field
    {
        private readonly uint _area;
        private readonly Zone _zone;
        private readonly Dictionary<int,long> _due=new();
        private readonly Dictionary<int,Encounter> _live=new();
        internal int Revision { get; private set; }
        internal Field(uint area,long openedAt)
        {
            _area=area;
            _zone=Regions[area];
            foreach(var spawn in _zone.Spawns)
            {
                if(spawn.Groups.Length==0) continue; // Himan is not a monster.
                if(spawn.Duration!=0 && !AeternaHours.AlwaysAvailable(spawn)) continue;
                _due[spawn.Id]=openedAt+(spawn.Initial>0 || spawn.Duration>0 ? 0 : spawn.Delay());
            }
        }

        internal void Refresh(long now)
        {
            foreach(var spawn in _zone.Spawns)
            {
                if(!_due.TryGetValue(spawn.Id,out long next) || now<next) continue;
                int used=_live.Values.Count(v=>v.Origin.Id==spawn.Id);
                while(used<spawn.Limit && next<=now)
                {
                    var available=_zone.Points.Where(p=>p.Type==spawn.Type && !_live.ContainsKey(p.Id)).ToArray();
                    if(available.Length==0) break;
                    var point=available[Random.Shared.Next(available.Length)];
                    int choice=spawn.Groups[Random.Shared.Next(spawn.Groups.Length)];
                    if(!Groups.TryGetValue(choice,out var group) ||
                       !Arenas.TryGetValue(group.Dungeon!=0?group.Dungeon:_zone.Field,out var arena) ||
                       arena.Area!=_area) break;
                    _live.Add(point.Id,new(point,spawn,group,arena,
                        checked((int)DateTimeOffset.UtcNow.ToUnixTimeSeconds())));
                    ++used;
                    ++Revision;
                    next+=spawn.Delay();
                }
                // Reaching the cap cannot accumulate a backlog of immediate respawns.
                _due[spawn.Id]=used==spawn.Limit || next<=now ? long.MaxValue : next;
            }
        }

        internal Encounter? Pick(int point) => _live.GetValueOrDefault(point);

        // Called only once the point and its ticket have been accepted together.
        internal void Consume(Encounter picked,long now)
        {
            if(!ReferenceEquals(Pick(picked.Point.Id),picked)) return;
            _live.Remove(picked.Point.Id);
            ++Revision;
            var rule=picked.Origin;
            _due[rule.Id]=Math.Min(_due[rule.Id],now+rule.Delay());
        }

        private int DialogueNpc(Point point)
        {
            // In this version the five NPC positions refer to group 2 of their own area.
            // Never create an Encounter for them. N2013 state 2 reads an NPC id at +12.
            int npc=(_area,point.Id) switch
            {
                (4,22)=>400001203, (11,19)=>400001204, (18,23)=>400001205,
                (33,22)=>400001206, (41,23)=>400001207, _=>0
            };
            return npc!=0 && _zone.Spawns.Any(g=>g.Id==2 && g.Type==point.Type && g.Npc==npc &&
                AeternaHours.HimanAvailable(g)) ? npc : 0;
        }

        internal byte[] Snapshot()
        {
            // Explicit status 0 clears a previously announced point. Empty lists do not.
            var list=new byte[8+41*_zone.Points.Length];
            BitConverter.GetBytes(_area).CopyTo(list,0);
            BitConverter.GetBytes(_zone.Points.Length).CopyTo(list,4);
            int pos=8;
            foreach(var point in _zone.Points)
            {
                var current=Pick(point.Id);
                int npc=current==null ? DialogueNpc(point) : 0;
                BitConverter.GetBytes(point.Id).CopyTo(list,pos);
                BitConverter.GetBytes(-1).CopyTo(list,pos+4);
                BitConverter.GetBytes(current!=null ? 1 : npc!=0 ? 2 : 0).CopyTo(list,pos+8);
                BitConverter.GetBytes(current?.Group.Id ?? (npc!=0 ? npc : -1)).CopyTo(list,pos+12);
                // +17 is the origin of this monster's motion, not the refresh time.
                // Unpaused: leave the frozen time and paused duration at +21/+25 zero.
                if(current!=null && point.Motion>=0)
                    BitConverter.GetBytes(current.Started).CopyTo(list,pos+17);
                BitConverter.GetBytes(current==null && npc==0 ? -1 : point.Motion).CopyTo(list,pos+29);
                pos+=41;
            }
            return list;
        }

        internal byte[]? HardNotice()
        {
            var hard=_zone.Spawns.FirstOrDefault(AeternaHours.AlwaysAvailable);
            if(hard==null) return null;
            var active=_live.Values.FirstOrDefault(e=>e.Origin.Id==hard.Id);
            var data=new byte[16];
            BitConverter.GetBytes(_area).CopyTo(data,0);
            BitConverter.GetBytes(active?.Point.Id ?? -1).CopyTo(data,4);
            BitConverter.GetBytes(active?.Group.Id ?? -1).CopyTo(data,8);
            if(active!=null) BitConverter.GetBytes(AeternaHours.DisplayUntil(hard,
                DateTimeOffset.UtcNow.ToUnixTimeSeconds())).CopyTo(data,12);
            return data;
        }
    }
}
