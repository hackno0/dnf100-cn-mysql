using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;

namespace FreshRoot;

public sealed partial class GameServer
{
    // 本版 C656 建队、C658 开团、C660 刷新、C1353 查成员。四团只负责各自的准入与战局。
    private async Task<bool> StartCosmoFiendWarAsync(Stream stream, GameSession s, byte[] body, ushort ackOp=667)
    {
        if (!CurrentPlayer(s) || s.Phase != "Town")
        {
            await SendAsync(stream, s, 1, ackOp, Packets.Fail(20), "cosmofiend-start-phase667");
            return true;
        }
        if (s.CosmoFiend != null)
        {
            await SendAsync(stream, s, 1, ackOp, Packets.Fail(20), "cosmofiend-start-active667");
            return true;
        }
        if (RaidAdmission.CountFor(s.Selected,12)<1 && !(GmPanelRates.FreeTickets && IsSpecialChannel(s,115))) return false;
        await _partyGate.WaitAsync();
        try
        {
            var party = s.PartyId == 0 && s.Anton == null ? new[]{s} : RaidStartMembers(s);
            bool leader = party.Length > 0 && party[0] == s;
            bool waiting = party.All(p => p.Phase == "Town");
            if (!leader || !waiting || party.Length < 1 || party.Length > CosmoFiendWarRun.MemberMax)
            {
                await SendAsync(stream, s, 1, ackOp, Packets.Fail(20), "cosmofiend-start-members667");
                return true;
            }
            var now = DateTimeOffset.UtcNow;
            var admission=PrepareClassicRaid(party,12,now);
            if (admission==null)
            {
                await SendAsync(stream,s,1,ackOp,Packets.Fail(20),"cosmofiend-start-no-common-mode");
                return true;
            }
            // Use this week's clear index for the two guide tables. A failed entry
            // does not switch layouts, and every member shares one layout per run.
            int guide=CharStore.GetDungeonCounts(s.Selected,now).CosmoFiendWeekly;
            var run=new CosmoFiendWarRun((uint)s.Selected.Id,now,guide) { Admission=admission };
            if (s.PartyId == 0) s.PartyId = _parties.Join(0, s.Account, (uint)s.Selected.Id).PartyId;
            RaidTitleProgress.Begin(run, s, party);
            for (int i = 0; i < party.Length; i++)
            {
                party[i].CosmoFiend = run;
                party[i].CosmoFiendRewards = Array.Empty<(uint, uint)>();
                party[i].SpecialRunKind = CosmoFiendWarRun.Kind;
                party[i].SpecialRunPartyId = party[i].PartyId;
                party[i].SpecialRunInitialMembers = party[i].SpecialRunMembers = _parties.Members(party[i].PartyId).Count;
                party[i].SpecialPartyMode = 0;
            }
            _log.Write($"DIAG cosmofiend-start-accepted party={s.PartyId} raid={run.Id} members={party.Length} expires={run.ExpiresAt:o}");
            await PublishUnpaidRaidStartAsync(s,party,admission,ackOp,async p=>{
                long left=RaidAdmission.CountFor(p.Selected,12);
                await SendAsync(p.Stream, p, 0, 585, CosmoFiendWarRun.CostPacket((ushort)p.Selected.Id, true, left), "cosmofiend-start-cost599");
                await SendAsync(p.Stream, p, 0, 581, Array.Empty<byte>(), "cosmofiend-start-prepare595");
                await SendAsync(p.Stream, p, 0, 583, run.TimerPacket(now), "cosmofiend-start-timer597");
                await SendDungeonCountsAsync(p.Stream, p);
            });
            return true;
        }
        finally
        {
            _partyGate.Release();
        }
    }

    private static (uint MapId,int Index) SpecialRoomAt(GameSession s,byte x,byte y) =>
        s.SpecialRunKind==12 && s.CosmoFiend is {} run ? run.RoomAt(s.DungeonId,x,y)
        : s.SpecialRunKind==11 && s.BlackCrow is {} crow ? crow.RoomAt(x,y)
        : Packets.RoomAt(s.DungeonId,x,y);

    private bool InFiendWar(GameSession s) => s.SpecialRunKind==12 && CurrentPlayer(s) &&
        s.Phase=="Dungeon" && !s.SettlementStarted && s.CosmoFiend is {} run &&
        run.Inside(s.DungeonId,(uint)s.Selected.Id,DateTimeOffset.UtcNow) &&
        run.Layout(s.DungeonId)?.Rooms.Any(r=>r.Id==s.MapId)==true;

