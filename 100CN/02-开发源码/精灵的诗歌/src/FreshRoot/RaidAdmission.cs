#nullable enable annotations
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json.Nodes;
using System.Threading.Tasks;

namespace FreshRoot;

[Flags]
internal enum RaidPath
{
    None=0, SiroccoNormal=1, SiroccoHard=2, SiroccoGuide=4, SiroccoSquad=8,
    OzmaNormal=16, OzmaGuide=32, OzmaSquad=64,
    PreyRaid=128, PreyGuide=256, PreyNormal=512,
    FiendWarRaid=1024, FiendWarGuide=2048, FiendWarSolo=4096
}

// The existing start command does not identify the selected mode reliably.
// Form the roster first. Charge once when its first actual map identifies the price.
internal sealed partial class RaidAdmission
{
    private sealed record Price(RaidPath Paths,long Item,int MaxMembers);
    private static readonly Price[] Prices =
    {
        new(RaidPath.SiroccoNormal,10316036,SiroccoDungeons.MemberMax),
        new(RaidPath.SiroccoHard,490018323,SiroccoDungeons.MemberMax),
        new(RaidPath.SiroccoGuide | RaidPath.SiroccoSquad,10316916,1),
        new(RaidPath.OzmaNormal,490021188,OzmaRun.MemberMax),
        new(RaidPath.OzmaGuide | RaidPath.OzmaSquad,490021190,1),
        new(RaidPath.PreyRaid | RaidPath.PreyNormal,PreyRun.EntryCostItem,PreyRun.MemberMax),
        new(RaidPath.PreyGuide,PreyRun.EntryCostItemGuide,1),
        new(RaidPath.FiendWarRaid,CosmoFiendWarRun.EntryCostItem,CosmoFiendWarRun.MemberMax),
        new(RaidPath.FiendWarGuide,CosmoFiendWarRun.EntryCostItemGuide,1),
        new(RaidPath.FiendWarSolo,CosmoFiendWarRun.EntryCostItem,1)
    };

    internal sealed record Receipt(CharRow[] Rows,int[] Slots,long Item);
    internal readonly (int Id,string Owner)[] Members;
    internal RaidPath Paths { get; private set; }
    internal long Paid { get; private set; }
    private RaidAdmission(CharRow[] rows,RaidPath paths)
    {
        Members=rows.Select(c=>(c.Id,c.AccountId)).ToArray();
        Paths=paths;
    }

    internal static byte KindOf(long item) => item switch
    {
        490021188 or 490021190 => 8,
        PreyRun.EntryCostItem or PreyRun.EntryCostItemGuide => 9,
        10316036 or 490018323 or 10316916 => 10,
        CosmoFiendWarRun.EntryCostItem or CosmoFiendWarRun.EntryCostItemGuide => 12,
        _ => 0
    };

    internal static long CountFor(CharRow row,byte kind,long paid=0) =>
        CharStore.GetInventory(row).Where(i=>kind!=0 && KindOf(i.ItemId)==kind &&
            (paid==0 || i.ItemId==paid) && !CharStore.LockedInBag(row,i.Slot)).Sum(i=>i.Count);

    internal static long CountTickets(CharRow row,bool sirocco,long paid=0) =>
        CountFor(row,sirocco ? (byte)10 : (byte)8,paid);

    internal static RaidAdmission? Prepare(CharRow[] rows,bool sirocco,DateTimeOffset now) =>
        ForRaid(rows,sirocco ? (byte)10 : (byte)8,now);

    internal static RaidAdmission? ForRaid(CharRow[] rows,byte kind,DateTimeOffset now)
    {
        if (rows.Length==0 || rows.Any(r=>r==null || r.Id<=0 || string.IsNullOrEmpty(r.AccountId)) ||
            rows.Select(r=>r.Id).Distinct().Count()!=rows.Length) return null;
        RaidPath paths=RaidPath.None;
        foreach (var price in Prices)
        {
            if (KindOf(price.Item)!=kind || rows.Length>price.MaxMembers) continue;
            if (rows.All(row=>CharStore.PlanRaidTicket(row,price.Item,now,out _)!=null)) paths|=price.Paths;
        }
        return paths==RaidPath.None ? null : new RaidAdmission(rows,paths);
    }

    private RaidPath Options(uint dungeon)
    {
        if (Maps.TryGetValue(dungeon,out var map)) return Paths & (Paid==0 ? map.Starts : map.Modes);
        RaidPath route = PreyRun.PathFor(dungeon) switch
        {
            PreyRun.Route.Raid => RaidPath.PreyRaid,
            PreyRun.Route.Guide => RaidPath.PreyGuide,
            PreyRun.Route.Normal => RaidPath.PreyNormal,
            _ when CosmoFiendWarRun.IsRaidMap(dungeon) => RaidPath.FiendWarRaid,
            _ when CosmoFiendWarRun.IsGuideMap(dungeon) => RaidPath.FiendWarGuide,
            _ when CosmoFiendWarRun.IsSoloMap(dungeon) => RaidPath.FiendWarSolo,
            _ => RaidPath.None
        };
        if (Paid==0 && (PreyRun.IsPhase2(dungeon) ||
            CosmoFiendWarRun.IsRaidMap(dungeon) && !CosmoFiendWarRun.StartReachable(dungeon) ||
            CosmoFiendWarRun.IsGuideMap(dungeon) && dungeon!=5350)) return RaidPath.None;
        return Paths & route;
    }

