#nullable enable
using System;

namespace FreshRoot;

public sealed partial class OzmaRun
{
    internal bool SoloThrone => Admission is {Members.Length:1,Paid:>0,Paths:
        RaidPath.OzmaNormal or RaidPath.OzmaGuide or RaidPath.OzmaSquad};
    internal bool SoloNormal => SoloThrone && Admission.Paths==RaidPath.OzmaNormal;
    internal DateTimeOffset SoloRetry { get; private set; }
    private uint _soloDungeon,_soloRoom,_savedHp=10000;
    private DateTimeOffset _entry,_recovery;
    private bool _waiting;
    internal ThroneBattle? Throne { get; private set; }
    internal uint SoloThroneHp(DateTimeOffset now)
    {
        RecoverBoss(now);
        return _savedHp;
    }

    internal static bool IsThroneRoom(uint id,uint map) => (id,map) is
        (100000610,100002924) or (100000611,100002926) or (100000612,100002928) or
        (400001555 or 400001560,400004368 or 400004370);

    private void RecoverBoss(DateTimeOffset now)
    {
        if (_recovery==default || now<_recovery || _savedHp>=10000) return;
        uint steps=(uint)((now-_recovery).Ticks/(5*TimeSpan.TicksPerSecond));
        _savedHp=Math.Min(10000u,_savedHp+100*steps);
        _recovery=_recovery.AddSeconds(5*steps);
    }

    internal void EndSoloVisit()
    {
        if (!SoloThrone) return;
        if (SoloNormal) LeaveSoloKhazan();
        var now=DateTimeOffset.UtcNow;
        if (SoloNormal && _soloDungeon is >=100000608 and <=100000612 && !Cleared.Contains(_soloDungeon)) {
            // 608..612 共用 RETRY TIME GROUP 2。仅撤退计冷却，正常通关回城不重算。
            SoloRetry=now.AddSeconds(60);
            _waiting=true;
            if (Throne is {} battle) {
                _savedHp=battle.Hp;
                _recovery=now;
            }
        }
        if (!SoloNormal || Phase2Throne.AsSpan().Contains(_soloDungeon) && Cleared.Contains(_soloDungeon)) {
            _savedHp=10000;
            _recovery=default;
        }
        _soloDungeon=_soloRoom=0;
        _entry=default;
        Throne=null;
    }

    internal bool RetryReady(DateTimeOffset now)
    {
        if (!_waiting || now<SoloRetry) return false;
        _waiting=false;
        RecoverBoss(now);
        return true;
    }

    internal void EnterSoloRoom(uint id,uint map,DateTimeOffset entry,DateTimeOffset now)
    {
        if (!SoloThrone || (_entry==entry && _soloDungeon==id && _soloRoom==map)) return;
        if (!SoloNormal && _soloDungeon==id && _soloRoom==400004368 && Throne!=null)
            _savedHp=Throne.Hp;
        _entry=entry;
        _soloDungeon=id;
        _soloRoom=map;
        Throne=null;
        if (!IsThroneRoom(id,map)) return;
        RecoverBoss(now);
        _recovery=default;
        Throne=new ThroneBattle(now,_savedHp,SoloNormal?Cleared.Contains(100000608u):map==400004370,SoloNormal);
    }

    internal bool OnThrone(uint id,uint map,DateTimeOffset entry) => _entry==entry &&
        _soloDungeon==id && _soloRoom==map && Throne!=null;

    internal sealed class ThroneBattle(DateTimeOffset now,uint initial,bool second,bool normal)
    {
        internal bool Second => second;
        internal uint Initial => initial;
        internal uint Hp => Math.Max(1u,initial-Damage);
        internal uint Damage { get; private set; }
        internal bool Deathless => normal && !second && Hp<=5000;
        internal bool ReportedLock;
        internal byte Timer { get; private set; }=21;
        internal DateTimeOffset Due { get; private set; }=now.AddSeconds(60);
        internal uint Pattern { get; private set; }
        internal uint Result { get; private set; }
        internal uint Count { get; private set; }
        internal uint Emblem { get; private set; }

        // 计时与本版 21..26 一致。单人印记只等本队，反击采用同版单人表的 5 次。
        private void End(uint result,DateTimeOffset time)
        {
            Result=result;
            Pattern=0;
            Timer=21;
            Due=time.AddSeconds(second?90:60);
        }

        internal bool Tick(DateTimeOffset time)
        {
            if (time<Due) return false;
            if (Timer!=21) {
                End(Timer switch {25=>254,26=>259,_=>0},time);
                return true;
            }
            (byte timer,uint pattern,int seconds) next=(second,Hp) switch {
                (false,>8000)=>(22,246,40),
                (false,>4000)=>(23,247,34),
                (true,>4000 and <=6000)=>(24,248,45),
                (true,>2000 and <=4000)=>(25,249,35),
                (true,>500 and <=2000)=>(26,255,30),
                _ => default
            };
            if (next.timer==0) return false;
            Timer=next.timer;
            Pattern=next.pattern;
            Due=time.AddSeconds(next.seconds);
            Result=Emblem=0;
            Count=Timer switch {25=>1,26=>5,_=>0};
            return true;
        }

        internal bool Apply(uint key,uint value,DateTimeOffset time)
        {
            // 00697382、00697727 以角色队号减一再加 234。单人只有第一队。
            if (key==234 && value<=10000) {
                Damage=Math.Min(initial,Math.Max(value,Damage));
                return true;
            }
            if (key==250 && value==1 && Timer==25 && time<Due && Count==1) {
                Count=0;
                Emblem=1;
                End(253,time);
                return true;
            }
            if (key==257 && value==1 && Timer==26 && time<Due && Count>0) {
                if (--Count==0) End(258,time);
                return true;
            }
            return false;
        }
    }
}
