#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using System.Threading.Tasks;

namespace FreshRoot;

public sealed partial class GameServer
{
    private bool SoloRaidMember(GameSession s,RaidAdmission pass) =>
        pass is {Paid:>0,Members.Length:1} && ActiveAdmission(s)==pass && CurrentPlayer(s) &&
        s.Stream!=null && s.PartyId!=0 && s.SpecialRunPartyId==s.PartyId && s.SpecialRunMembers==1 &&
        (s.SpecialRunKind switch {
            8 => IsSpecialChannel(s,109), 9 => IsSpecialChannel(s,114),
            10 => IsSpecialChannel(s,113), 12 => IsSpecialChannel(s,115), _=>false
        }) &&
        s.Selected is {} row && row.AccountId==s.Account && pass.Members[0]==(row.Id,row.AccountId);

    private bool SoloScriptRoom(GameSession s,RaidAdmission pass) =>
        SoloRaidMember(s,pass) && pass.Allows(s.DungeonId) && s.Phase=="Dungeon" &&
        !s.SettlementStarted && !s.SettlementPublished && s.DungeonEnteredAt!=default &&
        s.MapId!=0 && s.SpecialPeerReadyMap==s.MapId;

    // 38.9.12.0 02A56C90、02A51D70、02A57040。只发本图用到的状态。
    private static byte[] RaidSymbols(params (uint Key,uint Value)[] values)
    {
        var body=new List<byte>(1+8*values.Length){checked((byte)values.Length)};
        foreach(var (key,value) in values) {
            Wire.PutU32(body,key);
            Wire.PutU32(body,value);
        }
        return body.ToArray();
    }

    private static byte[] RaidStates(params (uint Dungeon,byte State)[] values)
    {
        var body=new List<byte>(6+5*values.Length){0,checked((byte)values.Length)};
        foreach(var (dungeon,state) in values) {
            Wire.PutU32(body,dungeon);
            body.Add(state);
        }
        Wire.PutU32(body,0);
        return body.ToArray();
    }

    private static byte[] RaidCountdown(byte type,uint key,DateTimeOffset end,DateTimeOffset now)
    {
        var body=new List<byte>(13){type};
        Wire.PutU32(body,key);
        Wire.PutU32(body,(uint)Math.Max(0,end.ToUnixTimeSeconds()));
        Wire.PutU32(body,(uint)Math.Max(0,end.ToUnixTimeSeconds()-now.ToUnixTimeSeconds()));
        return body.ToArray();
    }

    // 02A64AE0、0483F43E。C654 的赋值为 u32 标识、u32 值、u8 0。
    // 现代团没有找到同号成功回调，经 N570 更新。只接当前地图脚本可写的字段。
    private async Task ReceiveSoloRaidSymbolAsync(GameSession s,byte[] body)
    {
        if (body.Length!=9 || body[8]!=0 || ActiveAdmission(s) is not {} pass ||
            !SoloScriptRoom(s,pass) || s.PlayerDead)
            throw new InvalidDataException("Inactive raid script or invalid assignment");
        uint key=BitConverter.ToUInt32(body,0), value=BitConverter.ToUInt32(body,4);
        var now=DateTimeOffset.UtcNow;
        if (s.SpecialRunKind==9 && s.Prey is {} prey) {
            if (await ReturnFromIsysAsync(s,prey,now)) return;
            if (prey.IsysReport(s.DungeonId,s.MapId,(uint)s.Selected!.Id,key,value,now)) {
                await PublishSoloSkyAsync(s,prey,now,force:true,report:true);
                return;
            }
        }
        if (s.SpecialRunKind==10 && await ReceiveSiroccoSymbolAsync(s,key,value,now)) return;
        if (s.SpecialRunKind==8 && await ReceiveOzmaSymbolAsync(s,key,value,now)) return;
        throw new InvalidDataException($"Inactive boss or invalid raid symbol {key}");
    }

    private async Task SoloRaidRoomLoadedAsync(GameSession s)
    {
        if (ActiveAdmission(s) is not {} pass || !SoloScriptRoom(s,pass)) return;
        var now=DateTimeOffset.UtcNow;
        if (s.SpecialRunKind==10) await LoadSoloSiroccoAsync(s,now);
        if (s.SpecialRunKind==12) await LoadSoloFiendAsync(s,now);
    }

    private async Task PublishSoloSkyAsync(GameSession s,PreyRun run,DateTimeOffset now,bool force,bool report=false)
    {
        if (s.Prey!=run || !SoloRaidMember(s,run.Admission) ||
            run.ReadSky(s.DungeonId,s.MapId,(uint)s.Selected!.Id,now,force) is not {} sky) return;
        var symbols=RaidSymbols((210,sky.Hp),(212,sky.InRoomHp),(213,sky.Weak?1u:0u),(215,sky.Pattern),
            (216,sky.Intro),(217,sky.RightGate?1u:0u),(224,(uint)run.CourtyardsCleared),(225,sky.Debuff?1u:0u));
        await SendToSessionAsync(s,0,570,symbols,"prey-solo-sky570");
        if (!report) {
            bool guide=run.Path==PreyRun.Route.Guide;
            var states=RaidStates((guide?291100394u:4999u,sky.Tower),(guide?291100395u:5001u,sky.Field),
                (guide?291100396u:5002u,sky.Garden),(guide?291100397u:5003u,sky.Nest));
            await SendToSessionAsync(s,0,572,states,"prey-solo-sky572");
        }
        if (sky.Due!=default || !report && run.Path==PreyRun.Route.Raid)
            await SendToSessionAsync(s,0,583,RaidCountdown(2,211,sky.Due,now),"prey-solo-tower583");
    }

    private async Task<bool> ReturnFromIsysAsync(GameSession s,PreyRun run,DateTimeOffset now)
    {
        if (s.Prey!=run || !SoloScriptRoom(s,run.Admission) ||
            !run.SaveTowerVisit(s.DungeonId,s.MapId,(uint)s.Selected!.Id,now)) return false;
        // 原表 211 窗口结束。沿用撤退流程，保留攻坚和已支付的票，不生成结算。
        await ActivityFeedbackAsync(s.Stream!,s,"观测塔支援结束，天空巢穴将在 90 秒后重新开放。可再次攻打支援地下城。");
        await RetreatSpecialPartyAsync(s.Stream!,s,"prey-solo-211",[1,2,1]);
        return true;
    }
}
