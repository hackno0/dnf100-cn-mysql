#nullable enable
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;

namespace FreshRoot;

public sealed partial class SiroccoRun
{
    internal bool SoloDoors => Admission is {Paid:>0,Members.Length:1,Paths:RaidPath.SiroccoNormal or RaidPath.SiroccoHard};
    internal bool HardDoors => Admission.Paths==RaidPath.SiroccoHard;
    private uint FirstGate => HardDoors ? 100000343u : 100000231u;
    internal bool IsGate(uint id) => SoloDoors && id>=FirstGate && id<FirstGate+4;
    internal bool MatchGate(uint id,uint map) => IsGate(id) && SpecialDungeons.Find(id)?.Boss==map;
    private uint _soloMap;
    private DateTimeOffset _visit,_gateDue,_supportEnd;
    private bool _gateAnswered, _supportSpent;
    internal DateTimeOffset GateEnd => _gateDue;
    internal DawnVisit? Dawn { get; private set; }

    // siroco.etc 964、4515。梦幻之黎明入口同时激活三项支援，无法一人留在城内再去其他地图。
    // 已由本人打完的支援本次保留，未打的依照原生周期到期，进入其他房间不重置。
    internal sealed class DawnVisit(uint first,DateTimeOffset started,Func<uint,bool> cleared)
    {
        private static readonly int[] Periods=[65,55,40];
        private readonly uint[] _last=new uint[3];
        internal uint Map(int i) => first+(uint)i;
        internal bool Active(int i) => !cleared(Map(i));
        internal uint Count(int i,DateTimeOffset now) => !Active(i) ? 0 :
            (uint)Math.Max(0,Math.Floor((now-started).TotalSeconds/Periods[i]));
        internal DateTimeOffset Due(int i,DateTimeOffset now) =>
            started.AddSeconds((Count(i,now)+1)*Periods[i]);
        internal bool Changed(int i,DateTimeOffset now)
        {
            uint count=Count(i,now);
            if (_last[i]==count) return false;
            _last[i]=count;
            return true;
        }
    }

    internal void BeginSoloVisit(uint id,DateTimeOffset entry)
    {
        if (_soloMap==id && _visit==entry) return;
        EndSoloVisit();
        _soloMap=id;
        _visit=entry;
        // 普通和困难的 7/99999 均为 300 秒。单人每门单独计时，换房不重置。
        if (IsGate(id)) _gateDue=entry.AddSeconds(300);
        if (SoloDoors && id==FirstGate+7) Dawn=new DawnVisit(FirstGate+4,entry,Cleared.Contains);
    }
    internal void EndSoloVisit()
    {
        _soloMap=0;
        _visit=_supportEnd=_gateDue=default;
        Dawn=null;
        _gateAnswered=_supportSpent=false;
    }
    internal bool WaitForGate(uint id,uint map,DateTimeOffset entry) => MatchGate(id,map) &&
        (!_gateAnswered || _soloMap!=id || _visit!=entry);

    internal bool GateReport(uint id,uint map,DateTimeOffset entry,uint key,uint value,DateTimeOffset now,
        out bool reset)
    {
        reset=false;
        if (!MatchGate(id,map) || _soloMap!=id || _visit!=entry || !CanEnter(id,now) ||
            key!=203+id-FirstGate || value!=1) return false;
        if (_gateAnswered && now<_gateDue) return true;
        // 每个门将自己的 proc.act 在 HP<=1 发 203..206，只有当前门可上报。
        // 本人按 1、2、3、4 依次击败，顺序错则用原生 202 复原当前门。
        for (uint prior=FirstGate;prior<id;prior++)
            if (!Cleared.Contains(prior)) reset=true;
        if (now>=_gateDue) reset=true;
        _gateAnswered=!reset;
        return true;
    }

