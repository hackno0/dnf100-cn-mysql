using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace FreshRoot;

// 刃影之歌活动角色限制 + 专属任务目录加载（限制/兑换线，2026-12-12）。
//
// 状态契约（server-plan.md §6 方案 A，核心线 CharStore.BladeSong.cs 负责创建时写入，
// 本文件只读 + 做转换/兑换/领奖三类事务，不改核心线文件）：
//   StateJson["blade_song"] = {
//     "v":1, "created":<unix>, "train_level":0, "train_exp":0, "badges":0,
//     "cleared_stages":[], "claimed":[],
//     // 以下为本线追加，核心线创建时可不写，缺失按未转换处理：
//     "converted":false, "converted_reason":"level100"|"event_end", "converted_at":<unix>,
//     "shop":{"counts":{"<itemId>":n},"weekly":{"<itemId>":"2026-W50:n"}},
//     "receipts":{"<幂等键>":<unix>}
//   }
// 标记 = blade_song 键存在。限制中 = 有标记 && 未 converted && 等级<100 && 活动未结束。
// 满 100 或活动结束即转正常角色：converted=true（保留 blade_song 历史，兑换/领奖记录不丢）。
// 徽记货币以背包物品 490022512 为准（PVF stk 原文），blade_song.badges 不作货币，避免双账。
public static class BladeSongRestrictions
{
    public const long BadgeItemId = 490022512;
    // 活动编号候选 2107（PVF control panel event_2107_song_of_blade，protocol/FINDINGS.md §1，
    // 强候选未实测）。只用于读 ActivityControl 的结束时间；条目不存在时不判活动结束。
    public const ushort EventActivityId = 2107;

    // etc [acceptable quest list] 原文（pvf/curated/characgrowtheventdungeon.etc.txt）：
    // 限制中的活动角色只能接这些任务。
    public static readonly uint[] AcceptableQuestIds =
    {
        12443,12444,12445,12446,
        12450,12451,12452,12453,12454,12455,12456,12457,12458,12459,12460,12461,
        649,650,674,675,2635,2636,
        12486,12487,12488,12489,12490,12491,12492,12493,12494,12495,12496,12497
    };
    private static readonly HashSet<uint> AcceptableSet = new(AcceptableQuestIds);

    // 刃影专属任务（只有活动角色可接）：指引 12443-12446 + 剧情 12450-12461 + 未映射 12486-12497。
    public static bool IsBladeQuest(uint id) =>
        id is >= 12443 and <= 12446 || id is >= 12450 and <= 12461 || id is >= 12486 and <= 12497;

    // 12486-12497：quest.lst 无登记、已提取 .qst 无原文（pvf/README-pvf.md §5），
    // 等级/前置没查到，不猜、不进可接列表；op31 收到也拒绝并打 DIAG。
    public static bool IsUnmappedBladeQuest(uint id) => id is >= 12486 and <= 12497;

    public sealed record Info(bool IsBlade, bool Converted, string ConvertedReason,
        int TrainLevel, long TrainExp, string[] Claimed);

    private static readonly Info NotBlade = new(false, false, "", 0, 0, Array.Empty<string>());

    public static Info Parse(CharRow row)
    {
        if (row == null) return NotBlade;
        try
        {
            using var doc = JsonDocument.Parse(row.StateJson);
            if (!doc.RootElement.TryGetProperty("blade_song", out var b) || b.ValueKind != JsonValueKind.Object)
                return NotBlade;
            bool converted = b.TryGetProperty("converted", out var c) && c.ValueKind == JsonValueKind.True;
            string reason = b.TryGetProperty("converted_reason", out var r) && r.ValueKind == JsonValueKind.String
                ? r.GetString() ?? "" : "";
            int train = ReadInt(b, "train_level", ReadInt(b, "trainLevel", 0));
            long trainExp = ReadLong(b, "train_exp", ReadLong(b, "trainExp", 0));
            string[] claimed = b.TryGetProperty("claimed", out var cl) && cl.ValueKind == JsonValueKind.Array
                ? cl.EnumerateArray().Where(e => e.ValueKind == JsonValueKind.String)
                    .Select(e => e.GetString() ?? "").Where(s => s.Length > 0).ToArray()
                : Array.Empty<string>();
            return new Info(true, converted, reason, train, trainExp, claimed);
        }
        catch { return NotBlade; }
    }

