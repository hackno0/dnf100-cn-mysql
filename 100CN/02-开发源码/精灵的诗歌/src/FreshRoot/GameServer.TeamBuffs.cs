#nullable enable
using System;
using System.IO;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Threading.Tasks;

namespace FreshRoot;

public sealed partial class GameServer
{
    private sealed record TeamBenefit(int Leader,string Account,int Set,int Buff,long Revision);
    private sealed class BuffView
    {
        internal int Character=-1;
        internal TeamBenefit? Party,Raid;
        internal TeamBenefit? LoadedParty;
        internal long LoadedEntry;
        internal long NextRefresh;
    }
    private readonly ConditionalWeakTable<GameSession,BuffView> _buffViews=new();

    private static TeamBenefit Benefit(CharRow owner,Ring ring) =>
        new(owner.Id,owner.AccountId,ring.Set,ring.Effect.Buff,ring.Revision);

    private TeamBenefit? PartyBenefit(GameSession viewer,bool awaitingMap)
    {
        if(viewer.SpecialRunKind is not (6 or 11) || viewer.SpecialRunPartyId!=viewer.PartyId ||
            viewer.Selected is not {} participant || !CurrentPlayer(viewer))return null;
        uint dungeon;
        GameSession[] members;
        if(viewer.SpecialRunKind==6 && viewer.Oculus is {} eye)
        {
            dungeon=eye.Rules.Dungeon;
            if(eye.Expired(DateTimeOffset.UtcNow) || eye.Completed ||
                !CharStore.OculusPaid(participant,eye,open:true))return null;
            members=SpecialMembers(viewer);
            if(members.Any(m=>!ReferenceEquals(m.Oculus,eye) || m.SpecialRunKind!=6 ||
                m.Selected is not {} r || !CharStore.OculusPaid(r,eye,open:true)))return null;
        }
        else if(viewer.SpecialRunKind==11 && viewer.BlackCrow is {} run &&
                run.EntryDungeon is BlackCrowRun.Solo or BlackCrowRun.Weekly)
        {
            dungeon=run.EntryDungeon;
            if(!run.InTime(DateTimeOffset.UtcNow) || !CharStore.CrowPaid(participant,run,open:true))return null;
            members=CrowMembers(viewer,run);
            if(members.Any(m=>!ReferenceEquals(m.BlackCrow,run) || m.SpecialRunKind!=11 ||
                m.Selected is not {} r || !CharStore.CrowPaid(r,run,open:true)))return null;
        }
        else return null;
        if(!awaitingMap && viewer.DungeonId!=dungeon || members.Length==0 ||
            members.Length!=viewer.SpecialRunMembers || !members.Contains(viewer)) return null;
        var leader=members[0];
        if(leader.Selected is not {} owner || CurrentElfRing(leader) is not {Remaining:>0} ring ||
            ring.Effect.Target!="party" || ring.Effect.Kind!="dungeon_end" ||
            !JewelDungeonBonus(leader,dungeon,ring.Set)) return null;
        if(viewer.SpecialRunKind==6 && ring is {Set:40,Effect.Buff:1381} ||
           viewer.SpecialRunKind==11 && ring is {Set:32,Effect.Buff:1382})return Benefit(owner,ring);
        if(ring is {Set:30,Effect.Buff:1387} && viewer.SpecialRunKind==11 &&
            viewer.BlackCrow?.SameJewel(owner.AccountId,owner.Id,ring.Revision)==true)
            return Benefit(owner,ring);
        return null;
    }

