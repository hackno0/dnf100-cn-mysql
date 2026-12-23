using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;

namespace FreshRoot;

// 流放者山脉 (S100 协议行为参考, 见 exile-s100-behavior-20261207.md).
// op1816 START_MT_RANGE_OF_EXILE: 请求空 (0 字节), 模式取自队伍快照 Mode.
// 成功回 1 字节 [0x01]; 失败回 3 字节 [0, U16 LE 错误码] — S100 各失败码的
// U16 值未查到, 这里沿用本服已有的 Packets.Fail(20)/Fail(22) 形状.
// 次数/疲劳在 Start 时一次性扣 (PlanExileRun): 日 1 / 周 2 / 30 疲劳.
public sealed partial class GameServer
{
    // noti 1947 (3 字节): [日已用, 周已用, 周 Boss 奖励已用].
    public static byte[] ExileCounts1947(CharRow row, DateTimeOffset now)
    {
        var c = CharStore.GetDungeonCounts(row, now);
        return new byte[] { (byte)Math.Min(GmPanelRates.UnlimitedEntries ? 0 : c.ExileDaily, 255), (byte)Math.Min(GmPanelRates.UnlimitedEntries ? 0 : c.ExileWeekly, 255), (byte)Math.Min(c.ExileBossRewardWeekly, 255) };
    }

    private async Task SendExileCounts1947Async(Stream stream, GameSession s)
    {
        if (s.Selected == null) return;
        var now=DateTimeOffset.UtcNow;
        await SendAsync(stream, s, 0, 1947, ExileCounts1947(s.Selected,now), "exile-counts1947");
        await SendAsync(stream,s,0,1734,RewardCountsFor(s.Selected),
            "exile-clear-counts1734");
    }

    private async Task SendExileProgressAsync(Stream stream, GameSession s)
    {
        if (s.Exile == null)
        {
            await SendAsync(stream, s, 0, 1948, ExileRun.EmptyProgressPacket(), "exile-progress1948-empty");
            return;
        }
        await SendAsync(stream, s, 0, 1948, s.Exile.ProgressPacket(DateTimeOffset.UtcNow), "exile-progress1948");
    }