    internal (uint Key,uint Value)[] GateSymbols(bool reset=false)
    {
        // etc_1.act、etc_2.act 要求四个标记都为 1 才能退出等待。
        // 只解除本次已打至 1 HP 的门将，先前或后续地图仍由各自的击杀记录推进。
        uint met=_gateAnswered?1u:0u;
        return [(201,0),(232,1),(233,2),(234,3),(235,4),
            (203,met),(204,met),(205,met),(206,met),(202,reset?1u:0u)];
    }

    internal (uint Dungeon,byte State)[] SoloFloorStates()
    {
        var states=new List<(uint,byte)>();
        uint from=Phase==1 && !InBreak ? FirstGate : HardDoors ? 100000359u : 100000261u;
        uint to=Phase==1 && !InBreak ? FirstGate+15 : from+13;
        void Add(uint dungeon) {
            if (Admission.Allows(dungeon))
                states.Add((dungeon,Cleared.Contains(dungeon)?(byte)3:FloorOpen(dungeon)?(byte)0:(byte)2));
        }
        for (uint id=from;id<=to;id++) Add(id);
        if (HardDoors && Phase==1 && !InBreak) Add(100000374);
        return states.ToArray();
    }

    internal (uint Key,uint Value)[] MirrorSymbols(uint id,uint room,DateTimeOffset now)
    {
        bool boss=SpecialDungeons.Find(id)?.Boss==room;
        uint yes(bool b)=>b?1u:0u;
        if (Phase==1) {
            uint floor=id<FirstGate+8 ? 1u : id<FirstGate+12 ? 2u : 3u;
            return [(201,floor),(202,0),(203,0),(204,0),(205,0),(206,0),
                (211,yes(Dawn!=null)),(212,Dawn?.Count(0,now)??0),
                (213,Dawn?.Count(1,now)??0),(214,Dawn?.Count(2,now)??0),
                (217,yes(Cleared.Contains(FirstGate+12))),(218,yes(Cleared.Contains(FirstGate+(HardDoors?12u:13u))))];
        }
        uint first=HardDoors ? 100000359u : 100000261u;
        uint offset=id-first;
        bool one=offset==6 && Cleared.Contains(first+4);
        bool two=offset==7 && Cleared.Contains(first+5);
        bool lined=Cleared.Contains(first+11);
        bool final=offset is >=8 and <=10;
        bool loxy=final && lined && Cleared.Contains(first+13);
        if (boss && !_supportSpent && _supportEnd==default && (one || two || loxy))
            _supportEnd=now.AddSeconds(loxy ? (HardDoors?30:34) : 60);
        bool active=boss && now<_supportEnd;
        // 三个真棺分属三种本版形态，不能全用 0 号。支援的倒计时从本人进入对应首领房开始。
        return [(201,offset<4 ? 4u : offset<8 ? 5u : 6u),(219,yes(one && active)),(220,yes(two && active)),
            (221,0),(222,1),(223,2),(225,yes(loxy && active)),(226,10000),(230,yes(lined)),
            (236,yes(final)),(237,yes(offset==8)),(238,yes(offset==9)),(239,yes(offset==10)),
            (240,yes(offset==8 && boss)),(241,yes(offset==9 && boss)),(242,yes(offset==10 && boss))];
    }

    internal bool MirrorSupportEnded(DateTimeOffset now)
    {
        if (_supportEnd==default || now<_supportEnd) return false;
        _supportEnd=default;
        _supportSpent=true;
        return true;
    }
}

public sealed partial class GameServer
{
    private async Task PublishDawnAsync(GameSession s,SiroccoRun run,DateTimeOffset now,bool loading)
    {
        if (run.Dawn is not {} dawn) return;
        for (int i=0;i<3;i++) {
            if (!dawn.Active(i)) continue;
            bool changed=dawn.Changed(i,now);
            if (!loading && !changed) continue;
            if (!loading) await SendToSessionAsync(s,0,570,
                RaidSymbols((212u+(uint)i,dawn.Count(i,now))),"sirocco-dawn570");
            await SendToSessionAsync(s,0,583,RaidCountdown(1,dawn.Map(i),dawn.Due(i,now),now),"sirocco-dawn583");
        }
    }

