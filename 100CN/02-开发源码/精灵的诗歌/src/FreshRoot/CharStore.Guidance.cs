#nullable enable annotations
using System;
using System.Linq;
using System.Text.Json.Nodes;

namespace FreshRoot;

public sealed partial class CharStore
{
    internal const uint WisdomDungeon = 100000151;
    internal const uint WatcherDungeon = 100002511;
    internal const uint EndDungeon = 100002512;
    internal const int WatcherCap = 300000;
    internal const int EndCost = 100000;
    private const int WisdomFatigue = 8;

    internal static int WatcherGauge(CharRow row) =>
        ReadWatcherGauge(JsonNode.Parse(row.StateJson)!.AsObject());

    private static int ReadWatcherGauge(JsonObject state)
    {
        if (state["watcher_gauge"] == null) return 0;
        return state["watcher_gauge"] is JsonValue v && v.TryGetValue<int>(out int amount) &&
            amount is >= 0 and <= WatcherCap ? amount : -1;
    }

    // 12483 awards an actual usable item. It is not an automatic credit at
    // quest completion. Keep the box if the whole amount would not fit.
    internal CharRow? OpenWatcherBox(CharRow row,int slot,long item,out string reason)
    {
        reason="本版尚未接入这个礼盒的活动来源。";
        int amount = GuidanceItems.Charge(item);
        if (amount<=0) return null;
        ushort eventId=FestivalSupplies.EventOf(item);
        reason="活动未开启。";
        if (item!=490022949 && (eventId==0 || !ActivitySwitches.Enabled(eventId))) return null;
        reason="请检查礼盒所在的格子和道具锁。";
        if (slot < 3 || !AllowedBagPosition(row,item,slot)) return null;
        var inv = GetInventory(row);
        if (inv.Count(x => x.Slot == slot) != 1) return null;
        int at = inv.FindIndex(x => x.Slot == slot && x.ItemId == item && x.Count > 0);
        if (at < 0) return null;
        var state = JsonNode.Parse(row.StateJson)!.AsObject();
        int before = ReadWatcherGauge(state);
        if (LockedForCraft(state,slot)) return null;
        reason="凝视之光余额异常，请检查角色状态。";
        if (before<0) return null;
        reason=$"当前有 {before} 点，增加 {amount} 点会超过 {WatcherCap} 点上限。";
        if (before>WatcherCap-amount) return null;
        int delay=GuidanceItems.BoxCooldown(item);
        if (delay>0)
        {
            long now=DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
            reason="礼盒正在冷却，请稍后再试。";
            if (state["watcher_box_ready"] is JsonValue next &&
                (!next.TryGetValue<long>(out long ready) || ready>now)) return null;
            state["watcher_box_ready"]=now+delay;
        }
        reason="余额没有保存，请重新使用。";
        if (inv[at].Count > 1) inv[at] = (slot, item, inv[at].Count - 1);
        else
        {
            inv.RemoveAt(at);
            if (!ClearBagPosition(state, row, slot, false)) return null;
        }
        state["watcher_gauge"] = before + amount;
        return CommitCharacterState(row, WithInventory(state.ToJsonString(), inv));
    }

