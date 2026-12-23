#nullable enable annotations
using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace FreshRoot;

public sealed partial class CharStore
{
    public sealed record MiangCraftOutcome(CharRow? Row, uint ErrorCode, int ResultSlot, long ResultItemId);

    private static string LimitPeriodKey(string period, DateTimeOffset nowUtc)
    {
        // DNF CN resets at 06:00 UTC+8 (22:00 UTC previous day); use UTC+8 minus 6h
        var cn = nowUtc.ToOffset(TimeSpan.FromHours(8)).AddHours(-6);
        return period.ToLowerInvariant() switch
        {
            "daily" or "day" => $"d:{cn:yyyy-MM-dd}",
            "weekly" or "week" => $"w:{ISOWeek.GetYear(cn.DateTime)}-W{ISOWeek.GetWeekOfYear(cn.DateTime):D2}",
            "monthly" or "month" => $"m:{cn:yyyy-MM}",
            _ => "all"
        };
    }

    private int GetAccountShopUsed(string account, string limitKey)
    {
        var chars = ListCharacters(account);
        int maxUsed = 0;
        foreach (var ch in chars)
        {
            var node = JsonNode.Parse(ch.StateJson)?["miang_shop_limits"]?[limitKey];
            if (node != null && int.TryParse(node.ToString(), out int v) && v > maxUsed) maxUsed = v;
        }
        return maxUsed;
    }

    private sealed record ShopCounter(string Period,int Used);

    internal static bool PalaceMaterial(long item) => item is 490015886 or 490015887 or 490016826 or
        >=490017334 and <=490017337 or 490706388 or 490706389 or 490706607;

    internal static bool DaphneTool(long item) => item is 2749124 or FestivalSupplies.Socket or 490706392 or 490706393 or 490706394;

    // Previously these CN-only materials could be placed on the consumable tab.
    // Count existing accessible copies there as well, without moving locked ones.
    private static bool PalaceSource(CharRow row,int slot,long item) =>
        !LockedInBag(row,slot) && (AllowedBagPosition(row,item,slot) || PalaceMaterial(item) &&
            (slot is >=3 and <=8 || slot>=65 && slot<=96+GetExpansionExtraSlots(row)));

    private int PriorShopCount(CharRow row,MiangCatalog.ShopOffer offer,string stamp)
    {
        var period=offer.Limits[0].Period;
        int Used(uint shop) => Math.Max(0,GetAccountShopUsed(row.AccountId,$"{shop}:{offer.ItemId}:{period}:{stamp}"));
        // One monthly limit belongs to 490706389.stk, even though two
        // vendors list it. Legacy saves stored a separate total for each shop.
        if(offer.ItemId==490706389)return Math.Min(20,Used(33))+Math.Min(20,Used(400000109));
        return Used(offer.ShopId);
    }