    private async Task StopSiroccoSignalsAsync(GameSession s,SiroccoRun run,DateTimeOffset now)
    {
        if (!run.SoloDoors || !SoloRaidMember(s,run.Admission)) return;
        if (run.IsGate(s.DungeonId)) {
            await SendToSessionAsync(s,0,570,RaidSymbols((202,0),(203,0),(204,0),(205,0),(206,0)),"sirocco-gate-clear570");
            await SendToSessionAsync(s,0,583,RaidCountdown(7,99999,default,now),"sirocco-gate-stop583");
        }
        if (run.Dawn is {} dawn) {
            await SendToSessionAsync(s,0,570,RaidSymbols((211,0),(212,0),(213,0),(214,0)),"sirocco-dawn-clear570");
            for (int i=0;i<3;i++) if (dawn.Active(i))
                await SendToSessionAsync(s,0,583,RaidCountdown(1,dawn.Map(i),default,now),"sirocco-dawn-stop583");
        }
    }

    private async Task LoadSoloSiroccoAsync(GameSession s,DateTimeOffset now)
    {
        if (s.Sirocco is not {SoloDoors:true} run || !run.CanEnter(s.DungeonId,now)) return;
        run.BeginSoloVisit(s.DungeonId,s.DungeonEnteredAt);
        bool gate=run.IsGate(s.DungeonId);
        var fields=gate?run.GateSymbols():run.MirrorSymbols(s.DungeonId,s.MapId,now);
        await SendToSessionAsync(s,0,570,RaidSymbols(fields),"sirocco-solo570");
        await SendToSessionAsync(s,0,572,RaidStates(run.SoloFloorStates()),"sirocco-solo572");
        if (gate) await SendToSessionAsync(s,0,583,RaidCountdown(7,99999,run.GateEnd,now),"sirocco-gate583");
        else await PublishDawnAsync(s,run,now,true);
    }

    private async Task<bool> ReceiveSiroccoSymbolAsync(GameSession s,uint key,uint value,DateTimeOffset now)
    {
        if (s.Sirocco is not {SoloDoors:true} run ||
            !run.GateReport(s.DungeonId,s.MapId,s.DungeonEnteredAt,key,value,now,out bool reset)) return false;
        await SendToSessionAsync(s,0,570,RaidSymbols(run.GateSymbols(reset)),"sirocco-gate-release570");
        if (reset) {
            await ActivityFeedbackAsync(s.Stream!,s,now>=run.GateEnd ? "本门 300 秒已到，请撤退重试。" :
                "请按门将出现的灵魂数量，从一到四依次攻破四扇门。");
        }
        return true;
    }

    private async Task UpdateSiroccoDoorsAsync(GameSession s,SiroccoRun run,DateTimeOffset now)
    {
        if (!run.SoloDoors || run.Finished || !SoloRaidMember(s,run.Admission)) return;
        await StopSiroccoSignalsAsync(s,run,now);
        if (run.InBreak) await SendToSessionAsync(s,0,574,[(byte)AntonState.Fighting,1],"sirocco-stage574");
        await SendToSessionAsync(s,0,572,RaidStates(run.SoloFloorStates()),"sirocco-solo-clear572");
    }

    private async Task CheckSiroccoSupportAsync(GameSession s,DateTimeOffset now)
    {
        if (s.Sirocco is not {SoloDoors:true,Finished:false,Failed:false} run ||
            !SoloScriptRoom(s,run.Admission)) return;
        if (run.IsGate(s.DungeonId) && run.GateEnd!=default && now>=run.GateEnd) {
            await ActivityFeedbackAsync(s.Stream!,s,"本门 300 秒已到，已撤退。其他已攻破的门不重置。");
            await RetreatSpecialPartyAsync(s.Stream!,s,"sirocco-solo-gate",[1,2,1]);
            return;
        }
        await PublishDawnAsync(s,run,now,false);
        if (!run.MirrorSupportEnded(now)) return;
        await SendToSessionAsync(s,0,570,RaidSymbols((219,0),(220,0),(225,0)),"sirocco-support-end570");
    }
}
