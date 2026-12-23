#nullable enable
using System;
using System.Collections.Generic;
using System.Threading;

namespace FreshRoot;

public sealed partial class PreyRun
{
    // 本版 prey.etc 与 prey.etc.symbol。第一阶段 16 站，第二阶段三条支线共用巢穴。
    private static readonly uint[] SkyRoute=[317,320,318,320,319,320];
    private readonly object _flightGate=new();
    internal readonly SemaphoreSlim FlightDelivery=new(1,1);
    private DateTimeOffset _lastHp,_departure,_arrival,_protectedUntil,_phaseDelay;
    private int _damage,_phaseOneHp,_station;
    private bool _enhanced;
    private byte _flyingPhase;
    private FlightView? _announced;

    private int MaxHp=>_enhanced ? 15000 : 10000;
    private int CurrentHp=>Math.Max(0,MaxHp-_damage);
    private long TravelTicks
    {
        get
        {
            int normal=Phase==2 ? 10 : Path==Route.Guide ? 5 : 15;
            // 移速提高 20% 是同距离耗时除以 1.2。只在发送整数秒时舍入。
            return TimeSpan.TicksPerSecond*normal*(_enhanced ? 5 : 6)/6;
        }
    }

    internal sealed record FlightView(byte Phase,bool Failed,int Hp,int Max,int Duration,uint From,uint To,
        uint Arrival,bool Protected,int Previous,uint Delay)
    {
        internal byte[] State=>[(byte)(Failed?AntonState.Failed:AntonState.Fighting),(byte)(Phase-1)];

        internal byte[] Symbols(bool guide)
        {
            var data=new List<byte>(105){0};
            void Put(uint id,uint value)
            {
                data[0]++;
                Wire.PutU32(data,id);
                Wire.PutU32(data,value);
            }
            Put(209,(uint)Max);
            Put(201,(uint)Hp);
            Put(202,(uint)Duration);
            Put(203,From);
            Put(204,To);
            Put(205,Arrival);
            Put(206,Protected?1u:0u);
            Put(207,Hp>6000 ? 0u : Hp>2000 ? 1u : 2u);
            if (Phase==2)
            {
                Put(208,(uint)Previous);
                Put(317,guide ? 291100396u : 5002u);
                Put(318,guide ? 291100394u : 4999u);
                Put(319,guide ? 291100395u : 5001u);
                Put(320,guide ? 291100397u : 5003u);
            }
            return data.ToArray();
        }

        internal byte[] DelayTimer(DateTimeOffset now)
        {
            var data=new List<byte>(13){2};
            Wire.PutU32(data,1001);
            Wire.PutU32(data,Delay);
            Wire.PutU32(data,(uint)Math.Max(0,Delay-now.ToUnixTimeSeconds()));
            return data.ToArray();
        }
    }

    private void StartLeg(DateTimeOffset now)
    {
        _station=0;
        _flyingPhase=Phase;
        _lastHp=now;
        if (Phase==2)
        {
            _phaseOneHp=CurrentHp;
            _protectedUntil=_phaseDelay=now.AddSeconds(30);
        }
        _departure=Phase==2 ? _phaseDelay : now;
        _arrival=_departure.AddTicks(TravelTicks);
    }

    // 一场攻坚共用一个时钟。只累计走过的整秒，与人数、心跳频率和地图加载次数无关。
    private void TickFlight(DateTimeOffset now)
    {
        lock (_flightGate)
        {
            if (_flyingPhase==0 || Finished || Failed || now<_lastHp) return;
            if (now>=_arrival)
            {
                long hops=1+(now-_arrival).Ticks/TravelTicks;
                _station=(int)((_station+hops)%(Phase==1?16:SkyRoute.Length));
                _departure=_arrival.AddTicks((hops-1)*TravelTicks);
                _arrival=_departure.AddTicks(TravelTicks);
            }
            var start=_lastHp>_protectedUntil ? _lastHp : _protectedUntil;
            if (now<=start) return;
            int elapsed=(int)(now-start).TotalSeconds;
            if (elapsed<=0) return;
            _lastHp=start.AddSeconds(elapsed);
            // HP DECREASE 2/17 按阶段每秒计，防守失败另走本次实际撤退。
            DamageFlight(elapsed*(Phase==1?2:17));
        }
    }

    private void DamageFlight(int points)
    {
        _damage=Math.Min(MaxHp,_damage+points);
        if (CurrentHp==0) Failed=true;
    }

    private void FailedDefence(uint id,DateTimeOffset now)
    {
        if (id is not (4988 or 4989 or 4990 or 291100382 or 291100384 or 291100385)) return;
        lock (_flightGate)
        {
            TickFlight(now);
            if (!Finished && !Failed && _flyingPhase==1 && now>=_protectedUntil)
                DamageFlight(Path==Route.Guide?2000:1300);
        }
    }

    private void FlightOnClear(uint id,DateTimeOffset now)
    {
        lock (_flightGate)
        {
            if (_flyingPhase==0 || Failed || Finished) return;
            if (Phase!=_flyingPhase) StartLeg(now);
            if (id==5002) _protectedUntil=now.AddSeconds(360);
            if (id==291100396) _protectedUntil=ExpiresAt;
        }
    }

    internal FlightView? ReadFlight(DateTimeOffset now,bool boost,bool force,out bool stateChanged,
        out bool timerChanged)
    {
        lock (_flightGate)
        {
            timerChanged=stateChanged=false;
            if (Finished || Path is not (Route.Raid or Route.Guide) || Admission.Paid==0) return null;
            Tick(now);
            if (_flyingPhase==0)
            {
                if (Failed) return null;
                _enhanced=boost;
                StartLeg(now);
            }
            if (!Failed && boost!=_enhanced)
            {
                // 改开关不重置已扣体力，也不把当前一段重新从起点计算。
                long oldTicks=TravelTicks;
                _enhanced=boost;
                if (now>_departure)
                {
                    long progress=(now-_departure).Ticks*TravelTicks/oldTicks;
                    _departure=now.AddTicks(-progress);
                }
                _arrival=_departure.AddTicks(TravelTicks);
                if (CurrentHp==0) Failed=true;
            }
            uint Station(int n)=>Phase==1 ? (uint)(301+n%16) : SkyRoute[n%SkyRoute.Length];
            var data=new FlightView(Phase,Failed,CurrentHp,MaxHp,
                (int)Math.Ceiling(TravelTicks/(double)TimeSpan.TicksPerSecond),
                Station(_station),Station(_station+1),(uint)_arrival.ToUnixTimeSeconds(),now<_protectedUntil,
                Math.Min(MaxHp,_phaseOneHp),now<_phaseDelay?(uint)_phaseDelay.ToUnixTimeSeconds():0);
            if (!force && data==_announced) return null;
            stateChanged=force || data.Phase!=_announced?.Phase || data.Failed!=_announced?.Failed;
            timerChanged=(data.Delay>0 && force) || data.Delay!=(_announced?.Delay??0);
            _announced=data;
            return data;
        }
    }
}