    public NpcBuyResult? BuyMiangShop(CharRow row, uint npc, uint shop, long item, uint quantity, DateTimeOffset now)
    {
        if(quantity is 0 or >65535)return null;
        if(shop==400000109 && !ActivitySwitches.Enabled(2535))return null;
        // The prologue alias and the four Unga variants use the same 14 offers and purchase counters.
        uint catalogNpc=shop==400000109 && (npc is 400001122 or 400001137 or 400001140 or 400001141 or 400001145)
            ? 400001145u : npc;
        if(!MiangCatalog.Current.ShopOffersByKey.TryGetValue((catalogNpc,shop,item),out var offer) ||
           offer.SinglePurchase && quantity!=1 || row.Level<offer.MinimumPurchaseLevel ||
           offer.Limits.Length>1 || offer.Materials.Length>1 || JadeInventory.IsCompass(item) ||
           JadeInventory.IsJade(item))return null;
        // CN100's 42 lines sell stacks or boxes only. Special inventory
        // objects are created when a purchased box is actually opened.
        long cost=checked(offer.Gold*quantity);
        if(cost<0 || cost>GetGold(row))return null;
        lock(_gate)
        {
            AdventureAccount? account=null;
            if(offer.Limits.Length!=0)
            {
                if(PostgresUp)return null;
                var limit=offer.Limits[0];
                if(limit.Owner!="account" || limit.Period is not ("daily" or "weekly" or "monthly"))return null;
                string period=LimitPeriodKey(limit.Period,now);
                account=AdventureData(row.AccountId);
                var totals=new Dictionary<long,ShopCounter>(account.PalacePurchases??new());
                int spent=totals.TryGetValue(item,out var value) && value.Period==period
                    ? value.Used : PriorShopCount(row,offer,period);
                if(spent<0 || (long)spent+quantity>limit.Maximum)return null;
                totals[item]=new(period,spent+(int)quantity);
                account=account with {PalacePurchases=totals};
            }
            var inv=GetInventory(row);
            if(inv.Any(p=>p.Count<=0) || inv.Select(p=>p.Slot).Distinct().Count()!=inv.Count)return null;
            var root=JsonNode.Parse(row.StateJson)!.AsObject();
            if(offer.Materials.Length!=0)
            {
                var price=offer.Materials[0];
                long need=checked(price.Amount*quantity);
                if(need<=0 || need>int.MaxValue)return null;
                if(price.AccountCommon)
                {
                    if(PostgresUp || !AradMaterials.IsCompassFragment(price.Item))return null;
                    var staged=account??AdventureData(row.AccountId);
                    if(!MoveLegacyFragments(row,ref staged,out string updated) ||
                       !staged.Materials.ChangeFragment((int)price.Item,-(int)need,out var left))return null;
                    account=staged with {Materials=left};
                    root=JsonNode.Parse(updated)!.AsObject();
                    inv=GetInventory(row with {StateJson=updated});
                }
                else
                {
                    var payment=new List<(uint,int,long,long)>();
                    foreach(var p in inv.Where(p=>p.ItemId==price.Item).OrderBy(p=>p.Slot))
                    {
                        if(!PalaceSource(row,p.Slot,p.ItemId))continue;
                        long take=Math.Min(need,p.Count);
                        payment.Add((0u,p.Slot,p.ItemId,take));
                        need-=take;
                        if(need==0)break;
                    }
                    if(need!=0 || PrepareBagRemoval(row,payment,out inv) is not {} paid)return null;
                    root=paid;
                }
            }
            if(!PlaceInBag(row,inv,item,quantity,out var grant))return null;
            root["gold"]=GetGold(row)-(int)cost;
            string? state=WriteReceivedItems(row,root.ToJsonString(),inv);
            if(state==null || shop==400000109 && !ActivitySwitches.Enabled(2535))return null;
            var saved=account==null ? CommitCharacterState(row,state) : CommitTeamAndCharacter(row,account,state,row.Level);
            return saved==null ? null : new(saved,grant.Slot,item,grant.Count);
        }
    }

    public (CharRow? Row, List<(ushort Slot, uint ItemId, uint Granted)>? Rewards) CommitMiangDisassembly(CharRow expected, IReadOnlyList<ushort> slots)
    {
        if (expected == null || slots.Count is 0 or >56 || slots.Distinct().Count() != slots.Count || slots.Any(s => s > 199))
            return (null, null);

        var jades = JadeInventory.Read(expected);
        if(jades.Select(i=>i.Slot).Distinct().Count()!=jades.Count)return (null,null);
        var rewardMap = new Dictionary<uint, uint>();
        foreach (ushort slot in slots)
        {
            var item = jades.FirstOrDefault(i => i.Slot == slot);
            if (item==null || !ValidJadeItem(item))return (null,null);
            var odd = MiangCatalog.Current.FindOdd(item.ItemId);
            if (odd == null) return (null, null);
            var dj = MiangCatalog.Current.GetDisjointCost(odd);
            if (dj == null || dj.Count <= 0) return (null, null);
            uint mat = (uint)dj.Material;
            rewardMap[mat] = checked(rewardMap.GetValueOrDefault(mat) + (uint)dj.Count);
        }

        jades.RemoveAll(i => slots.Contains((ushort)i.Slot));
        var inv = GetInventory(expected);
        var granted = new List<(ushort Slot, uint ItemId, uint Granted)>();
        foreach (var (matId, qty) in rewardMap)
        {
            if(!PlaceInBag(expected,inv,matId,qty,out var part))return (null,null);
            granted.Add(((ushort)part.Slot, matId, qty));
        }
        var bag=WriteReceivedItems(expected,expected.StateJson,inv);
        if(bag==null)return (null,null);
        string nextState=JadeInventory.WriteState(bag,jades);
        if(!ActivitySwitches.Enabled(2535))return (null,null);
        var saved = CommitCharacterState(expected, nextState);
        return (saved, saved == null ? null : granted);
    }

