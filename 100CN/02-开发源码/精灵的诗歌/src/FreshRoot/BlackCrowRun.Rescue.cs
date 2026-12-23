#nullable enable
using System;
using System.Collections.Generic;
using System.Linq;

namespace FreshRoot;

public sealed partial class BlackCrowRun
{
    // etc/semiraid/blackpurgatory/blackpurgatory.etc. The first group is
    // optional in normal and single. The second is on the fixed route.
    internal const uint Jenna=109070023;
    private static readonly uint[] SelectRoom=[100001857,100002082,100002117,100003917,100003952,100003987];
    private static readonly uint[] FixRoom=[100001863,100002088,100002123,100003035,100003051,
        100003067,100003083,100003923,100003958,100003993];
    private sealed record Helper(uint Id,int Normal,int GuideWeight,int Limit,int CooldownMs);
    private static readonly Helper[] Helpers=[
        new(109070020,10,10,2,60000),new(109070021,30,10,2,15000),new(109070022,30,10,2,15000),
        new(Jenna,0,50,2,60000),new(109070024,20,10,1,60000),new(109070025,10,10,2,60000)
    ];
    private sealed record Rescued(uint Map,Helper Ally,int Used,long Ready);
    private readonly Dictionary<uint,Helper> _roomsWithAlly=new();
    private readonly Dictionary<int,Rescued> _allies=new();
    private readonly HashSet<int> _cooldownResets=new();
    private readonly object _rescueGate=new();

    private void PrepareAllies()
    {
        if(_roomsWithAlly.Count!=0 || !IsChargedDungeon(EntryDungeon)) return;
        foreach(uint map in Maps)
        {
            bool optional=SelectRoom.Contains(map);
            if(!optional && !FixRoom.Contains(map))continue;
            if(!Packets.BaseRoomMonsters(map).Any(m=>IsRescueTrigger(m.Item2)))continue;
            if(optional)
            {
                _roomsWithAlly[map]=Helpers.Single(h=>h.Id==Jenna);
                continue;
            }
            int roll=Random.Shared.Next(100);
            foreach(var h in Helpers)
            {
                roll-=EntryDungeon is Guide or Squad?h.GuideWeight:h.Normal;
                if(roll>=0)continue;
                _roomsWithAlly[map]=h;
                break;
            }
        }
    }

    internal byte[] RescueRoomPacket()
    {
        lock(_rescueGate)
        {
            PrepareAllies();
            var b=new List<byte>();
            foreach(bool optional in new[]{true,false})
            {
                var group=_roomsWithAlly.Where(x=>SelectRoom.Contains(x.Key)==optional &&
                    !_allies.Values.Any(r=>r.Map==x.Key)).ToArray();
                Wire.PutI32(b,group.Length);
                foreach(var (id,ally) in group){Wire.PutU32(b,id);Wire.PutU32(b,ally.Id);}
            }
            return b.ToArray();
        }
    }

    private byte[] AllyTable(uint gained=0,int owner=0)
    {
        var b=new List<byte>();
        Wire.PutU32(b,gained);
        Wire.PutU16(b,checked((ushort)owner));
        Wire.PutI32(b,_allies.Count);
        foreach(var (id,r) in _allies)
        {
            Wire.PutU16(b,checked((ushort)id));
            Wire.PutU32(b,r.Ally.Id);
            Wire.PutI32(b,r.Used);
            Wire.PutI32(b,r.Ally.Limit);
        }
        return b.ToArray();
    }

    internal byte[]? RestoreAllies()
    {
        lock(_rescueGate) return _allies.Count==0?null:AllyTable();
    }

    internal byte[]? RescueClearedRoom(uint map,int[] members)
    {
        lock(_rescueGate)
        {
            if(!_roomsWithAlly.TryGetValue(map,out var helper) || !InTime(DateTimeOffset.UtcNow) ||
                _allies.Values.Any(a=>a.Map==map || a.Ally.Id==helper.Id))return null;
            // A player has one APC slot. A solo run that already has Jenna
            // skips the next NPC just as the original room initializer does.
            int owner=members.FirstOrDefault(id=>id is >0 and <65535 && !_allies.ContainsKey(id));
            if(owner==0)return null;
            _allies.Add(owner,new(map,helper,0,0));
            return AllyTable(helper.Id,owner);
        }
    }

    private static bool JennaTarget(uint code)=>code is
        109012120 or 109012116 or 109012104 or 109012108 or 109012100 or 109012093 or 109012085 or
        109012760 or 109012761 or 109012766 or 109012769 or 109012771 or 109012772 or 109012770;

    internal (uint Ally,int Used,byte[] Status)? UseAlly(int character,uint[] live)
    {
        lock(_rescueGate)
        {
            long now=Environment.TickCount64;
            if(!_allies.TryGetValue(character,out var r) || r.Used>=r.Ally.Limit || r.Ready>now ||
                !InTime(DateTimeOffset.UtcNow) || (r.Ally.Id==Jenna && !live.Any(JennaTarget)))return null;
            r=r with {Used=r.Used+1,Ready=now+r.Ally.CooldownMs};
            _allies[character]=r;
            return (r.Ally.Id,r.Used,AllyTable());
        }
    }

    internal bool ResetCooldown(int character,uint map)
    {
        // Normal/single only. All six route maps place Fosha at 10,1.
        lock(_rescueGate)
            return EntryDungeon is Weekly or Solo && map==RoomAt(10,1).MapId &&
                InTime(DateTimeOffset.UtcNow) && _cooldownResets.Add(character);
    }

    internal byte[] IntrusionFlags()
    {
        var info=new byte[5];
        if(EntryDungeon is not (Weekly or Solo) || Maze>=3)return info;
        lock(_attempts)
        {
            var rows=JewelCrowPairs[Maze+(EntryDungeon==Solo?3:0)];
            foreach(var guest in _attempts.Values)
            {
                if(guest==null)continue;
                var host=Packets.BaseRoomMonsters(guest.Map).FirstOrDefault(m=>m.Item1==guest.Anchor);
                for(int i=0;i<rows.Length;i++)
                    if(rows[i].Monster==guest.Code && rows[i].Resident==host.Item2)info[i]=1;
            }
            return info;
        }
    }
}