    private bool CanMoveFiendWar(GameSession s,byte x,byte y)
    {
        if (!InFiendWar(s) || !RoomClearedFor(s)) return false;
        var layout=s.CosmoFiend.Layout(s.DungeonId);
        var here=layout.Rooms.First(r=>r.Id==s.MapId);
        return Math.Abs(here.X-x)+Math.Abs(here.Y-y)==1 && layout.Rooms.Any(r=>r.X==x&&r.Y==y);
    }
    private static bool FiendWarBossDefeated(GameSession s)
    {
        if (s.CosmoFiend?.Layout(s.DungeonId)?.Boss!=s.MapId ||
            !s.KilledByMap.TryGetValue(s.MapId,out var kills)) return false;
        var foes=Packets.BaseRoomMonsters(s.MapId);
        return foes.Any(m=>m.Item4==3) && foes.All(m=>kills.Contains(m.Item1));
    }
    private async Task MarkCosmoFiendClearAsync(GameSession s)
    {
        if (s.SpecialRunKind != CosmoFiendWarRun.Kind || s.CosmoFiend == null || !CosmoFiendWarRun.IsCosmoFiendDungeon(s.DungeonId)) return;
        var now = DateTimeOffset.UtcNow;
        var run = s.CosmoFiend;
        if (!CurrentPlayer(s) || !FiendWarBossDefeated(s)) return;
        bool alerted=run.BaseAlert;
        bool changed = run.MarkCleared(s.DungeonId,(uint)s.Selected.Id,now);
        if (changed && run.Finished)
            run.Admission?.RecordResult(s.DungeonId,0,run.StartedAt,now);
        ReserveCompletedStage(s);
        _log.Write($"DIAG cosmofiend-clear id={s.Selected?.Id} raid={run.Id} dungeon={s.DungeonId} changed={changed} finished={run.Finished} cleared=[{string.Join(",", run.Cleared)}]");
        if (!changed) return;
        if (run.SoloPlanets && run.PlanetVisit!=null)
            await SendPlanetsAsync(s,run,cleared:true);
        foreach (var member in SpecialMembers(s))
        {
            if (!alerted && run.BaseAlert && member.AcceptedQuests.Contains(7004u))
                await ActivityFeedbackAsync(member.Stream,member,"我军基地有危险！本轮不计入称号 7004，仍可继续攻坚。");
            await SendAsync(member.Stream, member, 0, 583, run.TimerPacket(now), "cosmofiend-clear-timer597");
        }
    }

    private async Task<CharRow> GrantCosmoFiendLootAsync(Stream stream, GameSession s)
    {
        s.CosmoFiendRewards = Array.Empty<(uint, uint)>();
        if (!CosmoFiendWarRun.IsSoloMap(s.DungeonId) && !CosmoFiendWarRun.IsNormalSpaceMap(s.DungeonId)) return s.Selected;
        if (!CosmoFiendWarRun.IsNormalSpaceMap(s.DungeonId) && s.CosmoFiend?.CompletedAt(s.DungeonId)!=true)
        {
            s.CardEquipment = 0;
            s.FreeCardClaimed = true;
            _log.Write($"DIAG cosmofiend-settle-mid id={s.Selected?.Id} dungeon={s.DungeonId}");
            return s.Selected;
        }
        if (CosmoFiendWarRun.IsNormalSpaceMap(s.DungeonId))
        {
            uint particles = (uint)Random.Shared.Next(4, 7);
            s.CosmoFiendRewards = new (uint, uint)[] { (10306750u, particles), (10308807u, 50u) };
            s.CosmoFiendRewards=_store.PreviewSongs(s.Selected,s.CosmoFiendRewards,DateTimeOffset.UtcNow);
            s.CardEquipment = 0;
            s.FreeCardClaimed = false;
            _log.Write($"DIAG cosmofiend-normal-card id={s.Selected?.Id} dungeon={s.DungeonId} particles={particles} undying={s.CosmoFiendRewards.FirstOrDefault(r=>r.Item==CharStore.SongId).Count}");
            return s.Selected;
        }
        var now = DateTimeOffset.UtcNow;
        var recorded = _store.RecordCosmoFiendClear(s.Selected, now, out bool granted);
        if (recorded == null) return null;
        if (!granted)
        {
            s.CardEquipment = 0;
            s.FreeCardClaimed = true;
            _log.Write($"DIAG cosmofiend-settle-cap id={s.Selected?.Id} dungeon={s.DungeonId}");
            return recorded;
        }
        ApplyTicketRow(s, recorded);
        bool isGuideOrSolo = CosmoFiendWarRun.IsGuideMap(s.DungeonId) || CosmoFiendWarRun.IsSoloMap(s.DungeonId);
        uint antimatter = isGuideOrSolo
            ? (Random.Shared.Next(100) < 10 ? 12u : (uint)Random.Shared.Next(6, 10))
            : (Random.Shared.Next(100) < 10 ? 20u : (uint)Random.Shared.Next(11, 14));
        uint undying = isGuideOrSolo ? 75u : 100u;
        s.CosmoFiendRewards = new (uint, uint)[] { (10308807u, undying), (10306750u, antimatter) };
        s.CosmoFiendRewards=_store.PreviewSongs(s.Selected,s.CosmoFiendRewards,DateTimeOffset.UtcNow);
        s.CardEquipment = 0;
        s.FreeCardClaimed = false;
        _log.Write($"DIAG cosmofiend-settle-card id={s.Selected?.Id} dungeon={s.DungeonId} guideOrSolo={isGuideOrSolo} particles={antimatter} undying={s.CosmoFiendRewards.FirstOrDefault(r=>r.Item==CharStore.SongId).Count}");
        await SendDungeonCountsAsync(stream, s);
        return recorded;
    }

