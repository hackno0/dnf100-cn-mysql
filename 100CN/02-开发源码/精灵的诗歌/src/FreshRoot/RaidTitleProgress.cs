#nullable enable annotations
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json.Nodes;

namespace FreshRoot;

// One record per participant. A lobby id, party position or ordinary clear
// cannot establish the identity of a raid leader. The run itself is the key.
internal sealed class RaidTitleProgress
{
    private readonly object run;
    private readonly int character;
    private readonly bool commander;
    private PartyHub? parties;
    // A real one-person raid still has both a registered team and a paid roster.
    // Remember the starting team and recheck the actual route at every credit.
    private uint soloParty;
    private static bool SoloHost(object run, GameSession host)
    {
        if (host.PartyId==0 || host.Selected is not {} row || row.AccountId!=host.Account) return false;
        var admission=run switch {
            CosmoFiendWarRun war=>war.Admission, PreyRun prey=>prey.Admission,
            OzmaRun oz=>oz.Admission, SiroccoRun si=>si.Admission, _=>null
        };
        return admission?.Members.Length==1 && admission.Members[0]==(row.Id,row.AccountId);
    }

    private bool PaidSolo(GameSession s)
    {
        if (soloParty==0) return true;
        if (s.PartyId!=soloParty || s.SpecialRunPartyId!=soloParty ||
            s.SpecialRunMembers!=1 || !SoloHost(run,s)) return false;
        return run switch {
            CosmoFiendWarRun war=>war.Admission is {Paid:CosmoFiendWarRun.EntryCostItem,Paths:RaidPath.FiendWarRaid} && war.Admission.Allows(s.DungeonId),
            PreyRun prey=>prey.Admission is {Paid:PreyRun.EntryCostItem,Paths:RaidPath.PreyRaid} && prey.Admission.Allows(s.DungeonId),
            OzmaRun oz=>oz.Admission is {Paid:490021188,Paths:RaidPath.OzmaNormal} && oz.Admission.Allows(s.DungeonId),
            SiroccoRun si=>si.Admission is {Paid:10316036 or 490018323,Paths:RaidPath.SiroccoNormal or RaidPath.SiroccoHard} && si.Admission.Allows(s.DungeonId),
            _=>false
        };
    }
    private uint ledParty;
    private AntonRaid? leadingRaid;
    private readonly string stamp = Guid.NewGuid().ToString("N");
    private readonly HashSet<uint> entered = new();
    private readonly HashSet<uint> paidCoins = new();
    private bool died;

    private RaidTitleProgress(object run, int character, bool commander)
    {
        this.run = run;
        this.character = character;
        this.commander = commander;
    }

    internal static void Begin(object run, GameSession host, GameSession[] party)
    {
        bool solo=party.Length==1 && party[0]==host && SoloHost(run,host);
        bool team = host.SpecialPartyMode is not (2 or 5 or 6) && (party.Length>=2 || solo) &&
            party.All(p => p.Selected != null && p.Account == p.Selected.AccountId) &&
            party.Select(p => p.Selected!.Id).Distinct().Count() == party.Length;
        foreach (var p in party)
            p.RaidTitles = team ? new RaidTitleProgress(run, p.Selected!.Id,
                p == host && (host.Anton?.CharacterId == p.Selected.Id || solo && host.Anton==null))
                { soloParty=solo ? p.PartyId : 0u } : null;
    }

    // CN100 explicitly limits these six to normal/hard dungeons. The admission
    // table allows one participant, so use the actual ticket, not party size,
    // for clear conditions. A solo leader must keep the same registered team.
    internal static void BeginSirocco(SiroccoRun run,GameSession host,GameSession[] roster,PartyHub parties)
    {
        foreach (var p in roster)
        {
            p.RaidTitles=null;
            if (p.Selected==null || p.Selected.AccountId!=p.Account || p.Sirocco!=run ||
                run.Admission?.Members.Contains((p.Selected.Id,p.Selected.AccountId))!=true) continue;
            bool solo=roster.Length==1 && p==host && SoloHost(run,host);
            bool command=solo ? (host.Anton==null || host.Anton is {RaidType:6} owner && owner.CharacterId==p.Selected.Id)
                : p==host && host.Anton is {RaidType:6} raid &&
                raid.CharacterId==p.Selected.Id && roster.Any(o=>o!=p && o.Anton==raid &&
                    o.Selected!=null && o.Selected.Id!=p.Selected.Id && o.Sirocco==run);
            var tracker=new RaidTitleProgress(run,p.Selected.Id,command) { parties=parties,soloParty=solo?p.PartyId:0u };
            if (command) tracker.leadingRaid=host.Anton;
            if (tracker.LeadsSiroccoParty(p,run)) tracker.ledParty=p.PartyId;
            p.RaidTitles=tracker;
        }
    }

