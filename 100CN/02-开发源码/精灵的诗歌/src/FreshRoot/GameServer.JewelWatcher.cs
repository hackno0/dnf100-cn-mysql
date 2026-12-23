#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Text.Json.Nodes;
using System.Threading.Tasks;

namespace FreshRoot;

internal static class JewelWatcherTable
{
    // thewatcherofcrack.etc: basic / reward. Keep the original order (266 before 265).
    private static readonly (uint Code,int Weight)[] Crack =
    [
        (109013261,150000), (109013271,5500)
    ];
    private static readonly (uint Code,int Weight)[] End =
    [
        (109013266,10500), (109013265,10500), (109013267,10500),
        (109013268,10500), (109013269,10500), (109013271,5500)
    ];

    // The five entries have 10500 each. The game's 100% Sirocco potion
    // adds 189500 each. 5 * (10500 + 189500) = 1000000.
    internal static uint Draw(uint dungeon,int buff,WatcherPursuit? potion,int ticket)
    {
        if (!WatcherDungeons.Handles(dungeon)) return 0;
        var rows=dungeon==CharStore.WatcherDungeon ? Crack : End;
        int bonus=(dungeon,buff) switch
        {
            (CharStore.WatcherDungeon,1369)=>30000,
            (CharStore.EndDungeon,1380)=>15000,
            _=>0
        };
        // 斯宾塞不属于两种追击目标。药水仅加本版指定种类的基础权重，
        // 宝戒加数另算。命中、未命中共用同一张票，不能分两次抽取。
        if (potion is {Certain:true,Dungeon:CharStore.WatcherDungeon})
            return ticket<GmPanelRates.Scale(1_000_000,GmPanelRates.Epic,1_000_000) ? 109013261u : 0;
        // A single slot holds one enemy. Reserve the rare encounter first
        // when both multipliers together would exceed the shared pool.
        if (GmPanelRates.Epic!=100 || GmPanelRates.Mythic!=100)
        {
            const int total=1_000_000;
            int myth=GmPanelRates.Scale(rows[^1].Weight+bonus,GmPanelRates.Mythic,total);
            int n=rows.Length-1;
            int normal=rows[0].Weight*(potion?.Dungeon==dungeon?2:1)+bonus;
            int epic=GmPanelRates.Scale(normal*n,GmPanelRates.Epic,total-myth);
            if (ticket<epic) return rows[(int)((long)ticket*n/epic)].Code;
            return ticket<epic+myth ? 109013271u : 0;
        }
        foreach (var (code,weight) in rows)
        {
            int extra=potion?.Dungeon==dungeon && code!=109013271 ? weight : 0;
            int chance=weight+bonus+extra;
            if (ticket<chance) return code;
            ticket-=chance;
        }
        return 0;
    }
    // These are *new* zero-based placement indexes in jewel-watcher-room-v1.
    // They never replace a native enemy, the dummy boss or a phase trigger.
    internal static int Slot(uint dungeon,uint map,uint code) => (dungeon,map,code) switch
    {
        (CharStore.WatcherDungeon,100003443 or 100003444 or 100003445,109013261 or 109013271)=>19,
        (CharStore.WatcherDungeon,100003452,109013261 or 109013271)=>2,
        (CharStore.EndDungeon,100003473 or 100003503,109013265 or 109013266 or 109013267 or 109013271)=>2,
        (CharStore.EndDungeon,100003473 or 100003503,109013268 or 109013269)=>3,
        _=>-1
    };
}

public static partial class DungeonRewards
{
    // helldropepicitemtable.etc area 120 lists 3..7. Each source row
    // has four entries of weight 12500. Match monster identity, not the
    // encounter row order: the latter lists the Gatekeeper before Lodos.
    private static long JewelSiroccoItem(long ring,long auxiliary,long pants) =>
        Random.Shared.Next(4) switch { 0=>10316033L, 1=>ring, 2=>auxiliary, _=>pants };

    internal static long JewelWatcherItem(uint monster)
    {
        switch (monster)
        {
            case 109013261:
            {
                // Same two Lv100 epic tables as the native Wisdom path.
                // The eight tradable products (120/8 = 78/1) occur once.
                // Do not roll a second Wisdom pillar, materials or card.
                var epic=WisdomPools.Value["2"];
                var products=WisdomPools.Value["1"];
                long ticket=Random.Shared.NextInt64(epic.Sum(x=>(long)x.Weight)+
                    products.Sum(x=>(long)x.Weight));
                foreach (var row in epic.Concat(products))
                {
                    if (ticket<row.Weight) return row.Id;
                    ticket-=row.Weight;
                }
                throw new InvalidDataException("Incomplete watcher epic pool");
            }
            case 109013271: return RollWisdomEquipment(mythic:true); // 120/2 = 78/3
            case 109013265: return JewelSiroccoItem(100322830,100345356,100140559);
            case 109013266: return JewelSiroccoItem(100322829,100345355,100130747);
            case 109013267: return JewelSiroccoItem(100322828,100345354,100120733);
            case 109013268: return JewelSiroccoItem(100322826,100345352,100100843);
            case 109013269: return JewelSiroccoItem(100322827,100345353,100110791);
            default: return 0;
        }
    }
}

