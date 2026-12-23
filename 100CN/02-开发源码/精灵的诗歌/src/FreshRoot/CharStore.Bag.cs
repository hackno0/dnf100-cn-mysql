#nullable enable
using System;
using System.Linq;
using System.Collections.Generic;
using System.Text.Json.Nodes;
using Bag = System.Collections.Generic.List<(int Slot, long ItemId, long Count)>;

namespace FreshRoot;

public sealed partial class CharStore
{
    // CategoryRange describes the wire layout. Only part of each ordinary
    // tab is unlocked until the player buys its three eight-slot expansions.
    internal static (int Start,int End) BagRange(CharRow row, long item)
    {
        if (item == 1) return (1,1);
        var range = CategoryRange(item);
        return range.Start is 9 or 65 or 121 or 177 or 233
            ? (range.Start, Math.Min(range.End,range.Start + 31 + GetExpansionExtraSlots(row)))
            : range;
    }

    internal static bool SeparateCopies(long item) => item > 0 &&
        (CategoryRange(item).Start == 9 || item is HopeShops.GoldenBox or NeoDimensionCN.CareerBook ||
            SpecialSingle(item) || AeternaCN.OutfitBox(item) || ExpertJobs.IsTool(item) ||
            CompletionTickets.Single(item) || AdventureRules.Product(item) != null);

    // Every GM letter must fit an actual original inventory container after
    // space is cleared. Split a larger delivery into independently claimable letters.
    internal static long GmMailChunk(CharRow row,long item)
    {
        if(AvatarWornSlot(item)>=0 || JadeInventory.IsJade(item) || JadeInventory.IsCompass(item) ||
            CategoryRange(item).Start==9)return 1;
        if(PetProgress.Known(item) || GiftCatalog.IsCreatureArtifact(item))return 32;
        if(IsRune(item) || IsTalisman(item))return 32;
        if(SeparateCopies(item) || StackCapacity(item)==1)
        {
            var range=BagRange(row,item);return Math.Max(1,Math.Min(32,range.End-range.Start+1));
        }
        return StackCapacity(item);
    }

    internal static bool AllowedBagPosition(CharRow row, long item, int slot)
    {
        if (LegacyGoldCube(item,slot))
            return slot<=152+GetExpansionExtraSlots(row) &&
                GetInventory(row).Any(i=>i.Slot==slot && i.ItemId==item);
        var range = BagRange(row, item);
        if (slot is >= 3 and <= 8) return range.Start is 65 or 9;
        return slot >= range.Start && slot <= range.End;
    }

    internal static bool LockedInBag(CharRow row, int slot)
        => LockedForCraft(JsonNode.Parse(row.StateJson)!.AsObject(),slot);

    internal CharRow? CommitRepair(CharRow row, IEnumerable<(int Key,int Max)> targets, long cost)
    {
        if (cost < 0 || cost > GetGold(row)) return null;
        var root = JsonNode.Parse(row.StateJson)!.AsObject();
        var durability = root["durability"] ??= new JsonObject();
        if (durability is not JsonObject) return null;
        var seen = new HashSet<int>();
        foreach (var (key,maximum) in targets)
        {
            if (maximum <= 0 || !seen.Add(key)) return null;
            durability[key.ToString()] = maximum;
        }
        if (seen.Count==0)return null;
        if (cost > 0) root["gold"] = GetGold(row) - (int)cost;
        // A real repair can change durability even when its price is zero.
        return CommitWithPassFact(row,18,1,()=>CommitCharacterState(row,root.ToJsonString()));
    }