    private bool LeadsSiroccoParty(GameSession s,SiroccoRun raid)
    {
        if (s.PartyId==0 || parties==null || raid.Admission==null) return false;
        var members=parties.Members(s.PartyId);
        if (soloParty!=0) return s.PartyId==soloParty && members.Count==1 && members[0]==(s.Account,(uint)character);
        return members.Count>1 && members[0]==(s.Account,(uint)character) &&
            members.Skip(1).Any(m=>m.Item2!=character &&
                raid.Admission.Members.Contains(((int)m.Item2,m.Item1)));
    }

    private bool Matches(GameSession s)
    {
        if (s.Selected?.Id != character || s.Selected.AccountId != s.Account || !PaidSolo(s)) return false;
        return s.SpecialRunKind switch
        {
            CosmoFiendWarRun.Kind => run == s.CosmoFiend && CosmoFiendWarRun.IsRaidMap(s.DungeonId),
            9 => run == s.Prey && PreyRun.PathFor(s.DungeonId) == PreyRun.Route.Raid,
            10 => run == s.Sirocco && s.Sirocco?.Admission is {Paid:10316036 or 490018323} pass &&
                pass.Members.Contains((character,s.Selected.AccountId)) && pass.Allows(s.DungeonId),
            8 => run == s.Ozma && s.DungeonId is >= 100000592 and <= 100000612,
            _ => false
        };
    }

    internal void Enter(GameSession s)
    {
        if (Matches(s)) lock (entered) entered.Add(s.DungeonId);
    }

    // QST 7007 limits the kill to the 26 normal raid battlefields. Begin
    // excludes solo modes. Do not borrow another participant's raid state.
    internal bool FiendEnemy(GameSession s)
    {
        if (!Matches(s) || s.Phase!="Dungeon" || s.SettlementStarted ||
            run is not CosmoFiendWarRun { Failed:false } fiend ||
            !CosmoFiendWarRun.IsRaidMap(s.DungeonId) ||
            !fiend.Inside(s.DungeonId,(uint)character,DateTimeOffset.UtcNow) ||
            fiend.Layout(s.DungeonId)?.Rooms.Any(room=>room.Id==s.MapId)!=true) return false;
        lock (entered) return entered.Contains(s.DungeonId);
    }

    // FIX-0011. Only the six attacking ACTs for LightFiend / DarkFiend
    // run [TRIGGER QUESTEVENT TO TARGET] 7006 on a successful counter.
    // The report is per attacker, before death. A boss kill is not proof.
    private readonly HashSet<(uint Dungeon,ushort Seq)> counters=new();
    internal bool FiendCounter(GameSession s)
    {
        if (!FiendEnemy(s) || s.PlayerDead || s.SettlementPublished ||
            s.DungeonId is <291100361 or >291100363 ||
            s.CosmoFiend is not {Finished:false,Admission:{Paid:CosmoFiendWarRun.EntryCostItem,
                Paths:RaidPath.FiendWarRaid}} fiend || fiend.Cleared.Contains(s.DungeonId) ||
            !fiend.Admission.Members.Contains((character,s.Selected!.AccountId)) ||
            fiend.Layout(s.DungeonId)?.Rooms.LastOrDefault()?.Id!=s.MapId ||
            counters.Contains((s.DungeonId,s.TrialSequence))) return false;
        var target=Packets.BaseRoomMonsters(s.MapId)
            .FirstOrDefault(m=>m.Item2 is 107013148 or 107013178 && m.Item4==3 && m.Item5!=1);
        return target.Item2!=0 && (!s.KilledByMap.TryGetValue(s.MapId,out var dead) ||
            !dead.Contains(target.Item1));
    }
    internal void RememberCounter(GameSession s) => counters.Add((s.DungeonId,s.TrialSequence));

    internal void Death(GameSession s)
    {
        if (Matches(s)) lock (entered) died = true;
    }

    internal void SpendCoin(GameSession s)
    {
        if (Matches(s)) lock (entered) paidCoins.Add(s.DungeonId);
    }

    internal sealed record Credit(int Character, uint Dungeon, string Stamp, uint[] Quests)
    {
        internal bool Apply(CharRow row, uint dungeon, JsonObject root)
        {
            if (row.Id != Character || Dungeon != dungeon || Quests.Length == 0) return false;
            // Each of these maps is single-clear per attack. Keep only the last
            // attack's receipts, together with the counter change.
            var record = root["title_raid"] as JsonObject;
            bool fresh = record?["stamp"]?.GetValue<string>() != Stamp;
            if (fresh) record = new JsonObject { ["stamp"] = Stamp };
            string key = Dungeon.ToString();
            if (record!.ContainsKey(key)) return false;
            bool changed = false;
            foreach (uint id in Quests) changed |= TitleBook.Advance(row, root, id);
            if (!changed) return false;
            record[key] = true;
            if (fresh) root["title_raid"] = record;
            return true;
        }
    }

