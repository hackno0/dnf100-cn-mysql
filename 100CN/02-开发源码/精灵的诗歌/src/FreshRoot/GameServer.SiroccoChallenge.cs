using System;
using System.IO;
using System.Linq;
using System.Collections.Generic;
using System.Threading.Tasks;

namespace FreshRoot;

public sealed partial class GameServer
{
    // Noti 589 SEQUENTIAL_DUNGEON_INFO (17 bytes, uncompressed class 0):
    //   [0..3]  U32 gate (194 = 0xC2 for Sirocco Challenge in etc/sequential_dungeon_info.etc)
    //   [4]     U8  step (0..9)
    //   [5..8]  U32 cleared bitmask ((1 << step) - 1)
    //   [9..12] U32 branch (1)
    //   [13]    U8  dailyClearRemaining (entry+0x50 -> 0x10E9E60 -> 每日清除次数 X/1)
    //   [14..15]U16 weeklyUsedDisplay   (entry+0x54 -> 0x10E9FA0 -> 每周入场次数 (2-X)/2)
    //   [16]    U8  dailyEntryExhausted (entry+0x78 -> 0x10E9E30 -> 每日入场次数 (X==0?1:0)/1)
    // Verified against DNF_unpacked.exe (0x3073FA0, 0x286D030, 0x286D500, 0x20370AB,
    // 0x10E9E30, 0x10E9FA0, 0x10E9E60) and Serve100 SequentialDungeonPackets.State.
    public static byte[] BuildSiroccoChallengeSequential589(CharRow row, DateTimeOffset now)
    {
        var state = row == null
            ? new CharStore.SiroccoChallengeState(0, 0, Array.Empty<uint>())
            : CharStore.GetSiroccoChallengeState(row, now);
        var order = SiroccoChallengeDungeons.ChallengeOrder;
        int clearedPrefix = 0;
        uint clearedMask = 0u;
        for (int i = 0; i < order.Length; i++)
        {
            if (state.Cleared.Contains(order[i]))
            {
                clearedMask |= 1u << i;
                if (clearedPrefix == i) clearedPrefix = i + 1;
            }
        }
        bool inProgress = state.Open && clearedPrefix < order.Length;
        bool dailyExhausted = !inProgress && state.Daily >= SiroccoChallengeDungeons.DailyEntryCap;
        byte step = dailyExhausted ? (byte)order.Length : (byte)clearedPrefix;
        uint mask = dailyExhausted ? ((1u << order.Length) - 1u) : clearedMask;
        int ip = inProgress ? 1 : 0;
        byte dailyClearRemaining = (byte)Math.Clamp(SiroccoChallengeDungeons.DailyEntryCap - state.Daily + ip, 0, SiroccoChallengeDungeons.DailyEntryCap);
        ushort weeklyUsedDisplay = (ushort)Math.Clamp(state.Weekly - ip, 0, SiroccoChallengeDungeons.WeeklyEntryCap);
        byte completedFlag = (byte)(dailyExhausted ? 1 : 0);

        var body = new byte[17];
        BitConverter.GetBytes(SiroccoChallengeDungeons.SequentialGateId).CopyTo(body, 0);
        body[4] = step;
        BitConverter.GetBytes(mask).CopyTo(body, 5);
        BitConverter.GetBytes(1u).CopyTo(body, 9);
        body[13] = dailyClearRemaining;
        BitConverter.GetBytes(weeklyUsedDisplay).CopyTo(body, 14);
        body[16] = completedFlag;
        return body;
    }

    public static byte[] BuildDefaultSequential589(uint gate)
    {
        var body = new byte[17];
        BitConverter.GetBytes(gate).CopyTo(body, 0);
        BitConverter.GetBytes(1u).CopyTo(body, 9);
        return body;
    }

    private async Task SendSiroccoChallengeSequentialAsync(Stream stream, GameSession s)
    {
        if (s.Selected == null) return;
        var now = DateTimeOffset.UtcNow;
        var latest = s.Phase == "Town" ? (_store.FindCharacter(s.Selected.Id) ?? s.Selected) : s.Selected;
        if (latest != null && latest.AccountId == s.Account && s.Phase == "Town")
            ApplyTicketRow(s, latest);
        var pkt = BuildSiroccoChallengeSequential589(latest ?? s.Selected, now);
        await SendAsync(stream, s, 0, 589, pkt, "sirocco-challenge-seq589");
        _log.Write($"DIAG sirocco-challenge-seq589 id={s.Selected.Id} step={pkt[4]} mask=0x{BitConverter.ToUInt32(pkt, 5):X} dailyClearRem={pkt[13]} weeklyUsed={BitConverter.ToUInt16(pkt, 14)} dailyExhausted={pkt[16]}");
    }

