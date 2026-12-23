#nullable enable
using System;

namespace FreshRoot;

// FIX-0013。本版 4999 / 5001 首房共用 109037851。它只在 217=1 时开右门。
// 一人沿用引导的支援顺序，仍须本人通关对应的普通地图。引导图不增加普通观测塔的虚弱。
public sealed partial class PreyRun
{
    internal bool SoloPrey => Admission is {Members.Length:1} && (Path switch {
        Route.Raid => Admission is {Paid:EntryCostItem,Paths:RaidPath.PreyRaid},
        Route.Guide => Admission is {Paid:EntryCostItemGuide,Paths:RaidPath.PreyGuide},
        _ => false
    });

    private bool SoloSkyVisit(uint id) => SoloPrey && Phase==2 && PathFor(id)==Path && IsPhase2(id);
    private bool _towerReady, _fieldReady, _skyFighting;
    private DateTimeOffset _nextGarden, _nextNest, _towerEnd, _fieldEnd;
    private uint _isysHp=10000, _inRoomHp=10000, _pattern, _intro;
    private bool _savedAfterTower;

    private bool CanVisitSky(uint id, DateTimeOffset now)
    {
        if (Cleared.Contains(id)) return id switch {
            4999 => !_towerReady && _towerEnd==default,
            5001 => !_fieldReady && _fieldEnd==default,
            5002 => _nextGarden!=default && now>=_nextGarden,
            _ => false
        };
        return id switch {
            5003 => now>=_nextNest,
            291100397 => Cleared.Contains(291100394),
            _ => true
        };
    }

    private void StoreSkySupport(uint id, DateTimeOffset now)
    {
        switch (id)
        {
            case 4999: _towerReady=true; break;
            case 5001:
            case 291100395: _fieldReady=true; break;
            case 5002: _nextGarden=now.AddSeconds(330); break;
        }
    }

    // 退出巢穴后，未启动的支援仍可使用，已经启动的普通支援需重新打。
    // 引导的激战地在本版只能通关一次，保留该轮的支援资格。
    private void FinishNestVisit(bool cleared)
    {
        if (cleared) _isysHp=0;
        _inRoomHp=_isysHp;
        _skyFighting=false;
        _savedAfterTower=false;
        _pattern=0;
        _fieldEnd=_towerEnd=default;
        if (Path==Route.Guide) _fieldReady=Cleared.Contains(291100395);
    }

    private static bool SkyRoom(uint id,uint map) =>
        (id,map) is (5003,306001666) or (291100397,292106342);

    internal bool IsysReport(uint id,uint map,uint character,uint key,uint value,DateTimeOffset now)
    {
        if (!SoloSkyVisit(id) || !SkyRoom(id,map) || !Inside(id,character) ||
            Admission.Members[0].Id!=character || !CanEnter(id,now) || _savedAfterTower) return false;
        switch (key)
        {
            case 215 when value<=1:
                _pattern=value;
                return true;
            case 216 when value==1:
                _intro=1;
                return true;
            // 01410DC5 按万分比上报，0 也不是击杀凭据。虚弱时间不能消耗在加载和登场。
            case 212 when value<=10000:
                _inRoomHp=value;
                if (!_skyFighting && value>0 && value<10000) {
                    _skyFighting=true;
                    if (_towerReady) {
                        _towerReady=false;
                        _towerEnd=now.AddSeconds(30);
                    }
                    if (_fieldReady) {
                        _fieldReady=false;
                        _fieldEnd=now.AddSeconds(30);
                    }
                }
                return true;
            default: return false;
        }
    }

    internal bool SaveTowerVisit(uint id,uint map,uint character,DateTimeOffset now)
    {
        if (!SoloSkyVisit(id) || !SkyRoom(id,map) || !Inside(id,character) ||
            Admission.Members[0].Id!=character || _towerEnd==default || now<_towerEnd ||
            Failed || Finished || now>=ExpiresAt) return false;
        // 原表 211 到期回写巢穴体力并撤出。仅真实领主击杀回报才可清零、结算。
        if (!_savedAfterTower) {
            _isysHp=Math.Min(_isysHp,Math.Max(1u,_inRoomHp));
            _savedAfterTower=true;
            _nextNest=now.AddSeconds(90);
        }
        return true;
    }

    internal readonly record struct SkyView(byte Tower,byte Field,byte Garden,byte Nest,
        uint Hp,uint InRoomHp,uint Pattern,uint Intro,bool RightGate,bool Weak,bool Debuff,
        DateTimeOffset Due, DateTimeOffset Retry);
    private SkyView? _sentSky;

    internal SkyView? ReadSky(uint id,uint map,uint character,DateTimeOffset now,bool force)
    {
        if (!SoloPrey || Phase!=2 || Finished || Failed || now>=ExpiresAt ||
            Admission.Members[0].Id!=character) return null;
        bool guide=Path==Route.Guide;
        bool inside=Inside(id,character);
        bool boss=inside && SkyRoom(id,map);
        bool rightGate=inside && id is 4999 or 5001;
        byte State(uint d) => CanVisitSky(d,now) ? (byte)0 : Cleared.Contains(d) ? (byte)3 : (byte)2;
        var view=new SkyView(State(guide?291100394u:4999u),State(guide?291100395u:5001u),
            State(guide?291100396u:5002u),State(guide?291100397u:5003u),
            _isysHp,_inRoomHp,_pattern,_intro,rightGate || boss,boss && now<_towerEnd,boss && now<_fieldEnd,
            boss && now<_towerEnd ? _towerEnd : default,now<_nextNest ? _nextNest : default);
        if (!force && _sentSky==view) return null;
        _sentSky=view;
        return view;
    }
}