    internal Credit? Finish(GameSession s, bool confirmedStage=false)
    {
        if (!s.SettlementStarted || !Matches(s)) return null;
        if (!s.SettlementPublished && !(confirmedStage && (s.SpecialRunKind switch
        {
            8 => s.Ozma?.Cleared.Contains(s.DungeonId)==true &&
                (s.Ozma.FirstExit==s.DungeonId || s.Ozma.CompletedAt(s.DungeonId)),
            9 => PreyRun.IsSkyNest(s.DungeonId) && s.Prey?.RewardEligible((uint)character)==true,
            12 => s.CosmoFiend?.CompletedAt(s.DungeonId)==true &&
                s.CosmoFiend.Credited(s.DungeonId,(uint)character),
            10 => s.Sirocco?.CompletedAt(s.DungeonId)==true,
            _ => false
        }))) return null;
        uint map = s.DungeonId;
        var awards = new List<uint>();
        lock (entered)
        {
            if (!entered.Contains(map)) return null;
            if (run is CosmoFiendWarRun { Failed: false, Finished: true } fiend &&
                map is 291100339 or 291100364 && fiend.CompletedAt(map) && fiend.Credited(map,(uint)character))
            {
                awards.Add(7003);
                if (fiend.BaseDefended) awards.Add(7004);
                // Raid phase 0, condition 11. Merely entering either area
                // does not destroy it. Count at the final receipt only.
                if (!fiend.Cleared.Contains(291100349) && !fiend.Cleared.Contains(291100351))
                    awards.Add(7005);
                if (!paidCoins.Contains(map)) awards.Add(7008);
            }
            if (run is PreyRun { Failed: false } prey && prey.Cleared.Contains(map) && prey.Credited(map,(uint)character))
            {
                if (PreyRun.Sanctuaries.Contains(map)) awards.Add(8920);
                if (map == 5003 && prey.Finished && prey.RaidComplete &&
                    PreyRun.Sanctuaries.All(prey.Cleared.Contains) &&
                    prey.ClearedP2BossByChar.Contains((uint)character))
                {
                    awards.Add(8919);
                    // The first three placed defences are not tower reinforcements.
                    if (prey.InterceptGoal((uint)character)) awards.Add(8921);
                    awards.Add(8922);
                    // The phase-two Grand Garden is not the phase-one courtyards.
                    if (!prey.Cleared.Contains(5002)) awards.Add(8923);
                    if (!died && !s.PlayerDead) awards.Add(8924);
                }
            }
            if (run is SiroccoRun si && si.CompletedAt(map) &&
                map is >=100000269 and <=100000271 or >=100000367 and <=100000369)
            {
                awards.Add(8728);
                if (commander && s.Anton==leadingRaid &&
                    (leadingRaid?.CharacterId==character || soloParty!=0 && leadingRaid==null && LeadsSiroccoParty(s,si)))
                    awards.Add(8729);
                if (ledParty!=0 && ledParty==s.PartyId && LeadsSiroccoParty(s,si)) awards.Add(8730);
                // These two conditions concern the shared attack, not just this party.
                if (!si.Cleared.Overlaps([100000243,100000244,100000355,100000356])) awards.Add(8731);
                if (!si.Cleared.Overlaps([100000274,100000372])) awards.Add(8732);
                if (!died && !s.PlayerDead) awards.Add(8733);
            }
            if (run is OzmaRun { Failed: false } ozma && ozma.Cleared.Contains(map))
            {
                if (OzmaBosses.Contains(map)) awards.Add(7032);
                if (map == 100000612 && EpicQuests.RaidResult.From(s).Raid == 7 &&
                    ozma.Cleared.Contains(100000610) && ozma.Cleared.Contains(100000611) &&
                    ozma.Cleared.Contains(100000608))
                {
                    if (entered.Any(OzmaRun.Phase1Dungeons.Contains) &&
                        !entered.Contains(100000593) && !entered.Contains(100000605)) awards.Add(7028);
                    if (ozma.ChaosLevel >= 2 && OzmaRun.Phase1Chaos.Count(ozma.Cleared.Contains) >= 2)
                        awards.Add(7029);
                    awards.Add(7030);
                    if (commander && (s.Anton?.CharacterId == character || soloParty!=0 && s.Anton==null)) awards.Add(7031);
                    if (paidCoins.Count == 0) awards.Add(7033);
                }
            }
        }
        return awards.Count > 0 ? new Credit(character, map, stamp, awards.ToArray()) : null;
    }

    // [clear a dungeon] 7032 explicitly omits the three access maps.
    private static readonly HashSet<uint> OzmaBosses = [100000593, 100000594, 100000595, 100000596, 100000598, 100000599, 100000600, 100000601, 100000603, 100000604, 100000605, 100000606, 100000607, 100000608, 100000609, 100000610, 100000611, 100000612];
}