    private static int ReadInt(JsonElement o, string key, int fallback) =>
        o.TryGetProperty(key, out var v) && v.ValueKind == JsonValueKind.Number && v.TryGetInt32(out var n) ? n : fallback;
    private static long ReadLong(JsonElement o, string key, long fallback) =>
        o.TryGetProperty(key, out var v) && v.ValueKind == JsonValueKind.Number && v.TryGetInt64(out var n) ? n : fallback;

    public static bool IsBladeSongChar(CharRow row) => Parse(row).IsBlade;

    // 限制中：Lv100 前 + 活动未结束 + 未转换。等级以 CharRow.Level 投影为准，
    // 所以刚升到 100 还没落 converted 标记时限制也立即解除。
    public static bool IsRestricted(CharRow row, bool eventEnded = false)
    {
        if (row == null || row.Level >= 100 || eventEnded) return false;
        var info = Parse(row);
        return RestrictedAt(info,row.Level,eventEnded);
    }

    private static bool RestrictedAt(Info info,int level,bool eventEnded) =>
        level < 100 && !eventEnded && info.IsBlade && !info.Converted;

    // 禁删：活动期间（限制中）不能删；转正常后可删（官方：活动期间活动角色无法删除）。
    public static bool CanDelete(CharRow row, bool eventEnded = false) => !IsRestricted(row, eventEnded);

    // 组队：任一方限制中即禁（etc [system constraints] [party]/[party quick]）。
    public static bool CanParty(CharRow a, CharRow b, bool eventEnded = false) =>
        !IsRestricted(a, eventEnded) && (b == null || !IsRestricted(b, eventEnded));

    // 接任务：专属任务只有活动角色（含已转换）可接；限制中的活动角色只能接 acceptable list。
    public static bool CanAcceptQuest(CharRow row, uint questId, bool eventEnded = false) =>
        row != null && AllowsQuest(Parse(row),row.Level,questId,eventEnded);

    internal static bool AllowsQuest(Info info,int level,uint questId,bool eventEnded = false)
    {
        if (IsBladeQuest(questId) && !info.IsBlade) return false;
        if (IsUnmappedBladeQuest(questId)) return false;
        if (RestrictedAt(info,level,eventEnded) && !AcceptableSet.Contains(questId)) return false;
        return true;
    }

    public static long BadgeBalance(CharRow row) =>
        row == null ? 0 : CharStore.GetInventory(row).Where(i => i.ItemId == BadgeItemId).Sum(i => i.Count);

    // 常开规则下，GM 暂停或旧档期到期都不将活动角色强制转正。
    // 正常毕业仍走原来的等级、任务和主动转换流程。
    public static bool EventEnded(DateTimeOffset now, ActivityControl activities = null) => false;
    // ---- blade-shop.json 里的限制相关配置（兑换表本体在 GameServer.BladeSongShop.cs）----
    public sealed record BladeConfig(DateTimeOffset? EventEndUtc, uint[] AllowedTowns);
    private static readonly Lazy<BladeConfig> Config = new(() =>
    {
        try
        {
            using var doc = LoadEmbeddedJson("blade-shop.json");
            if (doc == null) return new BladeConfig(null, Array.Empty<uint>());
            var root = doc.RootElement;
            DateTimeOffset? end = root.TryGetProperty("EventEndUtc", out var e) && e.ValueKind == JsonValueKind.String
                && DateTimeOffset.TryParse(e.GetString(), CultureInfo.InvariantCulture,
                    DateTimeStyles.AssumeUniversal, out var parsed) ? parsed : null;
            uint[] towns = root.TryGetProperty("AllowedTowns", out var t) && t.ValueKind == JsonValueKind.Array
                ? t.EnumerateArray().Where(x => x.ValueKind == JsonValueKind.Number && x.TryGetUInt32(out _))
                    .Select(x => x.GetUInt32()).ToArray()
                : Array.Empty<uint>();
            return new BladeConfig(end, towns);
        }
        catch { return new BladeConfig(null, Array.Empty<uint>()); }
    });