    private async Task StartExileAsync(Stream stream, GameSession s, string remote, byte[] body)
    {
        await _partyGate.WaitAsync();
        try
        {
            var now = DateTimeOffset.UtcNow;
            if(body.Length!=0 || !CurrentPlayer(s) || s.Phase!="Town")
            {
                await SendAsync(stream,s,1,1816,Packets.Fail(20),"exile-start-invalid-state1816");
                return;
            }
            // Prior finished cards live on the character, not on the party.
            if (s.Exile != null)
            {
                if (!s.Exile.IsTerminal)
                {
                    await SendAsync(stream, s, 1, 1816, new byte[] { 1 }, "exile-start-replay1816");
                    _log.Write($"DIAG exile-start-replay id={s.Selected?.Id} phase={s.Exile.Phase}");
                    return;
                }
                _log.Write($"DIAG exile-start-release-terminal id={s.Selected?.Id} phase={s.Exile.Phase}");
                s.Exile = null;
                s.SpecialRunPartyId = 0; s.SpecialRunKind = 0; s.SpecialRunMembers = 0;
            }
            if (s.Selected == null || s.Account == null)
            {
                await SendAsync(stream, s, 1, 1816, Packets.Fail(20), "exile-start-nochar1816");
                return;
            }
            // Validate the proposed solo roster under the party gate. Bind
            // a real party only after StartExileParty commits the admission.
            bool solo = s.PartyId == 0;
            GameSession[] party = solo ? [s] : SpecialMembers(s);
            bool leader = party.Length > 0 && party[0] == s;
            // 全员同频道 (kind 7) + 城镇状态 + 在夏特利等候区 (Town 93, Area 0/1/2) + 无进行中副本.
            bool waiting = party.Length > 0 && party.All(p => p.Phase == "Town" && p.Town == 93 && p.Area is 0 or 1 or 2 && p.SpecialRunPartyId == 0 && p.GamePort == s.GamePort);
            ushort mode = solo ? ExileRun.ModeSolo : s.SpecialPartyMode;
            // The regular route can also be led by one character.
            bool sizeOk = mode == ExileRun.ModeNormal ? party.Length is >= 1 and <= 4 : party.Length == 1;
            if (SpecialPartyKind(s) != 7 || !leader || !waiting || mode is not (0 or 2 or 6) || !sizeOk)
            {
                await SendAsync(stream, s, 1, 1816, Packets.Fail(20), "exile-start-invalid1816");
                _log.Write($"DIAG exile-start-invalid id={s.Selected.Id} kind={SpecialPartyKind(s)} leader={leader} waiting={waiting} mode={mode} members={party.Length} states=[{string.Join(",", party.Select(p => $"{p.Selected?.Id}:{p.Phase}/{p.Town}/{p.Area}/port{p.GamePort}/run{p.SpecialRunPartyId}"))}]");
                return;
            }
            if (party.Any(p => p.Selected == null || p.Selected.Level < 100))
            {
                await SendAsync(stream, s, 1, 1816, Packets.Fail(20), "exile-start-level1816");
                _log.Write($"DIAG exile-start-level party={s.PartyId} levels=[{string.Join(",", party.Select(p => p.Selected?.Level))}]");
                return;
            }
            var eventBefore=party.Select(p => p.Selected).ToArray();
            var rows = _store.StartExileParty(eventBefore, mode, now);
            if (rows == null)
            {
                await SendAsync(stream, s, 1, 1816, Packets.Fail(22), "exile-start-no-entry1816");
                _log.Write($"DIAG exile-start-no-entry party={s.PartyId} mode={mode} members={party.Length}");
                return;
            }
            if (solo)
            {
                s.PartyId = _parties.Join(0, s.Account, (uint)s.Selected.Id).PartyId;
                _parties.SetCapacity(s.PartyId, 1);
            }
            var run = new ExileRun(mode, now);
            for (int i = 0; i < party.Length; i++)
            {
                party[i].Exile = run;
                party[i].ExileRewards = Array.Empty<(uint, uint)>();
                party[i].ExileTalismanRewards = Array.Empty<(uint, uint)>();
                ApplyTicketRow(party[i], rows[i]);
                party[i].SpecialRunPartyId = s.PartyId;
                party[i].SpecialRunKind = 7;
                party[i].SpecialRunInitialMembers = party[i].SpecialRunMembers = party.Length;
                party[i].SpecialPartyMode = mode;
            }
            _log.Write($"DIAG exile-start-accepted party={s.PartyId} mode={mode} members={party.Length} fatigue={ExileRun.FatigueCost} startsAt={run.StartsAt:o} expiresAt={run.ExpiresAt:o}");
            for(int i=0;i<party.Length;i++){int member=i;await SpecialConnectionStepAsync(party[i],()=>EventFatigueAsync(party[member].Stream,party[member],eventBefore[member],now));}
            await SpecialConnectionStepAsync(s,()=>SendAsync(stream, s, 1, 1816, new byte[] { 1 }, "exile-start-accepted1816"));
            foreach (var p in party)
            {
                await SpecialConnectionStepAsync(p,async()=>{
                await SendExileCounts1947Async(p.Stream, p);
                await SendExileProgressAsync(p.Stream, p);
                await SendAsync(p.Stream, p, 0, 36, FatiguePacketFor(p), "exile-start-fatigue36");
                await SendAsync(p.Stream, p, 0, 9, NativePartyInfo(p, refresh: true), "exile-start-party9");
                });
            }
        }
        finally { try{if(s.SpecialRunKind!=0)await RefreshSpecialConnectionsAsync(s.SpecialRunPartyId);}finally{_partyGate.Release();} }
    }

    // 500ms 周期轮询: 倒计时结束 (Countdown->Active) 或超时 (Failed) 自动向全队推送 noti 1948.
    private async Task MaybePublishExileAsync(GameSession s, DateTimeOffset now)
    {
        if (s.SpecialRunKind==0) { await MaybeDeliverWeeklyRetryAsync(s,now); return; }
        if (s.SpecialRunKind != 7 || s.Exile == null || s.Selected == null) return;
        var run = s.Exile;
        run.Advance(now);
        if (run.LastPublishedPhase == run.Phase) return;
        run.LastPublishedPhase = run.Phase;
        _log.Write($"DIAG exile-phase-advance party={s.PartyId} phase={run.Phase}");
        foreach (var member in SpecialMembers(s))
            await SendExileProgressAsync(member.Stream, member);
    }