    internal CharRow? UseBagConsumable(CharRow row, ushort slot, long item, Dictionary<int,long> timers)
    {
        // Old purchases do not retain the sale id identifying a 7/30 day
        // name card. Never discard one via the generic potion fallback.
        if (NameTagCard(item) || AvatarExpansionTarget(item)>0 || AvatarDyes.IsMaterial(item)) return null;
        // These tools need a chosen avatar or two inputs before consumption.
        if (AvatarCraftCatalog.Tool(item) != null) return null;
        // C25 consumes a drawing and three fragments. Crystals pay only for the drawing.
        if (item is >=10092904 and <=10092912) return null;
        if (MonthlyCashItem(item) || PurgatoryOptions.Blessing(item)) return null;
        // A selection click must not consume a tool, pet orb ticket or weekly reward.
        if (MondayCashItem(item) || item==490710881) return null;
        if (PalaceGifts.Handles(item) || DaphneTool(item) || HopeShops.SpecialGoods(item) || GuidanceItems.IsBox(item) || CategoryRange(item).Start != 65 || EquipmentCraftCatalog.Data.Value.Tickets.ContainsKey(item) ||
            EquipmentCraftCatalog.Data.Value.Books.ContainsKey(item) ||
            EquipmentCraftCatalog.Data.Value.Purify.ContainsKey(item)) return null;
        // Expedition capsules, scrolls, boxes and combat items require their own action.
        // Keep the stack if no handler has applied its effect.
        if (AeternaCN.Supply(item)) return null;
        // [weaving] recipes require the STK inputs and a separate crafting result.
        if (item is >= 10313442 and <= 10313449 or >= 10315113 and <= 10315125 or >= 10319562 and <= 10319567) return null;
        // Portable talisman and rune combiners are spent only on a successful operation.
        if (item is 10317913 or 10317914) return null;
        // Quest 3212: the reusable throw is acknowledged without bag removal.
        if (item == GameServer.AlicePerfume) return null;
        // Night of Revelation: six enchant beads and the upgradable legacy jar
        // have dedicated actions. A generic potion click cannot apply them.
        if (item is 10318076 or 10318078 or 10318080 or 10318082 or 10318084 or 10318086 or 10318088)
            return null;
        // Native gifts are committed with their contents by the dedicated
        // opening paths (C160 / C510), never by the ordinary C44 fallback.
        // These need the original exchange, adjustment or transformation action.
        if (item is 490708180 or 490708240 or SewingMachine or SewingThread or 490708133 or 490708135 or 490711013 or 490711015) return null;
        if (Sanctuary.DelayedGift(item) || item==FestivalSupplies.SanctuaryRoar || FestivalSupplies.RequiresAction(item)) return null;
        if (PortableAmplifier(item) || ElfRewards.SpecialAction(item) || FestivalMaterials.Shared(item) || PassItems.Dedicated(item)) return null;
        if (ChallengeFrames.Limit(item) > 0 ||
            GiftCatalog.Contains(item) || ModCatalog.ReservedConsumable(item)) return null;
        if (SpecialSingle(item) || SpecialWeekly(item) || SpecialTicket(item) || ActivityResetCN.Box(item) ||
            item is 10317421 or 490705521) return null;
        if (RuneBook.Box(item)!=null || RuneGifts.Box(item)!=null || RepairTool(item) || item==KingContractBox || PremiumContracts.Rules.ContainsKey(item) || item is 2749134 or 2749505 or 2682205 or 2682206 or >=2681929 and <=2681934 or 2681927 or 2682006 or 10007846 ||
            NeedsRaidAction(item) || RegularPotions.RequiresSeparateAction(item) || CompletionTickets.Protect(item) ||
            ReinforcementTickets.Protect(item) || LegacyJars.Handles(item) || LegacyJars.IsBead(item) ||
            NeoDimensionCN.Jar(item) || NeoDimensionCN.Tickets.ContainsKey(item) ||
            ExpertJobs.CraftBeads.Contains(item) || FatiguePotions.Handles(item) || item is 10320043 or 10325843) return null;
        RegularPotions.Items.TryGetValue(item, out var potion);
        potion ??= ExpertSupplies.Rule(item);
        if (potion != null && (row.Level < potion.Level || !AllowedBagPosition(row,item,slot))) return null;
        return RemoveBagItems(row,[(0u,slot,item,1L)],potion,timers);
    }