    private TeamBenefit? RaidBenefit(GameSession viewer,bool camp=false,bool flight=false)
    {
        if(viewer.SpecialRunKind is not (8 or 9 or 10) || viewer.Selected is not {} row ||
            !CurrentPlayer(viewer) || ActiveAdmission(viewer) is not {Paid:>0} pass ||
            pass.Members.Length==0 || !pass.Members.Contains((row.Id,row.AccountId)) ||
            (!camp && !flight && !pass.Allows(viewer.DungeonId)) ||
            (flight && viewer.SpecialRunKind!=9) ||
            (camp && (viewer.SpecialRunKind!=8 || viewer.Phase!="Town" || viewer.DungeonId!=0)))return null;
        var first=pass.Members[0];
        if(!_online.TryGetValue(first.Id,out var leader) || leader.GamePort!=viewer.GamePort ||
            leader.Account!=first.Owner || leader.Selected is not {} owner || owner.Id!=first.Id ||
            leader.SpecialRunKind!=viewer.SpecialRunKind || !ReferenceEquals(ActiveAdmission(leader),pass) ||
            leader.Anton is {} squad && squad.CharacterId!=first.Id ||
            CurrentElfRing(leader) is not {Remaining:>0} ring ||
            ring.Effect.Kind!="raid_clear" || ring.Effect.Target!="raid")return null;
        int raid=viewer.SpecialRunKind switch
        {
            9 when viewer.Prey is {Failed:false,Finished:false} bird &&
                (flight ? bird.Path : PreyRun.PathFor(viewer.DungeonId)) is PreyRun.Route.Raid or PreyRun.Route.Guide &&
                ring is {Set:28,Effect.Buff:1383} => 3,
            10 when viewer.Sirocco is {Failed:false,Finished:false} &&
                ring is {Set:25,Effect.Buff:1384} or {Set:37,Effect.Buff:1386} => 6,
            8 when viewer.Ozma is {Failed:false,Finished:false} &&
                ring is {Set:39,Effect.Buff:1385} or {Set:44,Effect.Buff:1391} => 7,
            _=>0
        };
        return raid>0 && ring.Effect.Raids.Contains(raid)?Benefit(owner,ring):null;
    }

    // N2164/N2165 replace their own complete lists. Each group has a single
    // eligible leader with one active recipe. Personal stones remain on gear.
    private static byte[] BuffList(TeamBenefit? benefit)
    {
        if(benefit==null)return new byte[]{0};
        var b=new byte[5]{1,0,0,0,0};
        BitConverter.GetBytes(benefit.Buff).CopyTo(b,1);
        return b;
    }

    private async Task PublishTeamBuffsAsync(Stream stream,GameSession s,bool entering=false,bool waiting=false)
    {
        bool battle=s.Phase is "Dungeon" or "DungeonSelect";
        if(!waiting && (!battle || s.SpecialRunKind is not (6 or 8 or 9 or 10 or 11)) &&
            !_buffViews.TryGetValue(s,out _))return;
        var view=_buffViews.GetOrCreateValue(s);
        var party=waiting || battle ? PartyBenefit(s,waiting) : null;
        var raid=battle ? RaidBenefit(s) : null;
        bool changed=view.Character!=s.Selected?.Id;
        if(entering || changed || !battle)
        {
            view.LoadedParty=null;
            view.LoadedEntry=0;
        }
        if(view.Party!=party || (entering || changed) && party!=null)
        {
            await SendAsync(stream,s,0,2164,BuffList(party),"party-benefits2164");
            view.Party=party;
        }
        if(view.Raid!=raid || (entering || changed) && raid!=null)
        {
            await SendAsync(stream,s,0,2165,BuffList(raid),"raid-benefits2165");
            view.Raid=raid;
        }
        view.Character=s.Selected?.Id??-1;
        view.NextRefresh=Environment.TickCount64+1000;
        if(!battle && !waiting)_buffViews.Remove(s);
    }

    private void NoteTeamBuffsLoaded(GameSession s)
    {
        if(!_buffViews.TryGetValue(s,out var view) || s.Selected?.Id!=view.Character ||
            s.Phase!="Dungeon" || s.DungeonEnteredAt==default || s.SettlementStarted)return;
        if(view.Party is {} party && party==PartyBenefit(s,false))
        {
            view.LoadedParty=party;
            view.LoadedEntry=s.DungeonEnteredAt.UtcTicks;
        }
        if(view.Raid is {Set:25 or 37} active && s.Sirocco is {Failed:false,Finished:false} &&
            active==RaidBenefit(s) && ActiveAdmission(s) is {} pass)
            _appliedRaidJewels.GetValue(pass,_=>new(active.Leader,active.Account,active.Set,active.Revision));
    }

    private bool AppliedPartyBenefit(GameSession s,Ring ring) =>
        s.Selected is {} wearer && _buffViews.TryGetValue(s,out var view) &&
        view.LoadedEntry==s.DungeonEnteredAt.UtcTicks && view.LoadedParty==Benefit(wearer,ring);
}