    // Keep the source items, payment and resulting jade together. A locked
    // stack, including the selected slot, may never be used to pay.
    private static string? ChargeMiangCost(CharRow row,MiangCatalog.CraftCost cost,int preferred,out uint err)
    {
        err=4;
        var inv=GetInventory(row);
        if(cost.Gold<0 || cost.Count<0 || inv.Any(i=>i.Count<=0) ||
           inv.Select(i=>i.Slot).Distinct().Count()!=inv.Count)return null;
        int gold=GetGold(row);
        if(cost.Gold>gold){err=1;return null;}
        string json=row.StateJson;
        if(cost.Count>0)
        {
            var debit=new List<(uint,int,long,long)>();
            long need=cost.Count;
            foreach(var p in inv.Where(i=>i.ItemId==cost.Material).OrderByDescending(i=>i.Slot==preferred).ThenBy(i=>i.Slot))
            {
                if(!PalaceSource(row,p.Slot,p.ItemId))continue;
                long pay=Math.Min(need,p.Count);
                debit.Add((0u,p.Slot,p.ItemId,pay));
                need-=pay;
                if(need==0)break;
            }
            if(need!=0){err=2;return null;}
            var root=PrepareBagRemoval(row,debit,out var after);
            if(root==null)return null;
            json=WithInventory(root.ToJsonString(),after);
        }
        err=0;
        return WithGold(json,gold-cost.Gold);
    }

    private static bool ValidJadeItem(JadeItem item) => item.Raw is {Length:153} &&
        BitConverter.ToUInt32(item.Raw,2)==item.ItemId && JadeInventory.IsJade(item.ItemId);

    private static string OddAttachState(MiangCatalog.OddDef odd, byte[] raw)
    {
        if (odd.Attach == "trade") return "trade";
        return raw[13] == 0 ? "unseal" : "seal";
    }