    // Plans only. Callers discard the local list on failure and write the
    // entire transaction once, including the price, receipt or source box.
    internal static bool PlaceInBag(CharRow row, Bag inv, long item, long count,
        out (int Slot, long Count, bool IsNew) result, bool quickFirst = false,
        bool gear = false, bool emblem = false, long stoneEnd = 0)
    {
        result = (-1,0,false);
        if (item is <= 0 or >= uint.MaxValue || count <= 0 ||
            IsRune(item) || IsTalisman(item)) return false;
        var range = BagRange(row,item);
        if (gear) range = (9,40 + GetExpansionExtraSlots(row));
        if (emblem) range = (289,344);
        // A one-per-stack item may arrive as several copies in one mail or
        // reward. Reserve one real position for each before committing anything.
        bool single = gear || SeparateCopies(item) || StackCapacity(item)==1;
        if(!single && count>StackCapacity(item))return false;
        if (item == 1)
        {
            long total = count;
            foreach (var other in inv.Where(i => i.ItemId == item))
            {
                if (other.Count > int.MaxValue - total) return false;
                total += other.Count;
            }
            inv.RemoveAll(i => i.ItemId == item);
            inv.Add((1,1,total));
            result = (1,total,false);
            return true;
        }
        var root = JsonNode.Parse(row.StateJson)!.AsObject();
        if (!single)
        {
            int at = inv.FindIndex(i => i.ItemId == item && i.Count <= StackCapacity(item) - count && !LockedForCraft(root,i.Slot) &&
                (!SharedStone(item) || StoneEnd(root,i.Slot)==stoneEnd) &&
                (i.Slot >= range.Start && i.Slot <= range.End ||
                 range.Start == 65 && i.Slot is >= 3 and <= 8));
            if (at >= 0)
            {
                var old = inv[at];
                inv[at] = (old.Slot,item,old.Count+count);
                result = (old.Slot,old.Count+count,false);
                return true;
            }
        }
        var used = inv.Select(i=>i.Slot).ToHashSet();
        if (used.Count != inv.Count) return false;
        for (int slot = range.Start; slot <= range.End; ++slot)
            if (LockedForCraft(root,slot)) used.Add(slot);
        bool quick = range.Start == 65;
        if (quick)
            for (int slot = 3; slot <= 8; ++slot)
                if (LockedForCraft(root,slot)) used.Add(slot);
        for (long i = 0; i < (single ? count : 1); ++i)
        {
            int slot = quick && quickFirst ? FirstFreeSlot(used,3,8) : -1;
            if (slot < 0) slot = FirstFreeSlot(used,range.Start,range.End);
            if (slot < 0 && quick && !quickFirst) slot = FirstFreeSlot(used,3,8);
            if (slot < 0) return false;
            used.Add(slot);
            long amount = single ? 1 : count;
            inv.Add((slot,item,amount));
            if (i == 0) result = (slot,amount,true);
        }
        return true;
    }

    // Legacy worn data may be at a bare slot number in old characters.
    // Rehome it only for an empty bag position, before filling that slot.
    private static bool ClearBagPosition(JsonObject root, CharRow row, int slot, bool wasEmpty)
    {
        string key = slot.ToString();
        foreach (string name in new[]{"unsealed","durability","equipment_craft","change_ability"})
        {
            if (root[name] == null) continue;
            if (root[name] is not JsonObject map) return false;
            if (map[key] == null) continue;
            var old = map[key];
            map.Remove(key);
            if (wasEmpty && (name is "unsealed" or "durability") &&
                map[(65536+slot).ToString()] == null && GetEquipment(row).Any(i=>i.EquipSlot==slot))
                map[(65536+slot).ToString()] = old;
        }
        return true;
    }

    internal static string? WriteReceivedItems(CharRow row, string state, Bag inv)
    {
        var before = GetInventory(row);
        if (inv.Select(i=>i.Slot).Distinct().Count() != inv.Count) return null;
        var root = JsonNode.Parse(state)!.AsObject();
        foreach (var item in inv)
        {
            if (before.Any(old=>old.Slot==item.Slot && old.ItemId==item.ItemId)) continue;
            if (!ClearBagPosition(root,row,item.Slot,!before.Any(o=>o.Slot==item.Slot))) return null;
            int maximum = RepairCatalog.MaxDurability((int)item.ItemId);
            if (maximum > 0)
                (root["durability"] ??= new JsonObject())[item.Slot.ToString()] = maximum;
            // All 111 CN100 rarity-7 entries have a custom mythology table.
            // Draw once, when a new copy enters the bag. Rearrangement, cargo,
            // inheritance and wearing transfer that copy's stored bytes.
            if (item.Slot is >=9 and <=64 && EquipmentMetadata.Rarity(item.ItemId)==7)
            {
                if (item.Count!=1 || item.ItemId is <=0 or >uint.MaxValue ||
                    MythConversion.Options((uint)item.ItemId) is not {} options) return null;
                var craft=root["equipment_craft"] ??= new JsonObject();
                if (craft is not JsonObject records) return null;
                records[item.Slot.ToString()]=System.Text.Json.JsonSerializer.SerializeToNode(
                    new CraftState(item.ItemId,Myth:options));
            }
        }
        var output = WithInventory(root.ToJsonString(),inv);
        return GetInventory(row with { StateJson=output }).OrderBy(i=>i.Slot)
            .SequenceEqual(inv.OrderBy(i=>i.Slot)) ? output : null;
    }

