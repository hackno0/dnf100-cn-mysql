#nullable enable
using System;
using System.Linq;
using System.Text.Json.Nodes;
using System.Collections.Generic;
namespace FreshRoot;

internal static partial class LevelShops
{
    internal sealed record Offer(uint Npc,uint Shop,uint Item,int Price,int Jobs,int Limit,bool Gear,uint Material=0,int Cera=0);
    private static readonly Lazy<Dictionary<(uint,uint,uint),Offer>> Catalog = new(() =>
    {
        var all=Load().ToDictionary(o => (o.Npc,o.Shop,o.Item));
        // FIX-0001. The generated list omits boosters. Simona sells this
        // specific box in every job tab for gold (simona.shp, 10161084.stk).
        all.TryAdd((72u,50u,10161084u),new Offer(72,50,10161084,1000000,65535,65535,false));
        var shops=all.Keys.Select(k=>(k.Npc,k.Shop)).ToHashSet();
        foreach(var s in ModCatalog.Data.Shop)
        {
            if((!shops.Contains((s.Npc,s.ShopId)) && !InForestShop(s.Npc,s.ShopId)) ||
                (!ModCatalog.Data.Gifts.ContainsKey(s.Item) && ModCatalog.Coin(s.Item)==null && s.Cera==0)
                || s.Price<=0 || s.Limit is <1 or >65535 || s.Jobs is <1 or >65535)continue;
            all.TryAdd((s.Npc,s.ShopId,s.Item),new Offer(s.Npc,s.ShopId,s.Item,s.Price,s.Jobs,s.Limit,false,s.Material,s.Cera));
        }
        return all;
    });

    internal static bool AtRoger(uint town, uint area) => Located(29,town,area);
    internal static bool InForestShop(uint npc,uint shop) => (npc,shop)==(400001121u,400000235u);

    // CN100 rothon_equipment, lobato_alliance_camp and dorothy. Their
    // shared material rows occur once per job tab. Keep town phases separate.
    internal static (int Material,int Units) WisdomCost(CharRow row,uint town,uint area,
        uint npc,uint shop,uint product)
    {
        var done = QuestCatalog.EffectiveCompleted(row);
        bool destroyed = done.Contains(12384u) || done.Contains(12394u);
        bool allowed = (town,area,npc,shop) switch
        {
            (40,1,13,100000306) => row.Level >= 17 && done.Contains(3156u) && done.Contains(12151u),
            (40,3,100000322 or 100000395,100000305) =>
                row.Level >= 17 && done.Contains(3159u) && done.Contains(12151u),
            (80,0,100000379 or 100000814,100000304) =>
                row.Level >= 97 && done.Contains(12124u) && (npc == 100000814) == destroyed,
            _ => false
        };
        if (!allowed) return default;
        return product switch
        {
            10313058 when shop == 100000304 => (490023245,1),
            10313459 => (10313058,1),
            10313059 => (10313459,100),
            10313617 when shop is 100000304 or 100000306 => (10313059,1),
            _ => default
        };
    }

    internal static Offer? Find(CharRow row, uint town, uint area, uint npc, uint shop, uint item)
    {
        if (row.Job < 0 || row.Job >= 16 ||
            !(InForestShop(npc,shop) ? town==38 && area==1 : Located(npc,town,area))) return null;
        if (!Catalog.Value.TryGetValue((npc,shop,item),out var offer)) return null;
        return (offer.Jobs & (1 << row.Job)) != 0 ? offer : null;
    }
}

