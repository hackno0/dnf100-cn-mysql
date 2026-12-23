using System;
using System.IO;
using System.Linq;
using System.Collections.Generic;
using System.Threading.Tasks;
namespace FreshRoot;
public sealed partial class GameServer {
 // 本版 C656 建队、C658 开团、C660 刷新、C1353 查成员。四团只负责各自的准入与战局。
 private async Task<bool> StartOzmaRaidAsync(Stream stream, GameSession s, byte[] body, ushort ackOp=667) {
  if (!CurrentPlayer(s) || s.Phase != "Town") { await SendAsync(stream, s, 1, ackOp, Packets.Fail(20), "ozma-start-phase667"); return true; }
  if (s.Ozma != null) { await SendAsync(stream, s, 1, ackOp, Packets.Fail(20), "ozma-start-active667"); return true; }
  await _partyGate.WaitAsync();
  try {
   // Do not create a solo party until ticket and quota validation succeeds.
   // Existing recruiting rosters remain intact if admission fails.
   var party = s.PartyId==0 && s.Anton==null ? new[]{s} : RaidStartMembers(s);
   bool leader = party.Length > 0 && party[0] == s;
   bool waiting = party.All(p => p.Phase == "Town");
   if (!leader || !waiting || party.Length < 1 || party.Length > OzmaRun.MemberMax) { await SendAsync(stream, s, 1, ackOp, Packets.Fail(20), "ozma-start-members667"); return true; }
   var now = DateTimeOffset.UtcNow;
   var admission=PrepareRaid(party,false,now);
   if(admission==null){await SendAsync(stream,s,1,ackOp,Packets.Fail(20),"ozma-start-ticket-or-quota");return true;}
   var run = new OzmaRun((uint)s.Selected.Id, now) {Admission=admission};
   run.RegisterGauges();
   if(s.PartyId==0) s.PartyId=_parties.Join(0,s.Account,(uint)s.Selected.Id).PartyId;
   RaidTitleProgress.Begin(run, s, party);
   for (int i = 0; i < party.Length; i++) {
    if (party[i].PartyId==0)
     party[i].PartyId=_parties.Join(0,party[i].Account,(uint)party[i].Selected.Id).PartyId;
    party[i].Ozma = run;
    party[i].OzmaRewards = Array.Empty<(uint, uint)>();
    party[i].SpecialRunKind = 8;
    party[i].SpecialRunPartyId = party[i].PartyId;
    party[i].SpecialRunInitialMembers = party[i].SpecialRunMembers = _parties.Members(party[i].PartyId).Count;
    party[i].SpecialPartyMode = 0;
   }
   _log.Write($"DIAG ozma-start-accepted party={s.PartyId} raid={run.Id} members={party.Length} phase=1 expires={run.ExpiresAt:o}");
   await PublishUnpaidRaidStartAsync(s,party,admission,ackOp,async p=>{
    long left = RaidAdmission.CountTickets(p.Selected,false);
    await SendAsync(p.Stream, p, 0, 585, OzmaRun.CostPacket((ushort)p.Selected.Id, true, left), "ozma-start-cost599");
    await SendAsync(p.Stream, p, 0, 581, Array.Empty<byte>(), "ozma-start-prepare595");
    await SendAsync(p.Stream, p, 0, 583, run.TimerPacket(now), "ozma-start-timer597");
    await PublishSanityAsync(run,p);
    await SendDungeonCountsAsync(p.Stream, p);
   });
   return true;
  } finally { _partyGate.Release(); }
 }
 private async Task MarkOzmaClearAsync(GameSession s) {
  if (s.SpecialRunKind != 8 || s.Ozma == null || !OzmaRun.IsOzmaDungeon(s.DungeonId)) return;
  var now = DateTimeOffset.UtcNow;
  var run = s.Ozma;
  bool support=run.IsKhazanSupport(s.DungeonId);
  bool changed=support ? CurrentPlayer(s) && run.MarkKhazanSupport(s,now)
                       : run.MarkCleared(s.DungeonId,now);
  if (changed && run.Finished)
   run.Admission?.RecordResult(s.DungeonId,RaidPhase(s),run.PhaseStartedAt,now);
  ReserveCompletedStage(s);
  if (!changed) return;
  if (run.SoloThrone) await UpdateSoloOzmaAsync(s,run);
  if (support) await PublishKhazanSupportAsync(run,now);
  else await OzmaRecoveryClearAsync(s,run,now);
  _log.Write($"DIAG ozma-clear id={s.Selected?.Id} raid={run.Id} dungeon={s.DungeonId} phase={run.Phase} break={run.InBreak} chaos={run.ChaosLevel} cleared=[{string.Join(",", run.Cleared)}] unlocked=[{string.Join(",", run.Unlocked)}]");
  foreach (var member in SpecialMembers(s)) await SendAsync(member.Stream, member, 0, 583, run.TimerPacket(now), "ozma-clear-timer597");
 }
 // CN100 phase rewards. Keep manual card selection and send the actual primary prize.
 private CharRow GrantOzmaLoot(GameSession s) {
  s.OzmaRewards = Array.Empty<(uint, uint)>();
  var run = s.Ozma;
  if (run == null || !OzmaRun.IsOzmaDungeon(s.DungeonId)) return s.Selected;
  bool first=run.FirstExit==s.DungeonId && !run.Failed;
  bool final=run.CompletedAt(s.DungeonId);
  if(!first && !final){
   s.FreeCardClaimed=true;
   s.CardEquipment=0;
   return s.Selected;
  }
  return SaveRaidFlip(s,final);
 }
}