    internal CharRow? DeleteBagItems(CharRow row,
        IReadOnlyList<(uint Reason,int Slot,long TemplateId,long Count)> lines)
        => RemoveBagItems(row,lines,null,null);

    private static JsonObject? PrepareBagRemoval(CharRow row,
        IReadOnlyList<(uint Reason,int Slot,long TemplateId,long Count)> lines,out Bag inv)
    {
        inv = GetInventory(row);
        var root = JsonNode.Parse(row.StateJson)!.AsObject();
        var seen = new HashSet<int>();
        foreach (var (_,slot,item,count) in lines)
        {
            if (slot is < 3 or > ushort.MaxValue || count is <= 0 or > int.MaxValue ||
                !seen.Add(slot) || LockedForCraft(root,slot) || inv.Count(i=>i.Slot==slot)!=1 ||
                slot is >=9 and <=64 && root["equipment_craft"]?[slot.ToString()]?[nameof(CraftState.Fusion)]!=null) return null;
            int at = inv.FindIndex(i=>i.Slot==slot && i.ItemId==item && i.Count>=count);
            if (at < 0) return null;
            long remaining = inv[at].Count - count;
            if (remaining > 0) inv[at] = (slot,item,remaining);
            else
            {
                inv.RemoveAt(at);
                if (!ClearBagPosition(root,row,slot,false)) return null;
            }
        }
        if (lines.Count == 0) return null;
        return root;
    }

    // Only the consumption path supplies a potion. A discard, sale, hand-in
    // or recipe can remove the same item without advancing either title.
    private CharRow? RemoveBagItems(CharRow row,
        IReadOnlyList<(uint Reason,int Slot,long TemplateId,long Count)> lines,
        RegularPotions.Potion? potion, Dictionary<int,long>? timers)
    {
        var root=PrepareBagRemoval(row,lines,out var inv);
        if(root==null)return null;
        long next = 0;
        if (potion != null)
        {
            if (timers == null || lines.Count != 1 || lines[0].Count != 1) return null;
            if (potion.Keep)
            {
                long now = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
                if ((root["potion_cooldowns"] ??= new JsonObject()) is not JsonObject kept) return null;
                string key = potion.Key.ToString();
                if (kept[key] != null && (kept[key] is not JsonValue value ||
                    !value.TryGetValue<long>(out long until) || until > now)) return null;
                kept[key] = now + potion.Delay;
                // Do not infer a 3x reward from some other item sharing cooldown 99.
                if (lines[0].TemplateId==SummerFruit.Elixir) root[SummerFruit.ExperienceKey]=now+potion.Delay;
                if (lines[0].TemplateId==SummerFruit.EpicElixir)
                {
                    if (root[SummerFruit.EpicKey] is JsonValue previous &&
                        (!previous.TryGetValue<long>(out var activeUntil) || activeUntil>now)) return null;
                    root[SummerFruit.EpicKey]=now+potion.Delay;
                }
            }
            else
            {
                long now = Environment.TickCount64;
                if (timers.TryGetValue(potion.Key,out long until) && until > now) return null;
                next = now + potion.Delay;
            }
            if (potion.Title != 0) TitleBook.Advance(row,root,potion.Title);
            if (potion.Second != 0) TitleBook.Advance(row,root,potion.Second);
        }
        uint puppet=potion?.Key==100 && lines.Count==1 ? TitleBook.Puppet(lines[0].TemplateId) : 0;
        if(puppet!=0) TitleBook.Advance(row,root,puppet);
        var state=puppet==0 ? WithInventory(root.ToJsonString(),inv) : WriteReceivedItems(row,root.ToJsonString(),inv);
        var saved = state==null ? null : CommitCharacterState(row,state);
        if (saved != null && potion is { Keep: false, Delay: > 0 }) timers![potion.Key] = next;
        return saved;
    }
}
