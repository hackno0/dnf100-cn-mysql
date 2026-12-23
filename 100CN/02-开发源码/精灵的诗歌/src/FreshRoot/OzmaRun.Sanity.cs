#nullable enable
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;

namespace FreshRoot;

public sealed partial class OzmaRun
{
    // 按本次攻坚入场表保存。成员包 AntonPackets.Member 的第一个 U16 是本团 UID。
    // 当前值用完整角色号索引，仅在 N2066 写入时转成团员 UID。
    private sealed class Gauge
    {
        internal int Value=SanityStart;
        internal bool Camp;
        internal DateTimeOffset Since;
        internal bool Accelerated;
        internal DateTimeOffset LastLoad;
    }
    private readonly Dictionary<int,Gauge> _gauges=new();
    private int _sanityLimit=SanityMax;
    private DateTimeOffset _healingUntil;
    private int _sanityPhase=1;
    internal readonly SemaphoreSlim SanityDelivery=new(1,1);

    internal void RegisterGauges()
    {
        lock (_gauges)
            foreach (var member in Admission.Members) _gauges.TryAdd(member.Id,new Gauge());
    }

    private bool GuideHealing => Admission.Paid==490021190;

    // ozma.etc SANITY GAGE FULL RECOVERY 在二阶段初始化时触发一次。
    private bool SyncSanityPhase(DateTimeOffset now)
    {
        if (_sanityPhase==Phase || Phase!=2) return false;
        _sanityPhase=2;
        foreach (var g in _gauges.Values)
        {
            g.Value=_sanityLimit;
            g.Since=now;
        }
        return true;
    }

    internal bool MayEnterThrone(uint dungeon,int character,DateTimeOffset now)
    {
        if (!Phase2Throne.Contains(dungeon)) return true;
        lock (_gauges)
        {
            SyncSanityPhase(now);
            return _gauges.TryGetValue(character,out var g) && g.Value>=ThroneEnterSanity;
        }
    }

    internal void LoadSanity(int character,DateTimeOffset entry,DateTimeOffset now)
    {
        lock (_gauges)
        {
            SyncSanityPhase(now);
            if (_gauges.TryGetValue(character,out var g))
            {
                g.Camp=false;
                g.LastLoad=entry;
                g.Since=now;
            }
        }
    }

    internal bool ReportSanity(int character,DateTimeOffset entry,byte value)
    {
        lock (_gauges)
        {
            if (!_gauges.TryGetValue(character,out var g) || g.Camp ||
                entry==default || entry!=g.LastLoad || value>_sanityLimit || value==g.Value) return false;
            // C1898 是已变化的余量，允许合并数次受击。营地、复活及阶段恢复由服务端处理。
            // 内心地图归零后客户端完成自我挑战回到 50，不能用普通上报任意加点。
            if (value>g.Value && !(g.Value==0 && value==50)) return false;
            g.Value=value;
            return true;
        }
    }

    internal void SanityCoin(int character,DateTimeOffset entry)
    {
        lock (_gauges)
            if (_gauges.TryGetValue(character,out var g) && !g.Camp && g.LastLoad==entry)
                g.Value=Math.Max(g.Value,50);
    }

    internal void SanitySupport(bool expand,bool heal,DateTimeOffset now)
    {
        lock (_gauges)
        {
            SyncSanityPhase(now);
            if (expand) _sanityLimit=SanityExpandMax;
            if (expand || heal)
            {
                // 普通团 300 秒。引导与小队使用原表的第二套参数。
                _healingUntil=now.AddSeconds(GuideHealing ? 1800 : 300);
                foreach (var g in _gauges.Values) if (g.Camp) g.Since=now;
            }
        }
    }

    internal void ArriveCamp(int character,bool accelerated,DateTimeOffset now)
    {
        lock (_gauges)
        {
            SyncSanityPhase(now);
            if (!_gauges.TryGetValue(character,out var g) || g.Camp) return;
            g.Value=Math.Max(10,g.Value);
            g.Camp=true;
            g.Since=now;
            g.Accelerated=accelerated;
            g.LastLoad=default;
        }
    }

    // 按实际营地停留时间累计，不由心跳次数决定。换戒、GM 暂停不追溯加速。
    internal bool RecoverInCamp(int character,DateTimeOffset now,bool accelerate,out bool used)
    {
        used=false;
        lock (_gauges)
        {
            bool changed=SyncSanityPhase(now);
            if (!_gauges.TryGetValue(character,out var g) || !g.Camp || now<g.Since) return changed;
            if (g.Accelerated!=accelerate)
            {
                g.Accelerated=accelerate;
                g.Since=now;
                return changed;
            }
            long step=TimeSpan.TicksPerSecond*5/(accelerate?2:1);
            long intervals=(now-g.Since).Ticks/step;
            if (intervals==0) return changed;
            long bonus=Math.Clamp((_healingUntil-g.Since).Ticks/step,0,intervals);
            g.Since=g.Since.AddTicks(intervals*step);
            if (g.Value>=_sanityLimit) return changed;
            int points=GuideHealing?10:5;
            g.Value=(int)Math.Min(_sanityLimit,g.Value+(intervals+bonus)*points);
            used=accelerate;
            return true;
        }
    }

    internal byte[] SanityPacket()
    {
        lock (_gauges)
        {
            var bytes=new List<byte>(4+13*_gauges.Count);
            Wire.PutU32(bytes,(uint)_gauges.Count);
            foreach (var member in Admission.Members)
            {
                Wire.PutU32(bytes,unchecked((ushort)member.Id));
                Wire.PutU32(bytes,(uint)_gauges[member.Id].Value);
                Wire.PutU32(bytes,(uint)_sanityLimit);
                // 末位布尔标志的业务意义尚未核实，不借它触发死亡或强制离场。
                bytes.Add(0);
            }
            return bytes.ToArray();
        }
    }
}