    // The 490025679 weekly pass covers the two Watcher dungeons, not Wisdom.
    // Expired Thursday stock is already filtered by GetInventory.
    private static string? PlanGuideCost(CharRow row, uint dungeon, bool privilege=false, ActivityControl? activities=null, bool ringStone=false)
    {
        if (dungeon is not (WisdomDungeon or WatcherDungeon or EndDungeon)) return null;
        var inv = GetInventory(row);
        var state = JsonNode.Parse(row.StateJson)!.AsObject();
        long ticket = dungeon == WisdomDungeon ? 10314853 : 490023038;
        bool Usable(int slot, long count) => slot >= 3 && count > 0 && !LockedForCraft(state, slot);
        bool unlimited = dungeon != WisdomDungeon && inv.Any(i=>i.ItemId is ElfRewards.WeeklyPass or 490026291 &&
            i.Count==1 && Usable(i.Slot,i.Count) && AllowedBagPosition(row,i.ItemId,i.Slot));
        if (dungeon != WisdomDungeon && inv.Any(i=>i.ItemId==PassItems.WatcherPass &&
            Usable(i.Slot,i.Count) && AllowedBagPosition(row,i.ItemId,i.Slot))) ticket=PassItems.WatcherPass;
        bool pass = inv.Any(i => i.ItemId == ticket && Usable(i.Slot, i.Count) &&
            (ticket!=PassItems.WatcherPass || AllowedBagPosition(row,i.ItemId,i.Slot)));
        long left = pass ? 1 : dungeon == WisdomDungeon ? 18 : 27;
        // Season 8 [wisdom stone]. Tickets, gauge and fatigue are independent.
        if (!pass && privilege) left -= dungeon == WisdomDungeon ? 2 : 3;
        if (!pass && ringStone) --left;
        // The flower and attendance scripts explicitly allow mixing
        // with ordinary stones. Respect previously issued deadlines and never
        // remove an entry item or advance the gauge on an unsuccessful plan.
        var calendar=activities?.Read();
        long EndOf(ushort eventId)
        {
            if (calendar==null || !calendar.MasterEnabled ||
                !calendar.Events.Any(e=>e.Id==eventId && e.Enabled)) return 0;
            return long.MaxValue-1;
        }
        long weekly=EndOf(2208), flower=EndOf(2370), neo=EndOf(NeoDimensionCN.Event);
        bool Stone(int slot,long item) => item switch
        {
            490022559 => weekly>0 && AllowedBagPosition(row,item,slot),
            490025793 => flower>0 && AllowedBagPosition(row,item,slot),
            490024541 => neo>0 && AllowedBagPosition(row,item,slot),
            490708185 or 490024545 or 490022159 or 10312874 => true,
            _ => false
        };
        long Order(int slot,long item) => item switch
        {
            SharedGuidanceStone or DestinyStone when StoneEnd(state,slot) is >0 and var end =>
                DateTimeOffset.FromUnixTimeSeconds(end).UtcTicks,
            490708185=>long.MaxValue-4, SharedGuidanceStone=>long.MaxValue-3, 490022159=>long.MaxValue-2,
            490022559=>weekly, 490025793=>flower, 490024541=>neo, _=>long.MaxValue
        };
        var payable = inv.Where(i => Usable(i.Slot, i.Count) &&
                (pass ? i.ItemId == ticket && (ticket!=PassItems.WatcherPass || AllowedBagPosition(row,i.ItemId,i.Slot))
                      : Stone(i.Slot,i.ItemId)))
            .OrderBy(i => Order(i.Slot,i.ItemId))
            .ThenBy(i => i.Slot).ToArray();
        if (dungeon == EndDungeon)
        {
            int gauge = ReadWatcherGauge(state);
            if (gauge < EndCost) return null;
            state["watcher_gauge"] = gauge - EndCost;
        }
        if (unlimited || GmPanelRates.FreeTickets) return state.ToJsonString();
        foreach (var item in payable)
        {
            if (inv.Count(i => i.Slot == item.Slot) != 1) return null;
            long take = Math.Min(left, item.Count);
            inv.Remove(item);
            if (item.Count > take) inv.Add((item.Slot, item.ItemId, item.Count - take));
            else if (!ClearBagPosition(state, row, item.Slot, false)) return null;
            left -= take;
            if (left == 0) return WithInventory(state.ToJsonString(), inv);
        }
        return null;
    }

    internal static bool HasWisdomStones(CharRow row) =>
        GetInventory(row).Where(i => i.ItemId is 490708185 or 490024545 or 490022159 or 10312874 &&
            i.Slot >= 3 && i.Count > 0 && !LockedInBag(row, i.Slot))
            .Sum(i => Math.Min(i.Count, 18)) >= 18;

    internal static bool CanEnterWisdom(CharRow row, int difficulty, bool privilege=false, ActivityControl? activities=null, bool ringStone=false) =>
        row != null && row.Level >= 96 && difficulty is 0 or 1 && (GmPanelRates.FreeFatigue || GetFatigue(row) >= 1) &&
        PlanGuideCost(row, WisdomDungeon, privilege,activities,ringStone) != null;

    public CharRow? SpendWisdomStones(CharRow expected)
    {
        string? planned = PlanGuideCost(expected, WisdomDungeon);
        return planned == null ? null : CommitCharacterState(expected, planned);
    }
}