    // 专属城镇白名单：PVF town.lst 没查到无名镇 town id（无名镇是地下城 100002459），
    // 配置为空时不拦截城镇移动（只打 DIAG）；核心线定下城镇后填 blade-shop.json 即可生效。
    public static uint[] AllowedTowns => Config.Value.AllowedTowns;
    public static bool TownAllowed(uint town)
    {
        var towns = AllowedTowns;
        return towns.Length == 0 || towns.Contains(town);
    }

    // ---- 专属任务目录（blade-quest-catalog.json，缺失时用内置表兜底）----
    public sealed record BladeQuestEntry(uint Id, int Min, int Max, string Job, string Grade,
        uint[] Previous, int Grow, string Name);

    // 内置兜底与 blade-quest-catalog.json 同源：12450-12461=blade_act_01..12
    // （act_02 pre=12450、relation 链逐条指向下一 ID、act_12 pre=12460、guide_01 pre=12461，链闭合）；
    // 12443-12446=guide_episode_01..04（与 quest-catalog.json 现有四条核对一致）。
    private static readonly BladeQuestEntry[] BuiltinQuests =
    {
        new(12443,17,10000,"`[at swordman]`","`[episode]`",new uint[]{12461},5,"波西亚的指引 (1/4)"),
        new(12444,17,10000,"`[at swordman]`","`[episode]`",new uint[]{12443},5,"波西亚的指引 (2/4)"),
        new(12445,17,10000,"`[at swordman]`","`[episode]`",new uint[]{12444},5,"波西亚的指引 (3/4)"),
        new(12446,17,10000,"`[at swordman]`","`[episode]`",new uint[]{12445},5,"波西亚的指引 (4/4)"),
        new(12450,1,10000,"`[at swordman]`","`[epic]`",Array.Empty<uint>(),5,"无名镇"),
        new(12451,3,10000,"`[at swordman]`","`[epic]`",new uint[]{12450},5,"访客们"),
        new(12452,3,10000,"`[at swordman]`","`[epic]`",new uint[]{12451},5,"不祥的征兆"),
        new(12453,5,10000,"`[at swordman]`","`[epic]`",new uint[]{12452},5,"坠落"),
        new(12454,5,10000,"`[at swordman]`","`[epic]`",new uint[]{12453},5,"自己的路"),
        new(12455,8,10000,"`[at swordman]`","`[epic]`",new uint[]{12454},5,"孽缘的尽头"),
        new(12456,8,10000,"`[at swordman]`","`[epic]`",new uint[]{12455},5,"监狱之狼"),
        new(12457,11,10000,"`[at swordman]`","`[epic]`",new uint[]{12456},5,"雪山之影"),
        new(12458,13,10000,"`[at swordman]`","`[epic]`",new uint[]{12457},5,"无尽的追击"),
        new(12459,15,10000,"`[at swordman]`","`[epic]`",new uint[]{12458},5,"绝密区域的动乱"),
        new(12460,15,10000,"`[at swordman]`","`[epic]`",new uint[]{12459},5,"冒险家的名字"),
        new(12461,17,10000,"`[at swordman]`","`[epic]`",new uint[]{12460},5,"新的相遇和开始"),
    };

    private static readonly Lazy<BladeQuestEntry[]> Catalog = new(() =>
    {
        try
        {
            using var doc = LoadEmbeddedJson("blade-quest-catalog.json");
            if (doc == null || !doc.RootElement.TryGetProperty("Quests", out var quests)
                || quests.ValueKind != JsonValueKind.Array)
                return BuiltinQuests;
            var list = new List<BladeQuestEntry>();
            foreach (var q in quests.EnumerateArray())
            {
                if (!q.TryGetProperty("Id", out var idEl) || !idEl.TryGetUInt32(out var id)) continue;
                uint[] prev = q.TryGetProperty("Previous", out var p) && p.ValueKind == JsonValueKind.Array
                    ? p.EnumerateArray().Where(x => x.TryGetUInt32(out _)).Select(x => x.GetUInt32()).ToArray()
                    : Array.Empty<uint>();
                list.Add(new BladeQuestEntry(id,
                    ReadInt(q, "Min", 1), ReadInt(q, "Max", 10000),
                    q.TryGetProperty("Job", out var j) && j.ValueKind == JsonValueKind.String ? j.GetString() ?? "" : "",
                    q.TryGetProperty("Grade", out var g) && g.ValueKind == JsonValueKind.String ? g.GetString() ?? "" : "",
                    prev, ReadInt(q, "Grow", -1),
                    q.TryGetProperty("Name", out var n) && n.ValueKind == JsonValueKind.String ? n.GetString() ?? "" : ""));
            }
            return list.Count > 0 ? list.ToArray() : BuiltinQuests;
        }
        catch { return BuiltinQuests; }
    });