public sealed partial class CharStore
{
    // Same paid-visit receipt as CreditWatcherKill. A guest is not a
    // static room actor and does not yield guardian points or stones.
    internal CharRow? CreditWatcherGuest(CharRow row,WatcherDungeons.Run run,
        uint map,ushort actor,uint monster)
    {
        int slot=JewelWatcherTable.Slot(run.Layout.Dungeon,map,monster);
        if (slot<0 || actor!=402+slot || map!=run.Layout.Boss ||
            !WatcherDungeons.Matches(row,run) ||
            Packets.TryGetRoomMonster(map,actor,out _,out _,out _)) return null;
        var root=JsonNode.Parse(row.StateJson)!.AsObject();
        if (root["watcher_visit"]?["credited"] is not JsonObject credited) return null;
        string key=map+"/"+actor;
        if (credited.ContainsKey(key)) return null;
        credited[key]=true;
        return CommitCharacterState(row,root.ToJsonString());
    }
}

public sealed partial class GameServer
{
    private static bool JewelWatcherInstalled() =>
        HasJewelResources03() && ModCatalog.HasRepair("jewel-watcher-room-v1");

    // One object per paid entry. A miss is cached too. A replacement
    // ring or a new Run never inherits a previous room's encounter.
    private sealed class WatcherGuest(uint monster,int slot,ushort anchor,int set,long revision)
    {
        internal readonly uint Monster=monster;
        internal readonly int Slot=slot;
        internal readonly ushort Actor=slot<0 ? (ushort)0 : checked((ushort)(402+slot)), Anchor=anchor;
        internal readonly int Set=set;
        internal readonly long Revision=revision;
        internal bool Rolled, Present, Defeated, ClearDeferred;
        internal WatcherGuest? Native;
        internal long? Prize;
    }
    private readonly ConditionalWeakTable<WatcherDungeons.Run,WatcherGuest> _watcherGuests=new();

    private static ushort WatcherAnchor(uint map)
    {
        uint guardian=map switch
        {
            100003443 or 100003444 or 100003445=>109013264,
            100003452=>109013263,
            100003473 or 100003503=>109013262,
            _=>0
        };
        if (guardian==0 || !ModCatalog.HasRepair("jewel-watcher-room-v1")) return 0;
        var rows=Packets.BaseRoomMonsters(map);
        if (rows.Length!=(guardian==109013264 ? 19 : 2)) return 0;
        return rows.FirstOrDefault(m=>m.Item2==guardian && m.Item4==0 &&
            !Packets.IsExtendedFriend(map,m.Item1)).Item1;
    }

    private static bool WatcherRoomReady(uint map) => WatcherAnchor(map)!=0;

    private void PrepareWatcherGuest(GameSession s,WatcherDungeons.Run run)
    {
        if (_store.PostgresUp || s.SpecialRunKind!=0 || s.Selected is not {} row ||
            s.WatcherRun!=run || !CurrentPlayer(s) || s.Account!=row.AccountId ||
            s.DungeonId!=run.Layout.Dungeon || s.ActiveDungeonRoute!=run.Layout ||
            !WatcherDungeons.Matches(row,run)) return;
        uint map=run.Layout.Boss;
        ushort anchor=WatcherAnchor(map);
        if (anchor==0) return;
        _watcherGuests.GetValue(run,_=>
        {
            int ticket=Random.Shared.Next(1_000_000);
            WatcherGuest Draw(int buff,int set,long revision)
            {
                uint monster=JewelWatcherTable.Draw(run.Layout.Dungeon,buff,run.Pursuit,ticket);
                return new WatcherGuest(monster,JewelWatcherTable.Slot(run.Layout.Dungeon,map,monster),
                    anchor,set,revision);
            }
            var native=Draw(0,0,0);
            if (run.Pursuit?.Certain==true || !JewelWatcherInstalled() ||
                CurrentElfRing(s) is not {Remaining:>0,Effect.Kind:"dungeon_end"} ring ||
                !JewelDungeonBonus(s,s.DungeonId,ring.Set)) return native;
            bool exact=(s.DungeonId,ring.Set,ring.Effect.Buff) switch
            {
                (CharStore.WatcherDungeon,21,1369)=>ring.Gems.OrderBy(x=>x).SequenceEqual(new[]{1,4,6}),
                (CharStore.EndDungeon,31,1380)=>ring.Gems.OrderBy(x=>x).SequenceEqual(new[]{2,4,6}),
                _=>false
            };
            if (!exact) return native;
            var boosted=Draw(ring.Effect.Buff,ring.Set,ring.Revision);
            boosted.Native=native;
            return boosted;
        });
    }
    private byte[] WatcherRoomWithGuest(GameSession s,uint map,HashSet<uint>? killed)
    {
        byte[] Ordinary()=>Packets.StartMap(map,523124044u,killed);
        if (s.WatcherRun is not {} run || !_watcherGuests.TryGetValue(run,out var guest) ||
            map!=run.Layout.Boss || s.MapId!=map || !WatcherDungeons.InRoom(s) ||
            guest.Defeated || s.SettlementStarted || s.SettlementPublished ||
            killed?.Contains(guest.Actor)==true || killed?.Contains(guest.Anchor)==true ||
            Packets.BaseRoomMonsters(map).Any(m=>m.Item1==guest.Actor)) return Ordinary();
        if (!guest.Rolled && guest.Native is {} native && (CurrentElfRing(s) is not {} ring ||
            ring.Revision!=guest.Revision || ring.Set!=guest.Set ||
            !JewelDungeonBonus(s,s.DungeonId,guest.Set)))
        {
            // 进领主房前加成被撤销，沿用同一张票的原始结果和已扣的药水效果。
            _watcherGuests.Remove(run);
            _watcherGuests.Add(run,native);
            guest=native;
        }
        guest.Rolled=true;
        if (guest.Slot<0) return Ordinary();
        var packet=Packets.StartMap(map,523124044u,killed,
            visitor:(guest.Actor,guest.Monster,135,guest.Anchor),watcherPlacement:(uint)guest.Slot);
        guest.Present=true;
        return packet;
    }