    internal bool Allows(uint dungeon)
    {
        var options=Options(dungeon);
        // An ambiguous shared room must never select the more expensive ticket by accident.
        return options!=RaidPath.None && Prices.Count(p=>(p.Paths & options)!=0)==1;
    }

    // Payment needs the original live roster. Later selections only need
    // the participating subgroup. An unrelated disconnected group cannot
    // keep a paid group from advancing to the next room.
    internal bool Follow(uint dungeon)
    {
        if (Paid==0 || !Allows(dungeon)) return false;
        Paths=Options(dungeon);
        return true;
    }

    // Called inside the party gate. A failed write does not select a mode.
    internal bool Enter(CharStore store,CharRow[] rows,uint dungeon,DateTimeOffset now,out Receipt? receipt)
    {
        receipt=null;
        if (!Allows(dungeon) || rows.Length!=Members.Length ||
            rows.Where((r,i)=>r==null || Members[i]!=(r.Id,r.AccountId)).Any()) return false;
        var paths=Options(dungeon);
        if (Paid==0)
        {
            long item=Prices.Single(p=>(p.Paths & paths)!=0).Item;
            receipt=store.PayRaidTickets(rows,item,now);
            if (receipt==null) return false;
            Paid=item;
        }
        Paths=paths;
        return true;
    }
}

public sealed partial class CharStore
{
    internal static bool SiroccoHardUsed(JsonObject root,DateTimeOffset now) =>
        root["sirocco_hard_clear_week"] is JsonValue stamp &&
        stamp.TryGetValue<string>(out var week) && week==PreyWeek(now);

    internal static string? PlanRaidTicket(CharRow row,long item,DateTimeOffset now,out int slot)
    {
        slot=-1;
        if (!RaidTicket(item)) return null;
        byte kind=RaidAdmission.KindOf(item);
        int minimum=kind switch { 8=>OzmaRun.MinLevel, 9=>PreyRun.MinLevel,
            10=>SiroccoDungeons.MinLevel, 12=>CosmoFiendWarRun.MinLevel, _=>int.MaxValue };
        if (row.Level<minimum) return null;
        string state=NormalizeDungeonCountsState(row.StateJson,now,out var counts);
        var root=JsonNode.Parse(state)!.AsObject();
        if (kind==9)
        {
            if (counts.PreyDaily>=PreyRun.DailyEntryCap || counts.PreyWeekly>=PreyRun.WeeklyEntryCap) return null;
            root["prey_daily"]=counts.PreyDaily+1;
            root["prey_weekly"]=counts.PreyWeekly+1;
        }
        else if (kind==12)
        {
            if (counts.CosmoFiendDaily>=CosmoFiendWarRun.DailyEntryCap ||
                counts.CosmoFiendWeekly>=CosmoFiendWarRun.WeeklyClearCap) return null;
            root["cosmofiend_daily"]=counts.CosmoFiendDaily+1;
        }
        else if (kind==10)
        {
            if (counts.SiroccoRaidDaily>=SiroccoDungeons.DailyEntryCap ||
                counts.SiroccoRaidWeekly>=SiroccoDungeons.WeeklyClearCap ||
                (item==490018323 && SiroccoHardUsed(root,now))) return null;
            root["sirocco_raid_daily"]=counts.SiroccoRaidDaily+1;
        }
        else
        {
            if (counts.OzmaDaily>=OzmaRun.DailyEntryCap || counts.OzmaWeekly>=OzmaRun.WeeklyClearCap) return null;
            root["ozma_daily"]=counts.OzmaDaily+1;
        }
        if (GmPanelRates.FreeTickets) return root.ToJsonString();
        var bag=GetInventory(row);
        var ticket=bag.Where(i=>i.ItemId==item && i.Count>=1 && i.Slot>=3 && i.Slot<=ushort.MaxValue &&
            !LockedForCraft(root,i.Slot)).OrderBy(i=>i.Slot).FirstOrDefault();
        if (ticket.ItemId==0 || bag.Count(i=>i.Slot==ticket.Slot)!=1 ||
            !ConsumeCraft(bag,ticket.Slot,item,1)) return null;
        slot=ticket.Slot;
        if (ticket.Count==1 && !ClearBagPosition(root,row,slot,false)) return null;
        string next=WithInventory(root.ToJsonString(),bag);
        var saved=row with {StateJson=next};
        return GetInventory(saved).OrderBy(i=>i.Slot).SequenceEqual(bag.OrderBy(i=>i.Slot)) ? next : null;
    }