    public static IReadOnlyList<BladeQuestEntry> QuestEntries => Catalog.Value;

    // EmbeddedResource 可能还没在 csproj 登记（副本里无 csproj），缺失返回 null 走内置兜底，不崩。
    internal static JsonDocument LoadEmbeddedJson(string fileName)
    {
        var asm = typeof(BladeSongRestrictions).Assembly;
        string name = asm.GetManifestResourceNames()
            .FirstOrDefault(n => n.EndsWith(fileName, StringComparison.OrdinalIgnoreCase));
        if (name == null) return null;
        using var input = asm.GetManifestResourceStream(name);
        if (input == null) return null;
        using var reader = new StreamReader(input);
        return JsonDocument.Parse(reader.ReadToEnd());
    }
}

// 刃影事务（CharStore partial）：转换 / 徽记兑换 / 奖励领取。
// 全部走 CommitCharacterState 的 CAS 原子提交（与 CharStore.Gifts.cs 同一机制），
// 背包扣发与 blade_song 记录同事务，仿 SaveBattlePass 的幂等做法：
// receiptKey 已存在直接回 AlreadyDone，不重复扣发；CAS 冲突回 Conflict，调用方重读重试。
public sealed partial class CharStore
{
    public enum BladeSongTxResult
    {
        Ok, AlreadyDone, NotBlade, InsufficientBadge, LimitReached,
        AlreadyClaimed, BagFull, Conflict, Invalid
    }

    public sealed record BladeSongTx(BladeSongTxResult Result, CharRow Row,
        List<(int Slot, long Item, long Count)> Updates);

    private static JsonObject BladeSongObject(JsonObject root, bool create)
    {
        if (root["blade_song"] is JsonObject existing) return existing;
        if (!create) return null;
        var created = new JsonObject { ["v"] = 1, ["created"] = DateTimeOffset.UtcNow.ToUnixTimeSeconds() };
        root["blade_song"] = created;
        return created;
    }

    private static bool BladeSongHasReceipt(JsonObject blade, string receiptKey) =>
        !string.IsNullOrEmpty(receiptKey)
        && blade?["receipts"] is JsonObject receipts
        && receipts.ContainsKey(receiptKey);

    private static void BladeSongAddReceipt(JsonObject blade, string receiptKey)
    {
        if (string.IsNullOrEmpty(receiptKey)) return;
        if (blade["receipts"] is not JsonObject receipts)
        {
            receipts = new JsonObject();
            blade["receipts"] = receipts;
        }
        receipts[receiptKey] = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
    }

    // 满 100 / 活动结束未满 100 -> 转正常角色。幂等：已转换或非活动角色直接返回原行。
    // 返回 (Row, Changed, Reason)；Row=null 表示 CAS 冲突，调用方应重读后再试。
    public (CharRow Row, bool Changed, string Reason) BladeSongConvertIfNeeded(CharRow row, bool eventEnded)
    {
        var info = BladeSongRestrictions.Parse(row);
        if (!info.IsBlade || info.Converted) return (row, false, "");
        string reason = row.Level >= 100 ? "level100" : eventEnded ? "event_end" : "";
        if (reason.Length == 0) return (row, false, "");
        JsonObject root;
        try { root = JsonNode.Parse(row.StateJson)?.AsObject() ?? new JsonObject(); }
        catch { return (null, false, reason); }
        var blade = BladeSongObject(root, create: false);
        if (blade == null) return (row, false, "");
        blade["converted"] = true;
        blade["converted_reason"] = reason;
        blade["converted_at"] = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        var saved = CommitCharacterState(row, root.ToJsonString());
        if (saved != null)
            _log.Write($"DIAG blade-song-convert char={row.Id} name={row.Name} level={row.Level} reason={reason}");
        return (saved, saved != null, reason);
    }