    // A qualifying missed roll also uses one clear. A different character's
    // replacement ring or a rejected entry must never pay for this visit.
    private bool AppliedWatcherBonus(GameSession s,Ring ring) =>
        s.WatcherRun is {} run && _watcherGuests.TryGetValue(run,out var guest) &&
        guest.Rolled && guest.Set==ring.Set && ring.Revision==guest.Revision &&
        (guest.Slot<0 || guest is { Present:true,Defeated:true }) && WatcherDungeons.Won(s);

    private bool WatcherGuestPending(GameSession s) =>
        s.WatcherRun is {} run && run.Layout.Boss==s.MapId && run.Layout.Dungeon==s.DungeonId &&
        _watcherGuests.TryGetValue(run,out var guest) && guest.Present && !guest.Defeated;

    // Called only after ALL ordinary N31 gates pass. When the guardian
    // dies last the existing branch runs completely unchanged.
    private bool DeferWatcherGuestClear(GameSession s)
    {
        if (s.WatcherRun is not {} run || !WatcherGuestPending(s) ||
            !_watcherGuests.TryGetValue(run,out var guest)) return false;
        guest.ClearDeferred=true;
        return true;
    }

    private async Task<bool> WatcherGuestDeathAsync(Stream stream,GameSession s,uint actor)
    {
        if (s.WatcherRun is not {} run || s.MapId!=run.Layout.Boss ||
            !_watcherGuests.TryGetValue(run,out var guest) || !guest.Present ||
            actor!=guest.Actor) return false;
        if (!CurrentPlayer(s) || s.Selected is not {} row || !WatcherDungeons.InRoom(s)) return true;
        if (guest.Defeated)
        {
            await SendAsync(stream,s,0,38,Packets.GroundDeath(guest.Actor,0,
                Array.Empty<DungeonGroundDrop>()),"watcher-guest-replay38");
            return true;
        }
        if (s.SettlementStarted || s.SettlementPublished) return true;
        // Freeze this encounter when N29 publishes it. Changing equipment
        // afterwards must not delete the enemy's drop or grant another one.
        long item=guest.Prize ??= DungeonRewards.JewelWatcherItem(guest.Monster);
        if (item<=0) return true;
        ushort scene=checked((ushort)(500+s.GroundDrops.Count));
        uint key=10000u+scene;
        if (s.GroundDrops.ContainsKey(key)) return true;
        var after=_store.CreditWatcherGuest(row,run,s.MapId,guest.Actor,guest.Monster);
        if (after==null) return true;
        ApplyTicketRow(s,after);
        guest.Defeated=true;
        var drop=new DungeonGroundDrop(key,scene,item,1,s.MapId);
        s.GroundDrops.Add(key,drop);
        await SendAsync(stream,s,0,38,EnemyGround(s,true,guest.Actor,0,new[]{drop}),
            "watcher-jewel-guest38");

        // No free clear via the visitor. The deferred branch is limited to
        // a paid Watcher route whose complete native room was already won.
        if (guest.ClearDeferred && !s.SettlementStarted && !s.SettlementPublished &&
            CurrentPlayer(s) && s.WatcherRun==run && WatcherDungeons.Won(s))
        {
            s.SettlementStarted=true;
            await SendAsync(stream,s,0,31,new byte[1],"watcher-jewel-clear31");
        }
        return true;
    }
}