    public MiangCraftOutcome CommitMiangOddCompound(CharRow expected, byte materialMode, int slotA, int idA, int slotB, int idB, int materialSlot)
    {
        if (materialMode>1 || slotA == slotB || slotA < 0 || slotA > 199 || slotB < 0 || slotB > 199)
            return new(null, 4, -1, 0);

        var cat = MiangCatalog.Current;
        var jades = JadeInventory.Read(expected);
        var itemA = jades.FirstOrDefault(i => i.Slot == slotA);
        var itemB = jades.FirstOrDefault(i => i.Slot == slotB);
        if (itemA==null || itemB==null || !ValidJadeItem(itemA) || !ValidJadeItem(itemB) ||
            jades.Select(i=>i.Slot).Distinct().Count()!=jades.Count || (idA != 0 && itemA.ItemId != idA) || (idB != 0 && itemB.ItemId != idB))
            return new(null, 4, -1, 0);

        var oddA = cat.FindOdd(itemA.ItemId);
        var oddB = cat.FindOdd(itemB.ItemId);
        if(oddA==null || oddB==null || oddA.Real!=oddB.Real ||
           !cat.CompleteOdd(itemA.Raw) || !cat.CompleteOdd(itemB.Raw))
            return new(null, 4, -1, 0);

        var higher = MiangCatalog.RarityRank(oddA.Rarity) >= MiangCatalog.RarityRank(oddB.Rarity) ? oddA : oddB;
        var cost = cat.GetCompoundCost(higher, materialMode == 1);
        if (cost == null) return new(null, 4, -1, 0);

        if (ChargeMiangCost(expected,cost,materialSlot,out uint err) is not {} paid)
            return new(null, err, -1, 0);

        // Roll attach type
        var attachRates = cat.GetCompoundRates(oddA.Real, "trade", OddAttachState(oddA, itemA.Raw), OddAttachState(oddB, itemB.Raw));
        string attach = new[] { "trade", "seal", "unseal" }[MiangCatalog.PickWeight(attachRates)];

        // Roll rank / rarity
        MiangCatalog.VirtualAlgorithm? vAlg = null;
        int rank;
        if (oddA.Real)
        {
            var rRates = cat.GetCompoundRates(true, "rarity", MiangCatalog.RarityName(oddA.Rarity), MiangCatalog.RarityName(oddB.Rarity));
            rank = MiangCatalog.PickWeight(rRates) + 1;
        }
        else
        {
            var algs = cat.Data.VirtualAlgorithms;
            vAlg = algs[MiangCatalog.PickWeight(algs.Select(a => a.Weight).ToArray())];
            int baseRank = vAlg.Grade.StartsWith("random_grade", StringComparison.Ordinal)
                ? 1 + RandomNumberGenerator.GetInt32(2)
                : Math.Max(MiangCatalog.RarityRank(oddA.Rarity), MiangCatalog.RarityRank(oddB.Rarity));
            int delta = vAlg.Grade.EndsWith("_p", StringComparison.Ordinal) ? 1 : (vAlg.Grade.EndsWith("_m", StringComparison.Ordinal) ? -1 : 0);
            rank = Math.Clamp(baseRank + delta, 1, 2);
        }

        int? pickOne = vAlg?.Options == "random_1pick" ? RandomNumberGenerator.GetInt32(2) : null;
        var templates = (oddA.Real ? cat.Data.RealOddTemplates : cat.Data.VirtualOddTemplates)
            .Where(t => t.Attach == attach && t.Rank == rank)
            .ToArray();

        if (!oddA.Real)
        {
            var allowedMounts = (pickOne == 0 ? oddA.Mounts : pickOne == 1 ? oddB.Mounts : oddA.Mounts.Concat(oddB.Mounts)).ToHashSet();
            var filtered = templates.Where(t => t.Mounts.All(allowedMounts.Contains)).ToArray();
            if (filtered.Length > 0) templates = filtered;
        }
        if (templates.Length == 0) return new(null, 4, -1, 0);

        var chosenTpl = templates[RandomNumberGenerator.GetInt32(templates.Length)];
        var resOdd = cat.FindOdd(chosenTpl.ItemId);
        if (resOdd == null) return new(null, 4, -1, 0);

        var raw = new byte[153];
        BitConverter.GetBytes((uint)chosenTpl.ItemId).CopyTo(raw, 2);
        BitConverter.GetBytes(999999998u).CopyTo(raw, 6);
        raw[13] = (byte)(attach == "seal" ? 1 : 0);

        var srcRawA = pickOne == 1 ? itemB.Raw : itemA.Raw;
        var srcRawB = pickOne.HasValue ? new byte[153] : itemB.Raw;
        var pool = new List<(byte Val, byte Type)>();
        for (int i = 0; i < 4; i++)
        {
            if (srcRawA[128 + i] != 0) pool.Add((srcRawA[132 + i], srcRawA[128 + i]));
            if (srcRawB[128 + i] != 0) pool.Add((srcRawB[132 + i], srcRawB[128 + i]));
        }
        // Shuffle pool
        for (int i = pool.Count - 1; i > 0; i--)
        {
            int j = RandomNumberGenerator.GetInt32(i + 1);
            (pool[i], pool[j]) = (pool[j], pool[i]);
        }

        var optDefs = oddA.Real ? cat.Data.RealOddOptions : cat.Data.VirtualOddOptions;
        for (int i = 0; i < rank && pool.Count > 0; i++)
        {
            var candidates = oddA.Real
                ? pool
                : pool.Where(p => optDefs.Any(o => o.Id == p.Type && o.Mount == resOdd.Mounts[Math.Min(i, resOdd.Mounts.Length - 1)])).ToList();
            if (candidates.Count == 0) continue;
            var picked = candidates[i % candidates.Count];
            raw[128 + i] = picked.Type;
            raw[132 + i] = vAlg?.Options == "divide_pick" ? (byte)Math.Max(1, picked.Val / 2) : picked.Val;
        }

        int power = oddA.Real
            ? Enumerable.Range(0, 4).Sum(k => Math.Abs((int)(sbyte)raw[132 + k])) * cat.Data.PowerSeparation
            : cat.VirtualOddPower(raw);
        if(!oddA.Real && power<=0)return new(null,4,-1,0);
        BinaryPrimitives.WriteUInt16LittleEndian(raw.AsSpan(136), (ushort)Math.Min(power, 65535));

        jades.RemoveAll(i => i.Slot == slotA || i.Slot == slotB);
        int outSlot = JadeInventory.FreeSlot(jades);
        if (outSlot < 0) return new(null, 4, -1, 0);
        BitConverter.GetBytes((ushort)outSlot).CopyTo(raw, 0);
        jades.Add(new(outSlot, chosenTpl.ItemId, raw));

        string nextState = JadeInventory.WriteState(paid,jades);
        if(!ActivitySwitches.Enabled(2535))return new(null,4,-1,0);
        var saved = CommitCharacterState(expected, nextState);
        return saved == null ? new(null, 4, -1, 0) : new(saved, 0, outSlot, chosenTpl.ItemId);
    }