    // 背包加物品（仿 SaveBattlePass 的发放段）：非装备堆叠，装备进 9-64，其余按 CategoryRange。
    private static bool BladeSongGrant(List<(int Slot, long ItemId, long Count)> inventory,
        long itemId, long count, List<(int Slot, long Item, long Count)> updates)
    {
        if (itemId <= 0 || count <= 0) return false;
        bool gear = IsKnownEquipment(itemId);
        int at = gear ? -1 : inventory.FindIndex(i => i.ItemId == itemId);
        if (at >= 0)
        {
            var old = inventory[at];
            long total = checked(old.Count + count);
            if (total > int.MaxValue) return false;
            inventory[at] = (old.Slot, old.ItemId, total);
            updates.Add((old.Slot, itemId, total));
            return true;
        }
        var range = gear ? (Start: 9, End: 64) : CategoryRange(itemId);
        int slot = FirstFreeSlot(inventory.Select(i => i.Slot).ToHashSet(), range.Start, range.End);
        if (slot < 0) return false;
        inventory.Add((slot, itemId, count));
        updates.Add((slot, itemId, count));
        return true;
    }

    private static bool BladeSongConsume(List<(int Slot, long ItemId, long Count)> inventory,
        long itemId, long count, List<(int Slot, long Item, long Count)> updates)
    {
        if (inventory.Where(i => i.ItemId == itemId).Sum(i => i.Count) < count) return false;
        long left = count;
        for (int i = inventory.Count - 1; i >= 0 && left > 0; i--)
        {
            if (inventory[i].ItemId != itemId) continue;
            var old = inventory[i];
            long take = Math.Min(old.Count, left);
            left -= take;
            if (old.Count == take)
            {
                inventory.RemoveAt(i);
                updates.Add((old.Slot, 0, 0));
            }
            else
            {
                inventory[i] = (old.Slot, old.ItemId, old.Count - take);
                updates.Add((old.Slot, itemId, old.Count - take));
            }
        }
        return left == 0;
    }

    // 徽记兑换事务：扣徽记 + 发物品 + 限购计数 + 幂等收据，同事务提交。
    // limitKind: "weekly"（character 每周）/ "accumulate"（character 累计）/ "none"。
    public BladeSongTx BladeSongExchangeTx(CharRow expected, long grantItem, int grantCount,
        long badgeCost, string limitKind, int limitCount, string receiptKey, DateTimeOffset now)
    {
        var none = new List<(int, long, long)>();
        if (expected == null || grantItem <= 0 || grantCount <= 0 || badgeCost < 0)
            return new BladeSongTx(BladeSongTxResult.Invalid, expected, none);
        if (!BladeSongRestrictions.IsBladeSongChar(expected))
            return new BladeSongTx(BladeSongTxResult.NotBlade, expected, none);
        JsonObject root;
        try { root = JsonNode.Parse(expected.StateJson)?.AsObject() ?? new JsonObject(); }
        catch { return new BladeSongTx(BladeSongTxResult.Invalid, expected, none); }
        var blade = BladeSongObject(root, create: false);
        if (blade == null) return new BladeSongTx(BladeSongTxResult.NotBlade, expected, none);
        if (BladeSongHasReceipt(blade, receiptKey))
            return new BladeSongTx(BladeSongTxResult.AlreadyDone, expected, none);

        // 限购计数（PVF [purchase limit] character weekly/accumulate）
        if (blade["shop"] is not JsonObject shop) { shop = new JsonObject(); blade["shop"] = shop; }
        string itemKey = grantItem.ToString(CultureInfo.InvariantCulture);
        string weekKey = $"{ISOWeek.GetYear(now.UtcDateTime)}-W{ISOWeek.GetWeekOfYear(now.UtcDateTime):D2}";
        if (limitKind == "weekly" && limitCount > 0)
        {
            if (shop["weekly"] is not JsonObject weekly) { weekly = new JsonObject(); shop["weekly"] = weekly; }
            string cur = weekly[itemKey]?.GetValue<string>() ?? "";
            int used = cur.StartsWith(weekKey + ":", StringComparison.Ordinal)
                && int.TryParse(cur.Substring(weekKey.Length + 1), out var n) ? n : 0;
            if (used + grantCount > limitCount)
                return new BladeSongTx(BladeSongTxResult.LimitReached, expected, none);
            weekly[itemKey] = $"{weekKey}:{used + grantCount}";
        }
        else if (limitKind == "accumulate" && limitCount > 0)
        {
            if (shop["counts"] is not JsonObject counts) { counts = new JsonObject(); shop["counts"] = counts; }
            int used = counts[itemKey]?.GetValue<int>() ?? 0;
            if (used + grantCount > limitCount)
                return new BladeSongTx(BladeSongTxResult.LimitReached, expected, none);
            counts[itemKey] = used + grantCount;
        }

        var inventory = GetInventory(expected);
        var updates = new List<(int Slot, long Item, long Count)>();
        if (badgeCost > 0 && !BladeSongConsume(inventory, BladeSongRestrictions.BadgeItemId,
                checked(badgeCost * grantCount), updates))
            return new BladeSongTx(BladeSongTxResult.InsufficientBadge, expected, none);
        if (!BladeSongGrant(inventory, grantItem, grantCount, updates))
            return new BladeSongTx(BladeSongTxResult.BagFull, expected, none);

        BladeSongAddReceipt(blade, receiptKey);
        string state = WithInventory(root.ToJsonString(), inventory);
        var saved = CommitCharacterState(expected, state);
        if (saved == null) return new BladeSongTx(BladeSongTxResult.Conflict, null, none);
        _log.Write($"DIAG blade-song-exchange char={expected.Id} item={grantItem} count={grantCount} badgeCost={badgeCost * grantCount} receipt={receiptKey}");
        return new BladeSongTx(BladeSongTxResult.Ok, saved, updates);
    }