public sealed partial class CharStore
{
    internal NpcBuyResult? BuyLevelItem(CharRow row, uint town, uint area,
        uint npc, uint shop, uint item, uint quantity)
    {
        if (WeeklyPrice(shop,item).Units>0)
            return BuyWeeklyGoods(row,town,area,npc,shop,item,quantity,DateTimeOffset.UtcNow);
        // Roger has two separate roles. Only his production page lists
        // these recipes. Never sell a hidden tab's finished item for gold.
        if (npc is 611 or 100000175)
            return BuyHopeGoods(row,town,area,npc,shop,item,quantity,DateTimeOffset.UtcNow);
        if (npc == 29 && shop == 20) return MakeRogerMaterial(row,town,area,item,quantity);
        // Material exchanges. C21 already requires a current player in town.
        if (AssaultExchange.Find(item) is {} catalog)
            return BuyAssaultGoods(row,npc,shop,item,quantity,catalog,DateTimeOffset.UtcNow);
        // Raid shops are global tabs, independent of a map NPC's location.
        // The loose soul and the tradeable box are sold at the same locations.
        // Only the latter counts against the daily account-wide cap.
        if (item is 10309021 or 10309050)
        {
            bool vendor = (town,area,npc,shop) switch
            {
                (89,0,100000326,100000079) => true,
                (40,3,100000374,400000136) => true,
                (40,3,100000684,100000603) => true,
                (83,1,100000558,400000137) => true,
                (80,0,100000817,400000191) => true,
                (98,1,100000816,400000191) => true,
                _ => false
            };
            if (!vendor) return null;
            if (item==10309050)
                return BuyGuidanceMaterial(row,item,quantity,DateTimeOffset.UtcNow);
        }
        if ((npc,shop)==(100000326,100000079) && GuidanceCost(item).Price>0)
        {
            if (town!=89 || area!=0 || row.Level<17 ||
                !QuestCatalog.EffectiveCompleted(row).Contains(3156u)) return null;
            return BuyGuidanceMaterial(row,item,quantity,DateTimeOffset.UtcNow);
        }
        // Permanent raid-shop goods are not entry boxes and never expire on Saturday.
        (uint Npc,uint Shop,int Material,int Units,int Gold) raid = item switch
        {
            10309021  => (npc,shop,10158124,1,0),
            // Judy, Black Purgatory. Both return jars require the original, unopened box.
            10319615  => (100000612,100000356,490023247,1,0),
            10319635  => (100000612,100000356,490023248,1,0),
            10319636  => (100000612,100000356,10319615,30,0),
            10319991  => (100000612,100000356,10319635,1,0),
            10319992  => (100000612,100000356,10319991,1,0),
            490023037 => (100000612,100000356,10319615,630,0),
            490023075 => (100000612,100000356,490023037,1,0),
            10316031  => (100000558,100000334,10316032,1,0),
            10316035  => (100000558,100000334,10316031,182,0),
            490021299 => (100000558,100000334,10316031,220,0),
            490021192 => (100000767,100000372,490021193,1,0),
            490021196 => (100000767,100000372,490021192,242,0),
            _ => RaidBoxOffer(item)
        };
        // CN100 aska.shp (No-yu), material_3323.stk and material_3329.stk.
        bool shonanJade = (npc,shop,item) is (122,54,3323 or 3329);
        bool wisdom = item is 10313058 or 10313459 or 10313059 or 10313617 &&
            shop is 100000304 or 100000305 or 100000306;
        // A job tab is part of the shop offer. The player's current advancement
        // affects wearing the weapon, not the list of products in that tab.
        var palace = LevelShops.PalaceProduct(shop,item);
        if (raid.Units != 0 || shonanJade || wisdom || palace != null ||
            (npc,shop,item) is (12,16,3299) or (124,55,4726 or 4727))
        {
            if (PostgresUp || quantity is 0 or > ushort.MaxValue) return null;
            var payment = new List<(uint,int,long,long)>();
            if (palace != null)
            {
                if (row.Job is <0 or >=16 || (palace.Jobs & (1 << row.Job)) == 0 ||
                    (palace.Gear ? quantity != 1 : quantity > StackCapacity(item))) return null;
                var done = QuestCatalog.EffectiveCompleted(row);
                bool available = (town,area,npc,shop) switch
                {
                    // Gent_dock, both phases after the war.
                    (6,3,100000302,100000302) => done.Contains(6359u) || done.Contains(12121u),
                    (80,0,100000379 or 100000814,100000304) => row.Level >= 97 &&
                        done.Contains(12124u) &&
                        (npc == 100000814) == (done.Contains(12384u) || done.Contains(12394u)),
                    _ => false
                };
                if (!available || !PlanLandMaterial(row,palace.Material,
                    (long)palace.Units * quantity,payment)) return null;
            }
            else if (wisdom)
            {
                var price = LevelShops.WisdomCost(row,town,area,npc,shop,item);
                if (price.Units == 0 || quantity > StackCapacity(item) ||
                    !PlanLandMaterial(row,price.Material,(long)price.Units * quantity,payment)) return null;
            }
            else if (raid.Units != 0)
            {
                if (raid.Npc==100000612 && (town!=85 || area!=1 || row.Level<100)) return null;
                if (npc != raid.Npc || shop != raid.Shop || quantity > StackCapacity(item) ||
                    (long)raid.Gold * quantity > GetGold(row) ||
                    !PlanLandMaterial(row,raid.Material,(long)raid.Units * quantity,payment)) return null;
            }
            else if (item == 3299)
            {
                if (town != 40 || area != 2 || row.Level < 17 ||
                    !QuestCatalog.EffectiveCompleted(row).Contains(3156u) ||
                    !PlanLandMaterial(row,3300,10L * quantity,payment)) return null;
            }
            else if (shonanJade)
            {
                if (town != 11 || area != 1 || row.Level < 75 ||
                    !QuestCatalog.EffectiveCompleted(row).Contains(3616u) ||
                    !PlanLandMaterial(row,item == 3323 ? 3329 : 3323,2L * quantity,payment)) return null;
            }
            else if (town != 11 || area != 1 || row.Level < 75 ||
                     !QuestCatalog.EffectiveCompleted(row).Contains(3616u) ||
                     !PlanLandMaterial(row,3332,(item == 4726 ? 5L : 7L) * quantity,payment) ||
                     !PlanLandMaterial(row,3035,(item == 4726 ? 40L : 50L) * quantity,payment)) return null;
            var root = PrepareBagRemoval(row,payment,out var bag);
            if (root == null || !PlaceInBag(row,bag,item,quantity,out var gain,gear:palace?.Gear == true) ||
                ((shonanJade || wisdom || palace != null || raid.Units != 0) && LockedInBag(row,gain.Slot))) return null;
            if (item is 490023037 or 490023075)
            {
                var week=DungeonCountsWeek(DateTimeOffset.UtcNow);
                int used=root["judy_eye_week"]?.GetValue<string>()==week ?
                    root["judy_eye_bought"]?.GetValue<int>() ?? 0 : 0;
                if (used is <0 or >2 || item==490023037 && used+quantity>2) return null;
                // [refund purchase item] 490023037, credited only when the box is spent.
                root["judy_eye_week"]=week;
                root["judy_eye_bought"]=item==490023037 ? used+(int)quantity : Math.Max(0,used-(int)quantity);
            }
            if (item == 490021299)
            {
                // [purchase limit] character accumulate 1, recorded in the purchase itself.
                if (quantity != 1 || root.ContainsKey("sirocco_residue_box_bought")) return null;
                root["sirocco_residue_box_bought"] = true;
            }
            var next = WriteReceivedItems(row,root.ToJsonString(),bag);
            if (next == null) return null;
            if (raid.Gold > 0)
                next = WithGold(next,GetGold(row) - checked(raid.Gold * (int)quantity));
            if (CommitCharacterState(row,next) is not {} after) return null;
            return new(after,gain.Slot,item,gain.Count);
        }
        var offer = LevelShops.Find(row,town,area,npc,shop,item);
        if (offer == null || quantity is 0 or > 65535 || quantity > offer.Limit) return null;
        long cost = (long)offer.Price * quantity;
        int wallet = GetGold(row);
        if (offer.Material!=0)
            return ExchangeModItem(row,offer,quantity,cost);
        if (cost > wallet) return null;

        // A normal shop purchase and its price use the same character write.
        // A new copy of equipment always gets its own position and durability.
        var inv = GetInventory(row);
        if (!PlaceInBag(row,inv,item,quantity,out var grant,gear:offer.Gear)
            || grant.Count > offer.Limit || LockedInBag(row,grant.Slot)) return null;
        string? state = WriteReceivedItems(row,row.StateJson,inv);
        if (state == null) return null;
        var saved = CommitCharacterState(row,WithGold(state,wallet - (int)cost));
        // C21 embeds an inventory row, including copies already in a merged stack.
        return saved == null ? null : new(saved,grant.Slot,item,grant.Count);
    }