    private async Task HandleSequentialDungeonInfoAsync(Stream stream, GameSession s, byte[] body)
    {
        if (s.Selected == null || body.Length < 4) return;
        uint gate = BitConverter.ToUInt32(body, 0);
        if (gate == LukeNormal.Gate)
        {
            await SendLukeNormalAsync(stream,s);
            return;
        }
        if (gate == SiroccoChallengeDungeons.SequentialGateId)
        {
            await SendSiroccoChallengeSequentialAsync(stream, s);
            return;
        }
        if (gate > 0)
        {
            await SendAsync(stream, s, 0, 589, BuildDefaultSequential589(gate), $"sequential-info589-gate{gate}");
            _log.Write($"DIAG sequential-info589 id={s.Selected.Id} gate={gate}");
        }
    }

    // Sirocco conquest mode (希洛克征战模式) — op16 entry gate + op46 settlement.
    // Evidence: sirocochallenge.etc (daily 1 / weekly 2 / 30 fatigue / Lv100),
    // S100 SirocoChallengeLocation + etc/sequential_dungeon_info.etc (gate 194).
    // Entry is the normal op16 SELECT_DUNGEON (no dedicated start op exists
    // for conquest in S100 or the S4 client); the generic op16 flow below
    // this gate still runs (op9/op5/op2/op13/op29...), so this gate only
    // validates, consumes the entry + 30 fatigue (once per run), and arms the run state.
    // The generic 1-fatigue charge is already skipped for these dungeons
    // because SpecialDungeons.Find falls back to the Sirocco layouts.
    private async Task<bool> ValidateSiroccoChallengeEntryAsync(Stream stream, GameSession s, byte[] body)
    {
        uint id = BitConverter.ToUInt32(body, 0);
        var now = DateTimeOffset.UtcNow;
        string Deny(string why, string detail)
        {
            _log.Write($"DIAG sirocco-challenge-entry-denied id={s.Selected?.Id} dungeon={id} {why} {detail}");
            return why;
        }
        if (s.Selected == null || !CurrentPlayer(s) || s.Account == null || s.Account != s.Selected.AccountId)
        {
            await SendAsync(stream, s, 1, 16, Packets.Fail(20), "sirocco-challenge-entry-denied16");
            Deny("no-char", "");
            return false;
        }
        if ((s.Phase != "Town" && !ConquestNext(s,id)) || s.Town != SiroccoChallengeDungeons.WaitingTown ||
            s.Area!=SiroccoChallengeDungeons.WaitingArea || s.SpecialRunKind!=0)
        {
            await SendAsync(stream, s, 1, 16, Packets.Fail(20), "sirocco-challenge-entry-denied16");
            Deny("not-in-conquest-town", $"town={s.Town} area={s.Area}");
            return false;
        }
        if (s.PartyId != 0)
        {
            await SendAsync(stream, s, 1, 16, Packets.Fail(20), "sirocco-challenge-entry-denied16");
            Deny("party-not-solo", $"party={s.PartyId}");
            return false;
        }
        if (s.Selected.Level < SiroccoChallengeDungeons.MinLevel)
        {
            await SendAsync(stream, s, 1, 16, Packets.Fail(20), "sirocco-challenge-entry-denied16");
            Deny("level", $"level={s.Selected.Level}");
            return false;
        }
        var state = CharStore.GetSiroccoChallengeState(s.Selected, now);
        uint next = SiroccoChallengeDungeons.ChallengeOrder.FirstOrDefault(d => !state.Cleared.Contains(d));
        if (next == 0 || id != next)
        {
            await SendAsync(stream, s, 1, 16, Packets.Fail(20), "sirocco-challenge-entry-denied16");
            Deny("sequence", $"requested={id} next={next} cleared=[{string.Join(",", state.Cleared)}]");
            return false;
        }
        bool newRun = !state.Open;
        if (newRun && CharStore.GetFatigue(s.Selected) < GmPanelRates.Cost(SiroccoChallengeDungeons.FatigueCost))
        {
            await SendAsync(stream, s, 1, 16, Packets.Fail(20), "sirocco-challenge-entry-denied16");
            Deny("fatigue", $"remaining={CharStore.GetFatigue(s.Selected)} cost={GmPanelRates.Cost(SiroccoChallengeDungeons.FatigueCost)}");
            return false;
        }
        var entered = _store.TryStartSiroccoChallengeRun(s.Selected, now, out bool granted);
        if (entered == null || !granted)
        {
            await SendAsync(stream, s, 1, 16, Packets.Fail(20), "sirocco-challenge-entry-denied16");
            Deny("count", $"daily={state.Daily} weekly={state.Weekly} save={(entered == null ? "failed" : "ok")}");
            return false;
        }
        ApplyTicketRow(s, entered);
        if (s.SiroccoChallenge == null || s.SiroccoChallenge.CharId != s.Selected.Id)
            s.SiroccoChallenge = new SiroccoChallengeRun(s.Selected.Id);
        s.SiroccoChallenge.EnterDungeon(id, now);
        await SendAsync(stream, s, 0, 589, BuildSiroccoChallengeSequential589(s.Selected, now), "sirocco-challenge-entry-seq589");
        _log.Write($"DIAG sirocco-challenge-entry id={s.Selected.Id} dungeon={id} newRun={newRun} daily={(newRun ? state.Daily + 1 : state.Daily)} weekly={(newRun ? state.Weekly + 1 : state.Weekly)} fatigue={(newRun ? GmPanelRates.Cost(SiroccoChallengeDungeons.FatigueCost) : 0)} deadline={s.SiroccoChallenge.Deadline:o}");
        return true;
    }