    public MiangCraftOutcome CommitMiangOddSeal(CharRow expected, int slot, int itemId, int materialSlot)
    {
        if (slot < 0 || slot > 199) return new(null, 4, -1, 0);
        var cat = MiangCatalog.Current;
        var jades = JadeInventory.Read(expected);
        var target = jades.FirstOrDefault(i => i.Slot == slot);
        if (target==null || !ValidJadeItem(target) || jades.Select(i=>i.Slot).Distinct().Count()!=jades.Count ||
            (itemId != 0 && target.ItemId != itemId)) return new(null, 4, -1, 0);
        var odd = cat.FindOdd(target.ItemId);
        if (odd == null || odd.Attach != "sealing" || target.Raw[13] != 0) return new(null, 4, -1, 0);

        if(!cat.CompleteOdd(target.Raw))return new(null,4,-1,0);
        var cost = cat.SealCost(odd, target.Raw);
        if(cost.Count<=0)return new(null,4,-1,0);
        if (ChargeMiangCost(expected,cost,materialSlot,out uint err) is not {} paid)
            return new(null, err, -1, 0);

        var raw = (byte[])target.Raw.Clone();
        raw[13] = 1;
        jades.Remove(target);
        jades.Add(target with { Raw = raw });

        string nextState = JadeInventory.WriteState(paid,jades);
        if(!ActivitySwitches.Enabled(2535))return new(null,4,-1,0);
        var saved = CommitCharacterState(expected, nextState);
        return saved == null ? new(null, 4, -1, 0) : new(saved, 0, slot, target.ItemId);
    }

