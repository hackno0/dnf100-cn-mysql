#nullable enable
using System;
using System.Linq;
using System.Threading.Tasks;

namespace FreshRoot;

public sealed partial class CosmoFiendWarRun
{
    internal bool SoloPlanets => Admission is {Members.Length:1,Paid:EntryCostItem,Paths:RaidPath.FiendWarRaid};
    internal static bool PlanetMap(uint dungeon,uint map) =>
        (dungeon,map) is (291100364,292105963) or (291100339,292105960);

    // fiendwar.etc 规定黑白两侧同时进入领主房才启动四颗行星。
    // 单人分两次承担，黑侧水晶和火，白侧冰和风。每侧有自己的 600 秒和实际领主。
    internal sealed class PlanetBattle(uint dungeon,DateTimeOffset entry)
    {
        internal readonly uint Dungeon=dungeon;
        internal readonly DateTimeOffset Entry=entry;
        internal bool Black => Dungeon==291100364;
        internal uint Mode { get; private set; }=dungeon==291100364 ? 5u : 7u;
        internal uint Hp { get; private set; }=100;
        internal uint Mask => Mode switch {5=>1100,6=>100,7=>11,8=>1,_=>0};

        // 0183B3C4：5..8 依次对应四种召唤动作，9 是本体虚弱。
        // 0484D28E：星球死亡报当前模式。0183CBB8：虚弱结束报本体剩余百分比。
        internal bool Report(uint kind,uint value)
        {
            if (kind==1 && Mode is >=5 and <=8 && value==Mode) {
                Mode=Mode is 6 or 8 ? 9 : Mode+1;
                return true;
            }
            if (kind!=2 || Mode!=9 || value>100 || Hp==0) return false;
            Hp=value;
            if (Hp!=0) Mode=Black?5u:7u;
            return true;
        }
    }

    internal PlanetBattle? PlanetVisit { get; private set; }
    internal void BeginPlanetVisit(uint dungeon,DateTimeOffset entry)
    {
        if (PlanetVisit?.Dungeon!=dungeon || PlanetVisit.Entry!=entry)
            PlanetVisit=new PlanetBattle(dungeon,entry);
    }
    internal void EndPlanetVisit() => PlanetVisit=null;
}

public sealed partial class GameServer
{
    // 017F04D0 N1518，每项为两组 32 位整数。仅更新本客户端的联动视图。
    // 0183BA77 需要双方体力都为零才结束本地动作。另一侧不记击杀、不通关。
    private async Task SendPlanetsAsync(GameSession s,CosmoFiendWarRun run,bool cleared=false)
    {
        if (run.PlanetVisit is not {} visit || !SoloRaidMember(s,run.Admission)) return;
        uint other=visit.Black ? 291100339u : 291100364u;
        uint otherMode=run.Cleared.Contains(other) ? 10u : 4u;
        uint otherHp=run.Cleared.Contains(other) || !cleared && visit.Hp==0 ? 0u : 100u;
        uint mode=cleared ? 10u : visit.Mode;
        uint hp=cleared ? 0u : visit.Hp;
        var data=RaidSymbols((92,visit.Black?mode:otherMode),(93,visit.Black?otherMode:mode),
            (94,cleared?0u:visit.Mask),(95,visit.Black?hp:otherHp),(96,visit.Black?otherHp:hp));
        await SendToSessionAsync(s,0,1518,data,"fiend-solo-planet1518");
    }

    private async Task LoadSoloFiendAsync(GameSession s,DateTimeOffset now)
    {
        if (s.CosmoFiend is not {SoloPlanets:true} run || s.DungeonId is not (291100364 or 291100339) ||
            !run.Inside(s.DungeonId,(uint)s.Selected!.Id,now) || run.Cleared.Contains(s.DungeonId)) return;
        if (!CosmoFiendWarRun.PlanetMap(s.DungeonId,s.MapId)) {
            // 首房先建立符号表。进领主房后再按实际场地激活，不在加载时消耗星球。
            var initial=RaidSymbols((92,run.Cleared.Contains(291100364u)?10u:2u),
                (93,run.Cleared.Contains(291100339u)?10u:2u),(94,0),
                (95,run.Cleared.Contains(291100364u)?0u:100u),(96,run.Cleared.Contains(291100339u)?0u:100u));
            await SendToSessionAsync(s,0,1518,initial,"fiend-solo-ready1518");
            return;
        }
        run.BeginPlanetVisit(s.DungeonId,s.DungeonEnteredAt);
        await SendPlanetsAsync(s,run);
    }

    private async Task<bool> SoloPlanetReportAsync(GameSession s,byte[] body)
    {
        if (s.CosmoFiend is not {SoloPlanets:true} run) return false;
        if (!SoloScriptRoom(s,run.Admission) || s.PlayerDead || body.Length!=8 ||
            !CosmoFiendWarRun.PlanetMap(s.DungeonId,s.MapId) || run.PlanetVisit is not {} visit ||
            visit.Dungeon!=s.DungeonId || visit.Entry!=s.DungeonEnteredAt || run.Cleared.Contains(s.DungeonId) ||
            !run.Inside(s.DungeonId,(uint)s.Selected!.Id,DateTimeOffset.UtcNow)) return true;
        uint kind=BitConverter.ToUInt32(body,0), value=BitConverter.ToUInt32(body,4);
        // 017F4647 的 0 来自 C72 撤退，不得当作星球死亡或领主击杀。
        if (kind!=0 && visit.Report(kind,value)) await SendPlanetsAsync(s,run);
        return true;
    }

    // 拦在记录死亡前，防止同步条件没满足时先把本房唯一的领主标记为死亡。
    private bool WaitForSoloBossScript(GameSession s,byte[] body)
    {
        if (body.Length<4 || ActiveAdmission(s) is not {Members.Length:1} pass || !SoloRaidMember(s,pass))
            return false;
        bool wait=s.SpecialRunKind switch {
            12 when s.CosmoFiend is {SoloPlanets:true} war && CosmoFiendWarRun.PlanetMap(s.DungeonId,s.MapId) =>
                war.PlanetVisit is not {Mode:9,Hp:0} visit || visit.Entry!=s.DungeonEnteredAt || visit.Dungeon!=s.DungeonId,
            10 when s.Sirocco is {} mirrors => mirrors.WaitForGate(s.DungeonId,s.MapId,s.DungeonEnteredAt),
            _ => false
        };
        if (!wait) return false;
        uint actor=BitConverter.ToUInt32(body,0);
        return Packets.BaseRoomMonsters(s.MapId).Any(m=>m.Item1==actor && m.Item4==3);
    }
}