    // Noti 1434 (0x59A, DNF_unpacked.exe 0x02A4FEF0): 团本已用入场/通关次数表 (map @ raidMgr+0x380).
    // 客户端 0x02A5DD00(raidId, kind: 0=dailyUsed, 1=weeklyUsed, 2=extraWeeklyUsed) 未命中返回 -1，
    // 会导致界面显示 1-(-1)=2/1、2-(-1)=3/2、希洛克 2-(-1)-(-1)=4/2。
    // 线格式: U8 count + count * (U8 raidIndex, U32 dailyUsed, U32 weeklyUsed, U32 extraUsed, U8 subCount=0).
    // raid.lst 索引: 2=超时空漩涡, 3=普雷·伊希斯, 6=希洛克攻坚战, 7=混沌之奥兹玛.
    internal static byte[] BuildRaidClearCounts1434(CharStore.DungeonCounts counts)
    {
        var w = new System.Collections.Generic.List<byte>(1 + 4 * 14);
        w.Add(4);
        WriteRaid(2, counts.CosmoFiendDaily, counts.CosmoFiendWeekly, 0);
        WriteRaid(3, counts.PreyDaily, counts.PreyWeekly, 0);
        WriteRaid(6, counts.SiroccoRaidDaily, counts.SiroccoRaidWeekly, 0);
        WriteRaid(7, counts.OzmaDaily, counts.OzmaWeekly, 0);
        return w.ToArray();

        void WriteRaid(byte raidIndex, int dailyUsed, int weeklyUsed, int extraUsed)
        {
            w.Add(raidIndex);
            Wire.PutU32(w, (uint)Math.Max(0, dailyUsed));
            Wire.PutU32(w, (uint)Math.Max(0, weeklyUsed));
            Wire.PutU32(w, (uint)Math.Max(0, extraUsed));
            w.Add(0);
        }
    }

    // Noti 1434 (团本每日/每周已用次数) + Noti 1295 (门票限购表, DNF.exe 0x02A4F9C0 固定 4 组 key=1..4: key, bought, limit, flag)
    // + Noti 1448/1449 (不渝之咏账号/角色每周上限).
    private async Task SendRaidEntranceInfoAsync(Stream stream, GameSession s)
    {
        var counts = s.Selected != null
            ? CharStore.GetDungeonCounts(s.Selected, DateTimeOffset.UtcNow)
            : new CharStore.DungeonCounts(0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0);
        await SendAsync(stream, s, 0, 1434, BuildRaidClearCounts1434(counts), "raid-clear-counts1434");

        // DNF.exe 0x02A5A750/0x02A5A838 校验 bought < limit (keys 1..4 对应安徒恩/卢克/超时空/普雷门票商店限购).
        byte[] ticketLimit1295 = new byte[]
        {
            1, 0, 10, 0,
            2, 0, 10, 0,
            3, 0, 10, 0,
            4, 0, 10, 0,
        };
        await SendAsync(stream, s, 0, 1295, ticketLimit1295, "raid-ticket-limit1295");

        await SendSongCountsAsync(stream,s);
    }
}