    // op39 Boss 房清完时调用 (GameServer.cs Boss-clear 分支): 标记本图已清,
    // 按解锁链放开下一图; 清掉最终图则战役 Completed. 全员广播 1948.
    private async Task MarkExileClearAsync(GameSession s)
    {
        if (s.SpecialRunKind!=7 || s.Exile==null || !CurrentPlayer(s) ||
            !CharStore.ExilePaid(s.Selected,s.Exile) || !ExileRun.BossDefeated(s))return;
        var run = s.Exile;
        run.Advance(DateTimeOffset.UtcNow);
        bool first=!run.IsCleared(s.DungeonId);
        if (first && run.Phase==ExileRun.PhaseActive && run.ActiveDungeon==s.DungeonId &&
            run.FindMap(s.DungeonId)?.Status==ExileRun.StatusAvailable)
        {
            bool completed = run.MarkCleared(s.DungeonId);
            run.LastPublishedPhase = run.Phase;
            run.ActiveDungeon = 0;
            run.ActiveBattle = Guid.Empty;
            _log.Write($"DIAG exile-clear id={s.Selected?.Id} dungeon={s.DungeonId} completed={completed} phase={run.Phase}");
        }
        // All members need their own confirmed boss record. The first
        // member to arrive has already finished the shared map.
        ReserveCompletedStage(s);
        if(first && run.IsCleared(s.DungeonId))
            foreach (var member in SpecialMembers(s))
                await SendExileProgressAsync(member.Stream, member);
    }

    // Only the final map of the active paid route drops exile runes.
    private async Task<bool> SendExileBossDropsAsync(Stream stream, GameSession s, ushort actor,bool modEnemy)
    {
        if (s.SpecialRunKind!=7 || !CurrentPlayer(s) || s.Exile is not { } run ||
            s.DungeonId!=run.ExtinctionDungeonId || !CharStore.ExilePaid(s.Selected,run) ||
            SpecialDungeons.Find(s.DungeonId)?.Boss!=s.MapId || !Packets.IsRoomBossActor(s.MapId,actor) ||
            DateTimeOffset.UtcNow>=run.ExpiresAt ||
            !(run.Phase==ExileRun.PhaseActive && run.ActiveDungeon==s.DungeonId ||
              run.Phase==ExileRun.PhaseCompleted && run.IsCleared(s.DungeonId)))
            return false;
        // 10318002 restores this allowance. 10318003 only restores a flip.
        var rewards=CharStore.GetDungeonCounts(s.Selected,DateTimeOffset.UtcNow).ExileBossRewardWeekly
            < ExileRun.WeeklyBossRewardCap ? EvildomBossRewards.Exile(s.Selected,run.Mode,Random.Shared) : [];
        var drops = new System.Collections.Generic.List<DungeonGroundDrop>();
        ushort scene = (ushort)(1000 + s.GroundDrops.Count);
        foreach (var item in rewards)
        {
            uint key = (uint)(70000 + scene);
            var drop = new DungeonGroundDrop(key, scene++, item.Item, item.Count, s.MapId);
            s.GroundDrops[key] = drop;
            drops.Add(drop);
        }
        await SendAsync(stream, s, 0, 38, EnemyGround(s,modEnemy,actor, 0, drops), "exile-boss-ground38");
        _log.Write($"DIAG exile-boss-ground char={s.Selected?.Id} map={s.MapId} actor={actor} mode={s.Exile.Mode} rows={drops.Count}");
        return true;
    }

    // The first four native maps explicitly set [reward card] 0.
    // A final card is frozen on confirmed clear and reused on C46.
    private async Task<CharRow> GrantExileLootAsync(Stream stream, GameSession s)
    {
        if (s.Exile==null || !s.Exile.IsCleared(s.DungeonId))return null;
        if (!ExileRun.Final(s.DungeonId))
        {
            s.ExileRewards=s.ExileTalismanRewards=[];
            s.FreeCardClaimed=true;
            s.CardEquipment=0;
            return s.Selected;
        }
        var row=SaveRaidFlip(s,true);
        if(row==null)return null;
        await SendExileCounts1947Async(stream,s);
        _log.Write($"DIAG exile-settle-prepared id={row.Id} dungeon={s.DungeonId} mode={s.Exile.Mode} rows={s.ExileRewards.Length}");
        return row;
    }
}
