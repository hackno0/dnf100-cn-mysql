#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading.Tasks;

namespace FreshRoot;

public static partial class GiftCatalog
{
    // Called only with an internal dungeonspecialreward.etc group-0 roll.
    // These are generators, not boxes to remove from the player's bag.
    internal static Reward[] WeeklySpecialContents(CharRow row, int item)
    {
        if (item is not (10313337 or 10313348 or 10313357 or 10313362 or 10313338 or 10313339 or 10313340 or 10313341 or
            (>=10313349 and <=10313352) or (>=10313358 and <=10313361) or
            (>=10313363 and <=10313366) or (>=10313369 and <=10313372) or
            (>=490015896 and <=490015899) or (>=10318132 and <=10318140) or
            10319266 or 10319267 or 490017326 or (>=490019551 and <=490019557))) return [];
        var output = new List<Reward>();
        // The smart-drop files have the same two material pools as the
        // matching materials-only files, plus one job-specific equipment.
        int source = item switch
        {
            10313337 => 10313357, 10313348 => 10313362,
            10313338 => 10313358, 10313339 => 10313359,
            10313349 => 10313363, 10313350 => 10313364, _ => item
        };
        if (!Definitions.Value.TryGetValue(source, out string? text)) return [];
        ReadRandom(text, output);
        if (source != item) output.Add(new(AdventureSmartDrop.Pick(row,item is 10313337 or 10313348), 1, "equipment"));
        return output.ToArray();
    }
}

public sealed partial class CharStore
{
    internal const string WeeklyMailQueue = "pending_adventure_weekly_mail";
    private const string WeeklySpecialKey = "adventure_special_reward_daily";

    // FIX-0004. Special reward uses belong to this character, not the party
    // or account. Temple layouts share 13. A reset restores the whole quota
    // only from zero remaining, while 10314843..47 add exactly one use.
    internal static bool ChesterReset(long item) => item is >=490709248 and <=490709252 or 490709601 or 490709602;
    internal static bool ChesterTicket(long item) => item is >=10314843 and <=10314847 || ChesterReset(item);

    private static bool RestoreWeeklyDaily(CharRow row, JsonObject root, long item, DateTimeOffset now)
    {
        (int col,int cap) = item switch
        {
            10314843 or 490709248 => (AdventureWeeklyRewards.Gent,6),
            10314844 or 490709249 => (11,3),
            10314845 or 490709250 => (10,3),
            10314846 or 490709252 or 490709602 => (12,2),
            10314847 or 490709251 or 490709601 => (13,2),
            _ => (-1,0)
        };
        if (col<0) return false;
        int day=DateOnly.FromDateTime(now.ToOffset(TimeSpan.FromHours(8)).AddHours(-6).Date).DayNumber;
        var daily=WeeklyDailyCounts(row,day);
        int restore=ChesterReset(item) ? cap : 1;
        if (daily[col]<restore || daily[col]>cap) return false;
        daily[col]-=restore;
        root[WeeklySpecialKey]=new JsonObject { ["day"]=day, ["counts"]=JsonSerializer.SerializeToNode(daily) };
        return true;
    }

    private static int[] WeeklyDailyCounts(CharRow row, int day)
    {
        if (!row.StateJson.Contains(WeeklySpecialKey, StringComparison.Ordinal)) return new int[29];
        var saved = JsonNode.Parse(row.StateJson)?[WeeklySpecialKey] as JsonObject;
        if (saved?["day"]?.GetValue<int>() != day) return new int[29];
        var values = saved["counts"]?.Deserialize<int[]>();
        return values is { Length: 29 } ? values : new int[29];
    }

    private (int[] Daily, int Weekly) WeeklySpecialCounts(CharRow row)
    {
        lock (_gate)
        {
            int day = AdventureServiceDay();
            var data = AdventureData(row.AccountId);
            return (WeeklyDailyCounts(row,day), RevelationLedger(data, day).RevelationEntries);
        }
    }