    private NpcBuyResult? MakeRogerMaterial(CharRow row,uint town,uint area,uint recipe,uint quantity)
    {
        if (row.Level<1 || row.Job is <0 or >=16 || !LevelShops.AtRoger(town,area) ||
            quantity is 0 or > ushort.MaxValue || LevelShops.RogerProduct(recipe) is not {} rule) return null;
        long cost = (long)rule.Gold * quantity, amount = (long)rule.Required * quantity;
        int gold = GetGold(row);
        if (cost > gold || amount > int.MaxValue) return null;
        var inv = GetInventory(row);
        if (inv.Any(i=>i.Count<=0) || inv.Select(i=>i.Slot).Distinct().Count()!=inv.Count) return null;
        var before = inv.Where(i=>i.ItemId==rule.Ingredient).ToArray();
        if (!ConsumeQuestItems(row,inv,[rule.Ingredient,(int)amount,0,(int)cost],ref gold)) return null;
        var root = JsonNode.Parse(row.StateJson)!.AsObject();
        foreach (var prior in before)
            if (!inv.Any(i=>i.Slot==prior.Slot) && !ClearBagPosition(root,row,prior.Slot,false)) return null;
        if (!PlaceInBag(row,inv,rule.Result,quantity,out var grant)) return null;
        root["gold"]=gold;
        var state = WriteReceivedItems(row,root.ToJsonString(),inv);
        var saved = state==null ? null : CommitCharacterState(row,state);
        return saved==null ? null : new(saved,grant.Slot,rule.Result,grant.Count);
    }
}