    private static bool ConquestNext(GameSession s,uint next) =>
        s.Phase=="Dungeon" && s.SettlementPublished && s.SettlementStarted &&
        s.Selected is {} row && s.SiroccoChallenge is {} run && run.CharId==row.Id &&
        run.CurrentDungeon==s.DungeonId && SiroccoChallengeDungeons.IsChallengeDungeon(next) &&
        next==s.DungeonId+1 && CharStore.GetSiroccoChallengeState(row,DateTimeOffset.UtcNow) is { Open:true } state &&
        state.Cleared.Contains(s.DungeonId);

    private static bool ConquestExit(GameSession s) => s.SiroccoChallenge!=null &&
        s.SettlementStarted && !s.SettlementPublished && s.Phase=="Dungeon" &&
        SiroccoChallengeDungeons.IsChallengeDungeon(s.DungeonId) &&
        s.SiroccoChallenge.CurrentDungeon==s.DungeonId &&
        !s.SiroccoChallenge.Expired(DateTimeOffset.UtcNow);

    private async Task<bool> SettleConquestAsync(Stream stream,GameSession s)
    {
        if(!CurrentPlayer(s) || !ConquestExit(s))
        {
            if(s.SiroccoChallenge?.Expired(DateTimeOffset.UtcNow)==true)
                await ActivityFeedbackAsync(stream,s,"希洛克征战模式 · 本图已超时，请回到等候室重新挑战。");
            return false;
        }
        var before=s.Selected;
        var now=DateTimeOffset.UtcNow;
        var recorded=_store.SaveConquestRoom(s,now,out var items);
        if(recorded==null)return false;
        ApplyTicketRow(s,recorded);
        var loot=items.Length==0 ? recorded : _store.GrantDungeonLoot(recorded,CharStore.RaidCardKey(s.DungeonEnteredAt),
            items.Select(x=>((long)x[0],(long)x[1])).ToList());
        if(loot!=null)
        {
            ApplyTicketRow(s,loot);
            await SendQuestInventoryChangesAsync(stream,s,before,loot);
        }
        else await ActivityFeedbackAsync(stream,s,"希洛克征战模式 · 奖励已保存，请在城镇腾出背包空间后重登领取。");
        s.FreeCardClaimed=true;
        await SendAsync(stream,s,0,589,BuildSiroccoChallengeSequential589(s.Selected,now),"sirocco-challenge-settle-seq589");
        _log.Write($"DIAG sirocco-challenge-settle id={s.Selected.Id} dungeon={s.DungeonId} pending={loot==null}");
        return true;
    }
}