    private static JsonObject? PrepareWeeklyReward(CharRow row,int item,int extra=0,int extraCount=0,
        PrivilegeCard? privilege=null,Action<GiftCatalog.Reward[],bool>? receipt=null)
    {
        var rewards = GiftCatalog.WeeklySpecialContents(row, item).ToList();
        if (rewards.Count == 0) return null;
        if (extraCount > 0) rewards.Add(new(extra,extraCount,"etc"));
        if (privilege!=null) rewards.Add(new(privilege.Item,privilege.Count,"etc"));
        if (rewards.Any(r => r.Item is <=0 or >int.MaxValue || r.Count is <=0 or >int.MaxValue ||
            r.Kind is not ("equipment" or "etc" or "stackable"))) return null;
        var inventory = GetInventory(row);
        bool fits = rewards.All(r => PlaceInBag(row,inventory,r.Item,r.Count,out var receipt,
            gear:r.Kind == "equipment") && !LockedInBag(row,receipt.Slot));
        string? player = fits ? WriteReceivedItems(row,row.StateJson,inventory) : null;
        // Keep each settlement whole if even one line has no room.
        var root = JsonNode.Parse(player ?? row.StateJson)!.AsObject();
        if (player == null)
        {
            var contents = rewards.GroupBy(r => (int)r.Item).ToDictionary(g => g.Key, g => (int)g.Sum(r => r.Count));
            if ((root[WeeklyMailQueue] ??= new JsonObject()) is not JsonObject queue) return null;
            queue.Add(Guid.NewGuid().ToString("N"), JsonSerializer.SerializeToNode(contents));
        }
        // 回执复用本次抽取，礼遇另行通知。调用方只在保存成功后显示。
        receipt?.Invoke(rewards.Take(rewards.Count-(privilege==null ? 0 : 1)).ToArray(),player==null);
        return root;
    }

    internal CharRow? GrantWeeklySpecial(CharRow row, uint dungeon, int difficulty, int missionWeek,
        JewelRewardRates jewel = default, PrivilegeCard? privilege=null)
    {
        if (PostgresUp || dungeon is not (100000002 or (>=100000176 and <=100000181) or
            (>=400001010 and <=400001016))) return null;
        lock (_gate)
        {
            if (!_file.Characters.Any(c => c.AccountId == row.AccountId && c.Id == row.Id &&
                c.Level == row.Level && c.StateJson == row.StateJson)) return null;
            var data = AdventureData(row.AccountId);
            int day = AdventureServiceDay();
            var daily = WeeklyDailyCounts(row, day);
            int level = TeamProgress(data, _file.Characters.Where(c => c.AccountId == row.AccountId)).Level;
            var offer = AdventureWeeklyRewards.Resolve(dungeon,difficulty,level,jewel);
            int col = offer.Column;
            if (offer.Count != 1 || daily[col] >= offer.Limit) return null;
            var root=PrepareWeeklyReward(row,offer.Item,offer.Extra,offer.ExtraCount,privilege);
            if (root==null) return null;
            daily[col]++;
            CreditWeeklyReceipt(root,dungeon,missionWeek);
            root[WeeklySpecialKey] = new JsonObject { ["day"] = day, ["counts"] = JsonSerializer.SerializeToNode(daily) };
            return CommitTeamAndCharacter(row,data,root.ToJsonString(),row.Level);
        }
    }
}

public sealed partial class GameServer
{
    private async Task GrantWeeklySpecialAsync(Stream stream, GameSession s)
    {
        var before = s.Selected;
        if (before == null || before.AccountId != s.Account) return;
        CharRow? updated;
        var privilege=FestivalDiscount(s) ? PrivilegeCard.Daily(s.DungeonId,s.DungeonDifficulty) : null;
        try { updated = _store.GrantWeeklySpecial(before, s.DungeonId, s.DungeonDifficulty, ActiveMissionWeek(),
            JewelRatesFor(s),privilege); }
        catch (Exception e) when (e is InvalidDataException or JsonException or OverflowException or FormatException)
        {
            _log.Write($"weekly-reward skipped dungeon={s.DungeonId} reason={e.Message}");
            return;
        }
        if (updated == null) return;
        ApplyTicketRow(s,updated);
        await RecordWeeklyActionAsync(s,WeekEvent.Receipt);
        await SendQuestInventoryChangesAsync(stream,s,before,updated);
        if (updated.StateJson.Contains(CharStore.WeeklyMailQueue,StringComparison.Ordinal))
            await FlushAradMailAsync(s);
        await PrivilegeRewardNoticeAsync(stream,s,privilege,before,updated);
        if (s.DungeonId is 100000002 or >=100000176 and <=100000181)
            await SendAsync(stream,s,0,1734,RewardCountsFor(updated),"adventure-weekly-rewards1734");
        if (s.DungeonId == 100000002) return;
        await SendAsync(stream,s,0,707,Array.Empty<byte>(),"adventure-weekly-clear707");
        foreach (var peer in OtherAdventureMembers(s))
            await SendToSessionAsync(peer,0,707,Array.Empty<byte>(),"adventure-weekly-account707");
    }
}
