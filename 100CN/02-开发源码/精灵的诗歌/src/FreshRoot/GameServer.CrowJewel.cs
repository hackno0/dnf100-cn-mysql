#nullable enable
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;

namespace FreshRoot;

public sealed partial class GameServer
{
    private static bool CrowVisitInstalled() =>
        ModCatalog.HasRepair("jewel-crow-monster-v1") &&
        ModCatalog.HasRepair("jewel-crow-effect-v1");
    private static bool CrowJewelInstalled() => HasJewelResources03() && CrowVisitInstalled();

    private GameSession[] CrowMembers(GameSession member,BlackCrowRun run) =>
        member.PartyId==0 && member.SpecialRunMembers==1 &&
            (BlackCrowRun.IsSoloDungeon(run.EntryDungeon) || BlackCrowRun.IsWeeklyDungeon(run.EntryDungeon))
            ? [member] : SpecialMembers(member);

    // Called only on the actual leader after charge. Never use a local
    // member's ring to replace an absent leader or a solo-mode imitation.
    private void BindCrowJewel(GameSession leader, BlackCrowRun run)
    {
        if(!CrowJewelInstalled() || leader.SpecialRunKind!=11 || !ReferenceEquals(leader.BlackCrow,run) ||
           (leader.PartyId==0 && leader.SpecialRunMembers!=1) || leader.SpecialRunPartyId!=leader.PartyId ||
           leader.Selected is not {} row || run.EntryDungeon is not (BlackCrowRun.Weekly or BlackCrowRun.Solo) ||
           !CharStore.CrowPaid(row,run,open:true) ||
           CurrentElfRing(leader) is not {Set:30,Effect.Buff:1387,Remaining:>0} ring ||
           !ring.Gems.OrderBy(x=>x).SequenceEqual(new[]{2,4,5}) ||
           !JewelDungeonBonus(leader,run.EntryDungeon,30))return;
        var members=CrowMembers(leader,run);
        if (members.Length!=leader.SpecialRunMembers || members.Length==0 || members[0]!=leader ||
            members.Any(p=>p.Selected is not {} wearer || !ReferenceEquals(p.BlackCrow,run) ||
                FollowerGear(wearer,CurrentElfRing(p))==null)) return;
        run.BindJewel(row.AccountId,row.Id,ring.Revision);
    }

    private bool ActiveCrowJewel(GameSession member,BlackCrowRun run)
    {
        var members=CrowMembers(member,run);
        if(members.Length==0 || members.Length!=member.SpecialRunMembers ||
           !members.Contains(member) || members.Any(p=>p.SpecialRunPartyId!=member.PartyId ||
             p.SpecialRunKind!=11 || p.DungeonId!=run.EntryDungeon || !ReferenceEquals(p.BlackCrow,run) ||
             p.Selected is not {} row || !CharStore.CrowPaid(row,run,open:true) ||
             FollowerGear(row,CurrentElfRing(p))==null))return false;
        var leader=members[0];
        return leader.Selected is {} owner &&
            CurrentElfRing(leader) is {Set:30,Effect.Buff:1387,Remaining:>0} ring &&
            run.SameJewel(owner.AccountId,owner.Id,ring.Revision) &&
            JewelDungeonBonus(leader,run.EntryDungeon,30);
    }

    private (ushort Actor,uint Code,byte Level,ushort Anchor)? CrowVisitFor(
        GameSession member,uint map,HashSet<uint>? killed)
    {
        if (member.SpecialRunKind!=11 || member.BlackCrow is not {} run ||
            member.MapId!=map || member.SettlementStarted || member.SettlementPublished ||
            member.DungeonId!=run.EntryDungeon || member.Selected is not {} row ||
            !(BlackCrowRun.IsInvasionCandidateMap(map)||BlackCrowRun.IsApcRescueMap(map)) ||
            !CrowVisitInstalled() || !CurrentPlayer(member) || !CharStore.CrowPaid(row,run,open:true))
            return null;
        var data=run.PrepareVisit(map,ActiveCrowJewel(member,run),killed);
        if(data==null || killed?.Contains(data.Actor)==true)return null;
        return (data.Actor,data.BattleCode,data.Level,data.Anchor);
    }

    // C39 and C45 must see the same room as N29, including an already
    // announced invader when another member has just completed a kill.
    private static (ushort,uint,byte,byte,byte,byte)[]? CrowVisitActors(GameSession s)
    {
        if(s.SpecialRunKind!=11 || s.BlackCrow?.Encounter(s.MapId) is not {} visit)return null;
        return Packets.BaseRoomMonsters(s.MapId).Append(
            (visit.Actor,visit.Code,visit.Level,(byte)0,(byte)0,(byte)255)).ToArray();
    }