    // 奖励领取事务（升级礼盒/修炼奖励）：claimed 标记 + 发物品 + 幂等收据，同事务提交。
    public BladeSongTx BladeSongClaimTx(CharRow expected, string claimId,
        IReadOnlyList<(long Item, int Count)> grants, string receiptKey)
    {
        var none = new List<(int, long, long)>();
        if (expected == null || string.IsNullOrEmpty(claimId) || grants == null || grants.Count == 0)
            return new BladeSongTx(BladeSongTxResult.Invalid, expected, none);
        if (!BladeSongRestrictions.IsBladeSongChar(expected))
            return new BladeSongTx(BladeSongTxResult.NotBlade, expected, none);
        JsonObject root;
        try { root = JsonNode.Parse(expected.StateJson)?.AsObject() ?? new JsonObject(); }
        catch { return new BladeSongTx(BladeSongTxResult.Invalid, expected, none); }
        var blade = BladeSongObject(root, create: false);
        if (blade == null) return new BladeSongTx(BladeSongTxResult.NotBlade, expected, none);
        if (BladeSongHasReceipt(blade, receiptKey))
            return new BladeSongTx(BladeSongTxResult.AlreadyDone, expected, none);
        if (blade["claimed"] is not JsonArray claimed) { claimed = new JsonArray(); blade["claimed"] = claimed; }
        if (claimed.Any(c => c?.GetValue<string>() == claimId))
            return new BladeSongTx(BladeSongTxResult.AlreadyClaimed, expected, none);

        var inventory = GetInventory(expected);
        var updates = new List<(int Slot, long Item, long Count)>();
        foreach (var grant in grants)
            if (!BladeSongGrant(inventory, grant.Item, grant.Count, updates))
                return new BladeSongTx(BladeSongTxResult.BagFull, expected, none);

        claimed.Add(claimId);
        BladeSongAddReceipt(blade, receiptKey);
        string state = WithInventory(root.ToJsonString(), inventory);
        var saved = CommitCharacterState(expected, state);
        if (saved == null) return new BladeSongTx(BladeSongTxResult.Conflict, null, none);
        _log.Write($"DIAG blade-song-claim char={expected.Id} claim={claimId} items={string.Join(",", grants.Select(g => $"{g.Item}x{g.Count}"))} receipt={receiptKey}");
        return new BladeSongTx(BladeSongTxResult.Ok, saved, updates);
    }
}
