#nullable enable
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;

namespace FreshRoot;

public sealed partial class GameServer
{
    // 王座真假球和友军格兰蒂斯不参与击杀计数。其余房间继续按完整敌人列表核验。
    private static bool IsOzmaMechanismRoom(GameSession s) =>
        s.Ozma is {SoloThrone:true} && (s.DungeonId,s.MapId) is
        (100000608,100002935) or (100000610,100002924) or (100000611,100002926) or
        (100000612,100002928) or (400001555 or 400001560,400004370);

    private static bool OzmaMechanismDefeated(GameSession s,HashSet<uint> killed)
    {
        uint code=s.DungeonId==100000608 ? 109012564u : 109010898u;
        if (code==109010898 && s.Ozma?.Throne is not {Deathless:false}) return false;
        var room=Packets.BaseRoomMonsters(s.MapId);
        return room.Any(m=>m.Item4==3 && m.Item2==code && killed.Contains(m.Item1)) &&
            room.All(m=>m.Item2 is >=107002249 and <=107002254 or 109012896 || killed.Contains(m.Item1));
    }

    private async Task<bool> BlockDeathlessOzmaAsync(GameSession s,byte[] body)
    {
        if (body.Length>=4 && s.Ozma is {SoloNormal:true,Phase:1} phaseOne &&
            SoloRaidMember(s,phaseOne.Admission))
            return await BlockSoloOzmaPhaseOneAsync(s,phaseOne,BitConverter.ToUInt32(body,0));
        if (body.Length<4 || !IsOzmaMechanismRoom(s) || s.DungeonId==100000608 ||
            s.Ozma is not {SoloThrone:true} run || !SoloRaidMember(s,run.Admission)) return false;
        if (run.OnThrone(s.DungeonId,s.MapId,s.DungeonEnteredAt) && run.Throne is {Deathless:false}) return false;
        uint actor=BitConverter.ToUInt32(body,0);
        if (!Packets.BaseRoomMonsters(s.MapId).Any(m=>m.Item1==actor && m.Item4==3)) return false;
        if (run.Throne is {Deathless:true})
            await ActivityFeedbackAsync(s.Stream!,s,"奥兹玛仍处于不死状态。撤退后等 60 秒，先通关艾罗雷诺，再返回王座。");
        return true;
    }

    private static byte[] SoloThroneStates(OzmaRun run,DateTimeOffset now)
    {
        byte State(uint dungeon) => run.Cleared.Contains(dungeon)?(byte)3 :
            now<run.SoloRetry ? (byte)2 :
            run.InBreak && dungeon is 100000610 or 100000609 || run.Unlocked.Contains(dungeon) ? (byte)0 : (byte)2;
        return RaidStates((100000608,State(100000608)),(100000609,State(100000609)),
            (100000610,State(100000610)),(100000611,State(100000611)),(100000612,State(100000612)));
    }

    private async Task LoadSoloOzmaAsync(GameSession s,DateTimeOffset now)
    {
        if (s.Ozma is not {SoloThrone:true,InBreak:false,Finished:false,Failed:false} run ||
            run.Remaining(now)==0 || run.Cleared.Contains(s.DungeonId)) return;
        if (run.Phase==1) {
            if (run.SoloNormal) {
                if (s.DungeonId==KhazanDungeon && s.MapId==KhazanRoom)
                    await SendToSessionAsync(s,0,570,RaidSymbols((59,0),(207,1),(210,1)),"ozma-solo-khazan-lock570");
                if (OzmaAreaDestination(s.DungeonId,s.MapId) is {} target)
                    await ActivityFeedbackAsync(s.Stream!,s,$"这里通往{target}。若已开放，可撤退回营后直接选图进入。");
                await SendToSessionAsync(s,0,570,RaidSymbols((201,(uint)run.ChaosLevel),
                    (211,run.Cleared.Contains(100000595u)?1u:0u),(212,run.Cleared.Contains(100000600u)?1u:0u),
                    (213,run.Cleared.Contains(100000606u)?1u:0u)),"ozma-solo-chaos570");
            }
            return;
        }
        if (!OzmaRun.IsPhase2(s.DungeonId)) return;
        run.EnterSoloRoom(s.DungeonId,s.MapId,s.DungeonEnteredAt,now);
        await PublishSoloThroneAsync(s,run,now,full:true);
    }