    internal RaidAdmission.Receipt? PayRaidTickets(CharRow[] rows,long item,DateTimeOffset now)
    {
        if (rows.Length==0 || rows.Select(r=>r.Id).Distinct().Count()!=rows.Length) return null;
        var slots=new int[rows.Length];
        var plans=new string[rows.Length];
        for (int i=0;i<rows.Length;i++)
        {
            var next=PlanRaidTicket(rows[i],item,now,out slots[i]);
            if (next==null) return null;
            plans[i]=next;
        }
        var result=CommitSpecialParty(rows,plans);
        return result==null ? null : new(result,slots,item);
    }
}

public sealed partial class GameServer
{
    private static RaidAdmission? ActiveAdmission(GameSession s) => s.SpecialRunKind switch
    {
        8 => s.Ozma?.Admission,
        9 => s.Prey?.Admission,
        10 => s.Sirocco?.Admission,
        12 => s.CosmoFiend?.Admission,
        _ => null
    };

    private RaidAdmission? PrepareRaid(GameSession[] party,bool sirocco,DateTimeOffset now)
    {
        if (party.Any(p=>!CurrentPlayer(p) || p.Phase!="Town" || p.SpecialRunKind!=0 ||
            p.Ozma!=null || p.Sirocco!=null || p.Prey!=null || p.CosmoFiend!=null)) return null;
        return RaidAdmission.Prepare(party.Select(p=>p.Selected).ToArray(),sirocco,now);
    }

    private RaidAdmission? PrepareClassicRaid(GameSession[] party,byte kind,DateTimeOffset now)
    {
        if (party.Any(p=>!CurrentPlayer(p) || p.Phase!="Town" || p.SpecialRunKind!=0 ||
            p.Ozma!=null || p.Sirocco!=null || p.Prey!=null || p.CosmoFiend!=null)) return null;
        return RaidAdmission.ForRaid(party.Select(p=>p.Selected).ToArray(),kind,now);
    }

    private async Task<bool> PaySelectedRaidAsync(GameSession s,uint dungeon)
    {
        // RouteSpecialPartyAsync holds this gate while forwarding the same selection to teammates.
        bool ownGate=_specialDispatch.Value!=s;
        if (ownGate) await _partyGate.WaitAsync();
        try
        {
            var admission=ActiveAdmission(s);
            if (admission==null || !CurrentPlayer(s) || !admission.Allows(dungeon) ||
                !admission.Members.Contains((s.Selected.Id,s.Account))) return false;
            if (admission.Paid!=0) return admission.Follow(dungeon);
            var peers=new GameSession[admission.Members.Length];
            for (int i=0;i<peers.Length;i++)
            {
                var member=admission.Members[i];
                if (!_online.TryGetValue(member.Id,out var peer) || !CurrentPlayer(peer) ||
                    peer.Account!=member.Owner || ActiveAdmission(peer)!=admission ||
                    peer.GamePort!=s.GamePort || (admission.Paid==0 && peer.Phase!="Town")) return false;
                peers[i]=peer;
            }
            if (!admission.Enter(_store,peers.Select(p=>p.Selected).ToArray(),dungeon,
                DateTimeOffset.UtcNow,out var receipt)) return false;
            if (receipt==null) return true;
            // Publish every in-memory row before the first network write.
            for (int i=0;i<peers.Length;i++) ApplyTicketRow(peers[i],receipt.Rows[i]);
            for (int i=0;i<peers.Length;i++)
            {
                var p=peers[i];
                if (receipt.Slots[i]>=0)
                {
                    ushort slot=checked((ushort)receipt.Slots[i]);
                    var stack=CharStore.GetInventory(p.Selected).SingleOrDefault(i=>i.Slot==slot);
                    await SendAsync(p.Stream,p,0,14,Packets.UpdateItem14(slot,stack.Count>0?stack.ItemId:uint.MaxValue,stack.Count),"raid-entry-ticket14");
                }
                var left=RaidAdmission.CountFor(p.Selected,p.SpecialRunKind,receipt.Item);
                byte[] balance=p.SpecialRunKind switch
                {
                    9=>PreyRun.CostPacket((ushort)p.Selected.Id,true,left),
                    10=>SiroccoRun.CostPacket((ushort)p.Selected.Id,true,left),
                    12=>CosmoFiendWarRun.CostPacket((ushort)p.Selected.Id,true,left),
                    _=>OzmaRun.CostPacket((ushort)p.Selected.Id,true,left)
                };
                await SendAsync(p.Stream,p,0,585,balance,"raid-entry-paid585");
                await SendDungeonCountsAsync(p.Stream,p);
            }
            return true;
        }
        finally { if (ownGate) _partyGate.Release(); }
    }
}
