using System;
using System.IO;
using System.Linq;
using System.Collections.Generic;
using System.Threading.Tasks;

namespace FreshRoot;

public sealed partial class GameServer
{
    // 本版 C656 建队、C658 开团、C660 刷新、C1353 查成员。四团只负责各自的准入与战局。
    private async Task<bool> StartSiroccoRaidAsync(Stream stream, GameSession s, byte[] body, ushort ackOp=667)
    {
        if (!CurrentPlayer(s) || s.Phase != "Town") { await SendAsync(stream, s, 1, ackOp, Packets.Fail(20), "sirocco-start-phase667"); return true; }
        if (s.Sirocco != null) { await SendAsync(stream, s, 1, ackOp, Packets.Fail(20), "sirocco-start-active667"); return true; }
        // The dedicated channel must not fall through to a different raid on denied entry.
        if (RaidAdmission.CountTickets(s.Selected,true)==0 && !IsSpecialChannel(s,113)) return false;
        await _partyGate.WaitAsync();
        try
        {
            // Existing recruiting rosters remain intact if admission fails.
            var party = s.PartyId==0 && s.Anton==null ? new[]{s} : RaidStartMembers(s);
            bool leader = party.Length > 0 && party[0] == s;
            bool waiting = party.All(p => p.Phase == "Town");
            if (!leader || !waiting || party.Length < 1 || party.Length > SiroccoDungeons.MemberMax)
            {
                await SendAsync(stream, s, 1, ackOp, Packets.Fail(20), "sirocco-start-members667");
                return true;
            }
            var now = DateTimeOffset.UtcNow;
            var admission=PrepareRaid(party,true,now);
            if (admission==null)
            {
                await SendAsync(stream,s,1,ackOp,Packets.Fail(20),"sirocco-start-ticket-or-quota");
                return true;
            }
            var run = new SiroccoRun((uint)s.Selected.Id, now) {Admission=admission};
            for (int i = 0; i < party.Length; i++)
            {
                if (party[i].PartyId==0)
                    party[i].PartyId=_parties.Join(0,party[i].Account,(uint)party[i].Selected.Id).PartyId;
                party[i].Sirocco = run;
                party[i].SiroccoRewards = Array.Empty<(uint, uint)>();
                party[i].SpecialRunKind = SiroccoDungeons.Kind;
                party[i].SpecialRunPartyId = party[i].PartyId;
                party[i].SpecialRunInitialMembers = party[i].SpecialRunMembers = _parties.Members(party[i].PartyId).Count;
                party[i].SpecialPartyMode = 0;
            }
            RaidTitleProgress.BeginSirocco(run,s,party,_parties);
            _log.Write($"DIAG sirocco-start-accepted party={s.PartyId} raid={run.Id} members={party.Length} phase=1 expires={run.ExpiresAt:o}");
            await PublishUnpaidRaidStartAsync(s,party,admission,ackOp,async p=>{
                long left = RaidAdmission.CountTickets(p.Selected,true);
                await SendAsync(p.Stream, p, 0, 585, SiroccoRun.CostPacket((ushort)p.Selected.Id, true, left), "sirocco-start-cost599");
                await SendAsync(p.Stream, p, 0, 581, Array.Empty<byte>(), "sirocco-start-prepare595");
                await SendAsync(p.Stream, p, 0, 583, run.TimerPacket(now), "sirocco-start-timer597");
                await SendDungeonCountsAsync(p.Stream, p);
            });
            return true;
        }
        finally { _partyGate.Release(); }
    }

    // op39 Boss 房清完时调用: 推进阶段 (一阶段阻截终图 -> 5 分钟等待 -> 二阶段讨伐终图 -> 团本通关).
    private async Task MarkSiroccoClearAsync(GameSession s)
    {
        if (s.SpecialRunKind != SiroccoDungeons.Kind || s.Sirocco == null) return;
        var now = DateTimeOffset.UtcNow;
        bool changed=s.Sirocco.MarkCleared(s.DungeonId, now);
        if (changed && s.Sirocco.Finished)
            s.Sirocco.Admission?.RecordResult(s.DungeonId,RaidPhase(s),s.Sirocco.PhaseStartedAt,now);
        ReserveCompletedStage(s);
        if (!changed) return;
        await UpdateSiroccoDoorsAsync(s,s.Sirocco,now);
        _log.Write($"DIAG sirocco-clear party={s.PartyId} raid={s.Sirocco.Id} dungeon={s.DungeonId} phase={s.Sirocco.Phase} inBreak={s.Sirocco.InBreak} finished={s.Sirocco.Finished}");
        foreach (var member in SpecialMembers(s))
        {
            await SendAsync(member.Stream, member, 0, 583, s.Sirocco.TimerPacket(now), "sirocco-clear-timer597");
        }
    }

    // CN100 phase rewards. Only prepare a card after a real phase transition.
    private CharRow GrantSiroccoRaidLoot(GameSession s)
    {
        s.SiroccoRewards = [];
        var run = s.Sirocco;
        if (run == null || !SiroccoDungeons.IsRaidDungeon(s.DungeonId)) return null;
        bool first = run.FirstExit==s.DungeonId && !run.Failed;
        bool final = run.CompletedAt(s.DungeonId) && run.FlipEligible;
        if (!first && !final)
        {
            s.FreeCardClaimed = true;
            s.CardEquipment = 0;
            return s.Selected;
        }
        var row=SaveRaidFlip(s,final);
        _log.Write($"DIAG sirocco-settle id={s.Selected.Id} dungeon={s.DungeonId} final={final} items={s.SiroccoRewards.Length}");
        return row;
    }
}
