#nullable enable
using System;
using System.Linq;
using System.Collections.Generic;

namespace FreshRoot;

// Blackpurgatory.etc: encounter pairs are (invader, resident), not two
// invaders. A rescue room has two alternatives at the same location.
public sealed partial class BlackCrowRun
{
    private readonly record struct Intrusion(uint Resident,uint Monster,byte Rate,bool Knight);
    private static readonly Intrusion[][] JewelCrowPairs =
    [
        [new(109012125,109012108,8,true),new(109012125,109012120,8,false),
         new(109012120,109012108,5,true),new(109012085,109012100,12,true),new(109012116,109012104,27,true)],
        [new(109012125,109012100,8,true),new(109012125,109012085,8,false),
         new(109012085,109012100,5,true),new(109012116,109012104,12,true),new(109012120,109012108,27,true)],
        [new(109012125,109012104,8,true),new(109012125,109012116,8,false),
         new(109012116,109012104,5,true),new(109012120,109012108,12,true),new(109012085,109012100,27,true)],
        [new(109012125,109012770,8,true),new(109012125,109012772,8,false),
         new(109012772,109012770,5,true),new(109012761,109012766,12,true),new(109012771,109012769,27,true)],
        [new(109012125,109012766,8,true),new(109012125,109012761,8,false),
         new(109012761,109012766,5,true),new(109012771,109012769,12,true),new(109012772,109012770,27,true)],
        [new(109012125,109012769,8,true),new(109012125,109012771,8,false),
         new(109012771,109012769,5,true),new(109012772,109012770,12,true),new(109012761,109012766,27,true)]
    ];

    internal sealed record Visit(uint Map,ushort Actor,ushort Anchor,byte Level,uint Code,bool Knight)
    {
        internal const int RemainingHpPercent=10;
        // N29 uses a combat-only copy. Leave Code unchanged for kill and reward checks.
        internal uint BattleCode => Code switch
        {
            109012085 or 109012100 or 109012104 or 109012108 or 109012116 or 109012120 or
            109012761 or 109012766 or 109012769 or 109012770 or 109012771 or 109012772 => Code+300000000u,
            _ => throw new InvalidOperationException("黑鸦之境乱入角色未登记。")
        };
    }
    private readonly Dictionary<uint,Visit?> _attempts=new();
    private readonly HashSet<uint> _defeated=new();
    private (string Account,int Leader,long Revision)? _jewelOwner;
    internal int FollowerBuffs {get;private set;}
    private bool _boostApplied;
    internal bool UsedInvasionBonus()
    {
        lock (_attempts)
            return _boostApplied && _attempts.All(p=>p.Value==null || _defeated.Contains(p.Key));
    }
    internal bool SameJewel(string account,int leader,long revision) =>
        _jewelOwner==(account,leader,revision);

    // Bind the optional probability boost once, after admission.
    // The ordinary encounter remains available with the workshop off.
    internal void BindJewel(string account,int leader,long revision)
    {
        if (EntryDungeon is Weekly or Solo && Maze<3 && _jewelOwner==null)
            _jewelOwner=(account,leader,revision);
    }

    // Roll a single mutually exclusive result per map. The buff's 200 is
    // provisionally taken as 200% of the original rate. This is not a
    // guaranteed extra encounter or a percentage point addition.
    internal Visit? PrepareVisit(uint map,bool active,HashSet<uint>? killed)
    {
        if (EntryDungeon is not (Weekly or Solo) || Maze>=3 || !Maps.Contains(map) ||
            !(IsApcRescueMap(map)||IsInvasionCandidateMap(map))) return null;
        lock(_attempts)
        {
            if (_attempts.TryGetValue(map,out var actual)) return actual;
            _attempts.Add(map,null);
            if (killed is {Count:>0} || !InTime(DateTimeOffset.UtcNow)) return null;
            bool boosted=active && _jewelOwner!=null;
            var original=Packets.BaseRoomMonsters(map);
            if (original.Length is 0 or >=254) return null;
            int next=original.Max(m=>(int)m.Item1)+1;
            if(next>=ushort.MaxValue) return null;
            var odds=JewelCrowPairs[Maze+(EntryDungeon==Solo?3:0)];
            int roll=Random.Shared.Next(10000);
            foreach(var pair in odds)
            {
                var host=original.FirstOrDefault(m=>m.Item2==pair.Resident && m.Item4==0);
                if (host.Item1==0)continue;
                _boostApplied|=boosted;
                roll-=pair.Rate*(boosted?200:100);
                if(roll>=0) continue;
                var guest=new Visit(map,(ushort)next,host.Item1,host.Item3,pair.Monster,pair.Knight);
                _attempts[map]=guest;
                return guest;
            }
            return null;
        }
    }

    internal Visit? Encounter(uint map)
    {
        lock(_attempts) return _attempts.GetValueOrDefault(map);
    }

    // true = a resolved room, including a visit with no guest.
    internal bool RecordVisitKill(uint map,ushort actor,uint code,out bool stageChanged,out int buffLevel)
    {
        stageChanged=false;
        buffLevel=0;
        lock(_attempts)
        {
            if(!_attempts.TryGetValue(map,out var guest))return false;
            if(guest==null || guest.Actor!=actor || guest.Code!=code || !_defeated.Add(map))return true;
            if(!guest.Knight)
            {
                buffLevel=++FollowerBuffs;
                return true;
            }
            if(RewardStage<3)
            {
                RewardStage++;
                InvasionTriggered=true;
                stageChanged=true;
            }
            return true;
        }
    }
}