    public MiangCraftOutcome CommitMiangCompassCompound(CharRow expected, IReadOnlyList<(int Slot, int ItemId)> sources)
    {
        if (sources.Count != 4 || sources.Select(s => s.Slot).Distinct().Count() != 4)
            return new(null, 4, -1, 0);

        var cat = MiangCatalog.Current;
        var compasses = JadeInventory.ReadCompasses(expected);
        if(compasses.Select(p=>p.Slot).Distinct().Count()!=compasses.Count)return new(null,4,-1,0);
        var defs = new List<MiangCatalog.CompassDef>();
        foreach (var (slot, id) in sources)
        {
            var item = compasses.FirstOrDefault(i => i.Slot == slot);
            if(item==null || !ValidCompass(item) || (id!=0 && item.ItemId!=id))
                return new(null,4,-1,0);
            var def = cat.FindCompass(item.ItemId);
            if (def == null || def.Damaged || def.Special || def.Trade) return new(null, 4, -1, 0);
            defs.Add(def);
        }
        if (defs.Any(d => d.Floor != defs[0].Floor || d.Party != defs[0].Party))
            return new(null, 4, -1, 0);

        // [compass trade type fusion] maps account-bound tickets to tradable tickets at +0, +1 or +2.
        int delta = MiangCatalog.PickWeight(cat.Data.CompassUpgradeRates);
        int nextFloor = Math.Min(18, defs[0].Floor + delta);
        var pool = cat.FloorsById[nextFloor].Compasses.Where(c => c.Trade && !c.Damaged && !c.Special && c.Party == defs[0].Party).ToArray();
        if (pool.Length == 0) return new(null, 4, -1, 0);
        var chosen = pool[RandomNumberGenerator.GetInt32(pool.Length)];

        var slotSet = sources.Select(s => s.Slot).ToHashSet();
        compasses.RemoveAll(c => slotSet.Contains(c.Slot));
        int outSlot = JadeInventory.FreeCompassSlot(compasses);
        if (outSlot < 0) return new(null, 4, -1, 0);
        var raw = cat.CreateCompassRaw(chosen.ItemId);
        BitConverter.GetBytes((ushort)outSlot).CopyTo(raw, 0);
        compasses.Add(new(outSlot, chosen.ItemId, raw));

        if(!ActivitySwitches.Enabled(2535))return new(null,4,-1,0);
        var saved = CommitCharacterState(expected, JadeInventory.WriteCompassState(expected.StateJson, compasses));
        return saved == null ? new(null, 4, -1, 0) : new(saved, 0, outSlot, chosen.ItemId);
    }

    public MiangCraftOutcome CommitMiangCompassFusion(CharRow expected, int compassSlot, int compassId, int sacrificeOddSlot)
    {
        if (compassSlot < 0 || compassSlot > 99 || sacrificeOddSlot < 0 || sacrificeOddSlot > 199)
            return new(null, 4, -1, 0);

        var cat = MiangCatalog.Current;
        var compasses = JadeInventory.ReadCompasses(expected);
        var jades = JadeInventory.Read(expected);
        var target = compasses.FirstOrDefault(i => i.Slot == compassSlot);
        var sacrifice = jades.FirstOrDefault(i => i.Slot == sacrificeOddSlot);
        if(target==null || sacrifice==null || !ValidCompass(target) || !ValidJadeItem(sacrifice) ||
           compasses.Select(p=>p.Slot).Distinct().Count()!=compasses.Count ||
           jades.Select(p=>p.Slot).Distinct().Count()!=jades.Count ||
           compassId!=0 && target.ItemId!=compassId)
            return new(null, 4, -1, 0);

        var cDef = cat.FindCompass(target.ItemId);
        var odd = cat.FindOdd(sacrifice.ItemId);
        if (cDef == null || odd == null || cDef.Damaged || cDef.Special || !cat.CompleteOdd(sacrifice.Raw))
            return new(null, 4, -1, 0);

        var raw = (byte[])target.Raw.Clone();
        if (odd.Real)
        {
            if(!cat.RerollLine(cDef,raw,odd.Rarity))return new(null,4,-1,0);
        }
        else
        {
            var floor = cat.FloorsById[cDef.Floor];
            ushort current = BinaryPrimitives.ReadUInt16LittleEndian(raw.AsSpan(138));
            if (current >= MiangCatalog.FusionLimit(floor)) return new(null, 4, -1, 0);
            int power=cat.VirtualOddPower(sacrifice.Raw);
            if(power<=0)return new(null,4,-1,0);
            MiangCatalog.WriteSpawnCounts(cDef,floor,raw,current+power);
        }

        compasses.Remove(target);
        compasses.Add(target with { Raw = raw });
        jades.Remove(sacrifice);

        string nextState = JadeInventory.WriteState(JadeInventory.WriteCompassState(expected.StateJson, compasses), jades);
        if(!ActivitySwitches.Enabled(2535))return new(null,4,-1,0);
        var saved = CommitCharacterState(expected, nextState);
        return saved == null ? new(null, 4, -1, 0) : new(saved, 0, compassSlot, target.ItemId);
    }

}
