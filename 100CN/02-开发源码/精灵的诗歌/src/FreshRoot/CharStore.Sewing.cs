#nullable enable
using System;
using System.Linq;
using System.Collections.Generic;
using System.Security.Cryptography;
using System.Text.Json.Nodes;

namespace FreshRoot;

public sealed partial class CharStore
{
    internal const long SewingMachine = 490710946;
    internal const long SewingThread = 490710947;
    internal static bool SewingProduct(uint product)=>product is 1999001 or 1999002;

    internal CharRow? BuySewingBasket(CharRow expected, uint[] commodities,out string error)
    {
        error="请重新选择商城中的缝纫机或线团。";
        if (expected == null || commodities.Length is < 1 or > 32 || expected.Level < 1) return null;
        int balance = GetCera(expected);
        var inv = GetInventory(expected);
        foreach (var group in commodities.GroupBy(c => c))
        {
            if (group.Key is not (1999001 or 1999002) ||
                !CashShopCatalog.TryGet(group.Key, out var offer) || offer == null ||
                offer.Item != (group.Key == 1999001 ? SewingMachine : SewingThread) ||
                offer.Count != 1 || offer.Cera <= 0) return null;
            if (offer.Cera > balance / group.Count()) { error="点券不足，请调整购买数量。";return null; }
            if (!PlaceInBag(expected, inv, offer.Item, group.Count(), out _))
            {
                error=offer.Item==SewingMachine ? "消耗品栏空间不足。" : "材料栏空间不足。";
                return null;
            }
            balance -= (int)offer.Cera * group.Count();
        }
        error="购买未保存，请重新打开商城。";
        string? state = WriteReceivedItems(expected, expected.StateJson, inv);
        if (state == null) return null;
        state = WithCera(state, balance);
        if (!ActivitySwitches.Enabled(427)) { error="活动已关闭。";return null; }
        return GetCera(expected with { StateJson = state }) == balance
            ? CommitCharacterState(expected, state) : null;
    }

    private sealed record SewingGroup(int Kind, int Weight, int[][] Rows);
    private static readonly Lazy<SewingGroup[]> SewingPool = new(() =>
    {
        using var f = typeof(CharStore).Assembly.GetManifestResourceStream("FreshRoot.sewing-pool.json.gz")!;
        using var z = new System.IO.Compression.GZipStream(f, System.IO.Compression.CompressionMode.Decompress);
        return System.Text.Json.JsonSerializer.Deserialize<SewingGroup[]>(z)!;
    });

    internal (CharRow? Row, int Slot, long Item, int Kind, int Tier) OpenSewing(
        CharRow expected, int sourceSlot, int keySlot,out string error)
    {
        error="请选择未上锁的奇迹缝纫机和奇迹线团。";
        if (expected == null || expected.Level < 1 || keySlot < -1 ||
            !AllowedBagPosition(expected, SewingMachine, sourceSlot)) return default;
        var before = GetInventory(expected);
        // Older baskets delivered thread into consumable or quick slots.
        var threads = before.Where(i => i.ItemId == SewingThread && i.Count > 0 &&
            (AllowedBagPosition(expected, SewingThread, i.Slot) ||
             AllowedBagPosition(expected, SewingMachine, i.Slot)) && !LockedInBag(expected, i.Slot))
            .OrderByDescending(i => i.Slot == keySlot).ThenBy(i => i.Slot).ToList();
        if (keySlot >= 0 && !threads.Any(i => i.Slot == keySlot)) return default;
        var cost = new List<(uint, int, long, long)> { (0, sourceSlot, SewingMachine, 1) };
        long remaining = 2;
        foreach (var thread in threads)
        {
            long take = Math.Min(remaining, thread.Count);
            cost.Add((0, thread.Slot, SewingThread, take));
            remaining -= take;
            if (remaining == 0) break;
        }
        if (remaining != 0) { error="需要 2 个未上锁的奇迹线团。";return default; }
        var root = PrepareBagRemoval(expected, cost, out var inv);
        if (root == null) return default;

        // Check both possible destinations before rolling. A full avatar tab
        // must not turn an unsuccessful draw into a free reroll for a box.
        error="请整理装扮栏，至少留出 1 个空位。";
        var avatars = GetAvatarInventory(expected);
        if (root["avatar_inventory"] != null &&
            (root["avatar_inventory"] is not JsonArray stored || stored.Count != avatars.Count)) return default;
        var used = avatars.Select(a => a.Slot).ToHashSet();
        int slot = FirstFreeSlot(used, 0, LastAvatarSlot(expected));
        if (used.Count != avatars.Count || slot < 0) return default;
        error="请为可能获得的礼盒腾出消耗品栏空间。";
        var pool = SewingPool.Value;
        var boxes = pool.Where(g => g.Kind == 0).SelectMany(g => g.Rows);
        var bagRange = BagRange(expected, SewingMachine);
        bool Free(int pos) => !inv.Any(i => i.Slot == pos) && !LockedForCraft(root, pos);
        if (!Enumerable.Range(bagRange.Start, bagRange.End - bagRange.Start + 1).Any(Free) &&
            !Enumerable.Range(3, 6).Any(Free) &&
            boxes.Any(r => !PlaceInBag(expected, new(inv), r[0], r[2], out _))) return default;

        int tier = 0, ticket = RandomNumberGenerator.GetInt32(pool.Sum(g => g.Weight));
        for (; tier < pool.Length - 1; tier++)
            if ((ticket -= pool[tier].Weight) < 0) break;
        var group = pool[tier];
        ticket = RandomNumberGenerator.GetInt32(group.Rows.Sum(r => r[1]));
        var reward = group.Rows.First(r => (ticket -= r[1]) < 0);
        if (group.Kind == 0)
        {
            if (!PlaceInBag(expected, inv, reward[0], reward[2], out var line)) return default;
            slot = line.Slot;
        }
        else if (group.Kind != 1) return default;

        error="成品未保存，请重新打开缝纫机。";
        var state = WriteReceivedItems(expected, root.ToJsonString(), inv);
        if (state == null) return default;
        if (group.Kind == 1)
        {
            avatars.Add((slot, reward[0], 3, DateTimeOffset.UtcNow.ToUnixTimeSeconds(),
                reward[2], AvatarOptionRules.Default(reward[0])));
            state = WithAvatarInventory(state, avatars);
            if (!GetAvatarInventory(expected with { StateJson = state })
                .SequenceEqual(avatars.OrderBy(a => a.Slot))) return default;
        }
        if (!ActivitySwitches.Enabled(427)) { error="活动已关闭。";return default; }
        var row = CommitCharacterState(expected, state);
        return (row, slot, reward[0], group.Kind, tier);
    }
}