    private async Task PublishSoloThroneAsync(GameSession s,OzmaRun run,DateTimeOffset now,bool full)
    {
        if (!SoloRaidMember(s,run.Admission) || run.Finished || run.Failed) return;
        var b=run.Throne;
        bool normal=run.SoloNormal;
        bool second=b?.Second ?? (normal && run.Cleared.Contains(100000608u));
        uint yes(bool ok)=>ok?1u:0u;
        uint hp=b?.Initial??run.SoloThroneHp(now);
        uint pattern=b?.Pattern??0;
        uint result=b?.Result??0;
        var data=RaidSymbols((201,(uint)run.ChaosLevel),(216,yes(pattern==0)),
            (229,yes(b!=null)),(230,yes(b!=null)),(231,yes(b!=null && s.DungeonId==100000610)),
            (232,yes(b!=null && s.DungeonId==100000611)),(233,yes(b!=null && s.DungeonId==100000612)),
            (234,b?.Damage??0),(235,0),(236,0),(237,hp),(239,1),(240,yes(second)),
            (242,yes(b is {Deathless:true})),(246,yes(pattern==246)),(247,yes(pattern==247)),
            (248,yes(pattern==248)),(249,yes(pattern==249)),(250,b?.Emblem??0),(251,0),(252,0),
            (253,yes(result==253)),(254,yes(result==254)),(255,yes(pattern==255)),
            (256,b is {Timer:26}?b.Count:0),(258,yes(result==258)),(259,yes(result==259)),
            (300,pattern),(301,b is {Timer:25}?b.Count:0),(302,b?.Hp??hp),(303,hp),
            (304,b is {Timer:>21}?b.Timer:0u));
        await SendToSessionAsync(s,0,570,data,"ozma-solo-throne570");
        if (full && normal)
            await SendToSessionAsync(s,0,572,SoloThroneStates(run,now),"ozma-solo-throne572");
        if (full && b!=null)
            await SendToSessionAsync(s,0,583,RaidCountdown(b.Timer,100000610,b.Due,now),"ozma-solo-pattern583");
    }

    private async Task<bool> ReceiveOzmaSymbolAsync(GameSession s,uint key,uint value,DateTimeOffset now)
    {
        if (s.Ozma is not {SoloThrone:true,Finished:false,Failed:false,InBreak:false,Phase:2} run ||
            !run.OnThrone(s.DungeonId,s.MapId,s.DungeonEnteredAt) || run.Throne is not {} b ||
            run.Remaining(now)==0) return false;
        bool changed=b.Tick(now);
        byte timer=b.Timer;
        if (!b.Apply(key,value,now)) {
            if (changed) await PublishSoloThroneAsync(s,run,now,full:true);
            return false;
        }
        bool support=run.SoloNormal && !b.Second && b.Hp<=7000 && run.Unlocked.Add(100000608);
        await PublishSoloThroneAsync(s,run,now,changed || support || timer!=b.Timer);
        if (b.Deathless && !b.ReportedLock) {
            b.ReportedLock=true;
            await ActivityFeedbackAsync(s.Stream!,s,"奥兹玛进入不死状态。撤退后等 60 秒，先通关艾罗雷诺，再返回王座。");
        }
        else if (support)
            await ActivityFeedbackAsync(s.Stream!,s,"艾罗雷诺已开放。单人可撤退后转战该处，解除奥兹玛的不死状态。");
        return true;
    }

    private async Task TickSoloOzmaAsync(GameSession s,OzmaRun run,DateTimeOffset now)
    {
        if (run.SoloNormal && s.DungeonId==KhazanDungeon && s.MapId==KhazanRoom &&
            SoloScriptRoom(s,run.Admission)) {
            await RefreshKhazanJewelAsync(s.Stream!,s);
            return;
        }
        if (!SoloScriptRoom(s,run.Admission) || !run.OnThrone(s.DungeonId,s.MapId,s.DungeonEnteredAt) ||
            run.Throne is not {} battle || run.Remaining(now)==0 || !battle.Tick(now)) return;
        await PublishSoloThroneAsync(s,run,now,full:true);
    }

    private async Task UpdateSoloOzmaAsync(GameSession s,OzmaRun run,bool returning=false)
    {
        if (run.Finished || run.Failed || !run.SoloNormal || !SoloRaidMember(s,run.Admission)) return;
        var now=DateTimeOffset.UtcNow;
        if (run.Phase==1 && !run.InBreak) {
            if (now>=run.ExpiresAt || !run.Unlocked.Contains(100000598u)) return;
            byte state(uint id) => run.CanEnter(id,now)?(byte)0:
                id!=100000598 && run.Cleared.Contains(id)?(byte)3:(byte)2;
            await SendToSessionAsync(s,0,572,RaidStates((100000597,state(100000597)),(100000598,state(100000598)),
                (100000599,state(100000599)),(100000600,state(100000600)),(100000601,state(100000601))),"ozma-khazan-stage572");
            return;
        }
        if (run.InBreak) await SendToSessionAsync(s,0,574,[(byte)AntonState.Fighting,1],"ozma-solo-stage574");
        if (returning)
            await SendToSessionAsync(s,0,570,RaidSymbols((216,1),(229,0),(231,0),(232,0),(233,0),
                (234,0),(235,0),(236,0),(237,run.SoloThroneHp(now)),(240,run.Cleared.Contains(100000608u)?1u:0u),
                (242,0),(246,0),(247,0),(248,0),(249,0),(255,0),(304,0)),"ozma-solo-camp570");
        if (returning && now<run.SoloRetry)
            await ActivityFeedbackAsync(s.Stream!,s,"已撤退。王座、艾罗雷诺和阿尔米斯共用 60 秒重试时间，重返王座还需 80 点理智。");
        await SendToSessionAsync(s,0,572,SoloThroneStates(run,now),"ozma-solo-floor572");
    }
}