    private bool AppliedCrowJewel(GameSession s,Ring ring) =>
        s.SpecialRunKind==11 && s.Selected is {} row && s.BlackCrow is {} run &&
        ring.Set==30 && ring.Effect.Buff==1387 && run.SameJewel(row.AccountId,row.Id,ring.Revision) &&
        run.UsedInvasionBonus() && BlackCrowRun.BossDefeated(s) && CharStore.CrowPaid(row,run);

    private JewelLayer03? CrowFollowerLayer(GameSession s,Ring? ring)
    {
        if (s.SpecialRunKind!=11 || s.BlackCrow is not {FollowerBuffs:1} run ||
            s.Phase is not ("Dungeon" or "DungeonSelect") || s.SettlementStarted ||
            s.DungeonId!=run.EntryDungeon || s.Selected is not {} row ||
            !CrowVisitInstalled() || !CurrentPlayer(s) || !CharStore.CrowPaid(row,run,open:true)) return null;
        return FollowerGear(row,ring);
    }

    private static JewelLayer03? FollowerGear(CharRow row,Ring? ring)
    {
        if (JewelLayerFor03(row) is not {} main) return null;
        // BDE uses only the D critical-hit overlay. A teammate wearing another
        // combination keeps that layer unchanged on its original slot.
        return ring==null || JewelLayerCode03(ring)==4
            ? main : ChooseJewelGear03(row,main.Key).Layer;
    }

    // One possible extra follower per maze. The first original bonus is 3%.
    // This changes the outgoing combat profile, never the saved enchantment.
    private void ApplyCrowFollowerBonus(GameSession s,Ring? ring,
        IReadOnlyList<(int EquipSlot,uint ItemId)> equipment,Dictionary<int,CharStore.CraftState> craft)
    {
        if (CrowFollowerLayer(s,ring) is not {} layer || s.Selected is not {} row ||
            !equipment.Any(e=>65536+e.EquipSlot==layer.Key && e.ItemId==layer.Item)) return;
        var old=craft.GetValueOrDefault(layer.Key)??new CharStore.CraftState(layer.Item);
        bool crit=ring!=null && JewelLayerCode03(ring)==4;
        if (old.Item!=layer.Item || old.EnchantStage!=layer.Stage ||
            old.EnchantCard!=(crit ? JewelOverlayId03(layer,4) : layer.Original)) return;
        uint card=checked((uint)(490850125+2*layer.Group+(crit?1:0)));
        craft[layer.Key]=old with {EnchantCard=card};
        var clock=Clock03(s,row.Id);
        var view=clock.BattleJewel??new JewelView03(s.DungeonEnteredAt.UtcTicks,0);
        clock.BattleJewel=view with {Follower=layer};
    }

    private async Task RecordCrowDefeatAsync(GameSession s,BlackCrowRun run,ushort actor,uint code)
    {
        if (code==109012126 || !CurrentPlayer(s) || s.SettlementStarted ||
            s.DungeonId!=run.EntryDungeon || !CharStore.CrowPaid(s.Selected,run,open:true)) return;
        // An attempted room is owned by the visit, including the no-visitor roll.
        // A resident or a second member's report must not roll another stage.
        if (!run.RecordVisitKill(s.MapId,actor,code,out bool advanced,out int buff))
            advanced=run.TryRecordEmpowerment(s.MapId,code);
        if (!advanced && buff==0) return;
        var members=CrowMembers(s,run).Where(p=>ReferenceEquals(p.BlackCrow,run) &&
            p.DungeonId==run.EntryDungeon && p.MapId==s.MapId && p.Phase=="Dungeon" &&
            p.SpecialRunKind==11 && p.Stream!=null && CurrentPlayer(p) &&
            CharStore.CrowPaid(p.Selected,run,open:true)).ToArray();
        if (advanced)
        {
            var state=BuildBlackCrowState2002(run,2);
            foreach (var member in members)
                await SendToSessionAsync(member,0,2002,state,"blackcrow-empower2002");
        }
        if (buff==1)
        {
            foreach (var owner in members)
            {
                var profile=DungeonUserInfo549For(owner);
                foreach (var viewer in members)
                    await SendToSessionAsync(viewer,0,2,profile,"blackcrow-follower-bonus2");
            }
        }
        _log.Write($"blackcrow-defeat map={s.MapId} actor={actor} monster={code} stage={run.RewardStage} followers={run.FollowerBuffs}");
    }
}
