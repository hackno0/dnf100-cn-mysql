using System;
using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace FreshRoot;

public sealed partial class CharStore
{
    // Dungeon entry/reward counters: Eye of Insight (Oculus) + Fiend War (Evildom War).
    // Limits from the client Script.pvf (etc/semiraid/theoculus/theoculus.etc and
    // etc/semiraid/evildomwar/evildomwar.etc):
    //   Eye of Insight mode 2 (single): daily entry 1, weekly entry 2, weekly boss reward 1.
    //   Fiend War: daily entry 1, weekly entry 1; no separate reward limit
    //     (the entry limit IS the reward limit).
    // Oculus mode rules live in CharStore.SpecialEntry.cs (PlanSpecialRun, per mode):
    //   mode 0: daily 1 / weekly 3 / weekly flip reward 2; mode 3: 8 fatigue, no entry
    //   limit, daily special reward 1 (oculus_abyss_reward_daily, reset daily 06:00).
    // Day key = China 06:00 (same as FatigueDay). Week key = Thursday 06:00 China time
    // (S100 weekly reset day 4 = Thursday).
    // Stored per character in StateJson:
    //   dungeon_counts_day / dungeon_counts_week (yyyyMMdd keys),
    //   oculus_daily / oculus_weekly / oculus_reward_weekly / oculus_abyss_reward_daily,
    //   fiend_daily / fiend_weekly.
    // Ozma (kind 8): ozma_daily (daily entry 1, wiki) / ozma_weekly (weekly
    // clear 2, ozma.etc WEEKLY CLEAR COUNT). Entry cost is an item
    // (490021188 x1), not fatigue, so Ozma does not use PlanSpecialRun.
    // Prey (kind 9): prey_daily (daily entry 1) / prey_weekly (weekly
    // entry 2, 17173). Entry cost is an item (10308560 x1), not fatigue.
    // The four raids use the existing Saturday 06:00 (prey_week), NOT the shared Thursday
    // week key — see CharStore.PreyEntry.cs.
    // Exile: 1 daily / 2 weekly entries. A weekly boss drop and a weekly
    // clear card have separate tickets but share the three difficulty modes.
    // Black Crow weekly modes share 1 entry per day, 2 per week and 1 weekly card.
    // Dailies have one bonus per dungeon per day and no weekly charge.

    public sealed record DungeonCounts(int OculusDaily, int OculusWeekly, int OculusRewardWeekly, int FiendDaily, int FiendWeekly, int OculusAbyssRewardDaily, int OzmaDaily, int OzmaWeekly, int PreyDaily, int PreyWeekly, int ExileDaily, int ExileWeekly, int ExileBossRewardWeekly, int BlackCrowWeekly, int BlackCrowRewardWeekly, int BlackCrowFinalDaily, int BlackCrowDaily522, int BlackCrowDaily523, int BlackCrowDaily524, int BlackCrowDaily525, int BlackCrowDaily = 0, int SiroccoRaidDaily = 0, int SiroccoRaidWeekly = 0, int CosmoFiendDaily = 0, int CosmoFiendWeekly = 0, int ExileClearRewardWeekly = 0);

    public static string DungeonCountsDay(DateTimeOffset now) => FatigueDay(now);

    public static string DungeonCountsWeek(DateTimeOffset now)
    {
        var china = now.ToOffset(TimeSpan.FromHours(8)).AddHours(-6);
        int daysSinceThursday = ((int)china.DayOfWeek - 4 + 7) % 7;
        return china.Date.AddDays(-daysSinceThursday).ToString("yyyyMMdd", CultureInfo.InvariantCulture);
    }

    // Entry dungeon IDs (SpecialDungeons.Entry), NOT room IDs: the old
    // 100000163/164/165 were rooms of 100000007 and never matched a clear.
    public static bool IsOculusDungeon(uint dungeonId)
        => dungeonId is 100000007u or 400000389u or 100000213u or 100002669u;

    public static bool IsFiendWarDungeon(uint dungeonId)
        => dungeonId is >= 5416u and <= 5441u
            or >= 100000225u and <= 100000230u
            or >= 100002670u and <= 100002675u;

    public static bool IsPreyDungeon(uint dungeonId) => PreyRun.IsPreyDungeon(dungeonId);

    public static bool IsExileDungeon(uint dungeonId) => ExileRun.IsExileDungeon(dungeonId);

    public static bool IsBlackCrowDungeon(uint dungeonId) => BlackCrowRun.IsBlackCrowDungeon(dungeonId);

    private static int ReadCount(JsonObject root, string key)
    {
        try
        {
            if (root[key] is JsonValue v && v.GetValueKind() == JsonValueKind.Number)
                return Math.Max(0, v.GetValue<int>());
        }
        catch { }
        return 0;
    }

    private static string NormalizeDungeonCountsState(string state, DateTimeOffset now, out DungeonCounts counts)
    {
        var root = JsonNode.Parse(state)!.AsObject();
        string day = DungeonCountsDay(now);
        string week = DungeonCountsWeek(now);
        string preyWeek = PreyWeek(now);
        string prevDay = root["dungeon_counts_day"]?.GetValue<string>();
        string prevWeek = root["dungeon_counts_week"]?.GetValue<string>();
        string prevPreyWeek = root["prey_week"]?.GetValue<string>();
        int oculusDaily = ReadCount(root, "oculus_daily");
        int oculusWeekly = ReadCount(root, "oculus_weekly");
        int oculusReward = ReadCount(root, "oculus_reward_weekly");
        int oculusAbyssReward = ReadCount(root, "oculus_abyss_reward_daily");
        int fiendDaily = ReadCount(root, "fiend_daily");
        int fiendWeekly = ReadCount(root, "fiend_weekly");
        int ozmaDaily = ReadCount(root, "ozma_daily");
        int ozmaWeekly = ReadCount(root, "ozma_weekly");
        int preyDaily = ReadCount(root, "prey_daily");
        int preyWeekly = ReadCount(root, "prey_weekly");
        int exileDaily = ReadCount(root, "exile_daily");
        int exileWeekly = ReadCount(root, "exile_weekly");
        int exileBossReward = ReadCount(root, "exile_boss_reward_weekly");
        // Older rows tracked both awards as a single final-boss receipt.
        int exileCard = root.ContainsKey("exile_card_weekly") ? ReadCount(root,"exile_card_weekly") : exileBossReward;
        int blackCrowDaily = ReadCount(root, "blackcrow_daily");
        int blackCrowWeekly = ReadCount(root, "blackcrow_weekly");
        int blackCrowReward = ReadCount(root, "blackcrow_reward_weekly");
        int blackCrowFinal = ReadCount(root, "blackcrow_final_daily");
        int blackCrowDaily522 = ReadCount(root, "blackcrow_daily_522");
        int blackCrowDaily523 = ReadCount(root, "blackcrow_daily_523");
        int blackCrowDaily524 = ReadCount(root, "blackcrow_daily_524");
        int blackCrowDaily525 = ReadCount(root, "blackcrow_daily_525");
        int siroccoRaidDaily = ReadCount(root, "sirocco_raid_daily");
        int siroccoRaidWeekly = ReadCount(root, "sirocco_raid_weekly");
        int cosmoFiendDaily = ReadCount(root, "cosmofiend_daily");
        int cosmoFiendWeekly = ReadCount(root, "cosmofiend_weekly");
        bool changed = false;
        if (!string.Equals(prevDay, day, StringComparison.Ordinal))
        {
            oculusDaily = 0; oculusAbyssReward = 0; fiendDaily = 0; ozmaDaily = 0; preyDaily = 0; exileDaily = 0; blackCrowDaily = 0; blackCrowFinal = 0; blackCrowDaily522 = 0; blackCrowDaily523 = 0; blackCrowDaily524 = 0; blackCrowDaily525 = 0; siroccoRaidDaily = 0; cosmoFiendDaily = 0; changed = true;
        }
        if (!string.Equals(prevWeek, week, StringComparison.Ordinal))
        {
            oculusWeekly = 0; oculusReward = 0; fiendWeekly = 0; exileWeekly = 0; exileBossReward = 0; exileCard = 0; blackCrowWeekly = 0; blackCrowReward = 0; changed = true;
        }
        if (!string.Equals(prevPreyWeek, preyWeek, StringComparison.Ordinal))
        {
            preyWeekly = 0;
            // Older saves already carry prey_week. If it is absent, keep any
            // counters stamped in the current Thursday bucket on first migration.
            if (!string.IsNullOrEmpty(prevPreyWeek) || prevWeek!=week)
                ozmaWeekly = siroccoRaidWeekly = cosmoFiendWeekly = 0;
            changed = true;
        }
        // Migrate an existing hard-mode mark only when it belongs to this
        // Saturday period. Never turn a previous-period clear into a new one.
        if (siroccoRaidWeekly>0 && root["sirocco_hard_clear_week"] is JsonValue hard &&
            hard.TryGetValue<string>(out var stamp) && stamp==prevWeek && stamp!=preyWeek &&
            (prevPreyWeek==preyWeek || string.IsNullOrEmpty(prevPreyWeek) && prevWeek==week))
        {
            root["sirocco_hard_clear_week"]=preyWeek;
            changed=true;
        }
        counts = new DungeonCounts(oculusDaily, oculusWeekly, oculusReward, fiendDaily, fiendWeekly, oculusAbyssReward, ozmaDaily, ozmaWeekly, preyDaily, preyWeekly, exileDaily, exileWeekly, exileBossReward, blackCrowWeekly, blackCrowReward, blackCrowFinal, blackCrowDaily522, blackCrowDaily523, blackCrowDaily524, blackCrowDaily525, blackCrowDaily, siroccoRaidDaily, siroccoRaidWeekly, cosmoFiendDaily, cosmoFiendWeekly, exileCard);
        if (!changed) return state;
        root["dungeon_counts_day"] = day;
        root["dungeon_counts_week"] = week;
        root["prey_week"] = preyWeek;
        root["oculus_daily"] = oculusDaily;
        root["oculus_weekly"] = oculusWeekly;
        root["oculus_reward_weekly"] = oculusReward;
        root["oculus_abyss_reward_daily"] = oculusAbyssReward;
        root["fiend_daily"] = fiendDaily;
        root["fiend_weekly"] = fiendWeekly;
        root["ozma_daily"] = ozmaDaily;
        root["ozma_weekly"] = ozmaWeekly;
        root["prey_daily"] = preyDaily;
        root["prey_weekly"] = preyWeekly;
        root["exile_daily"] = exileDaily;
        root["exile_weekly"] = exileWeekly;
        root["exile_boss_reward_weekly"] = exileBossReward;
        root["exile_card_weekly"] = exileCard;
        root["blackcrow_daily"] = blackCrowDaily;
        root["blackcrow_weekly"] = blackCrowWeekly;
        root["blackcrow_reward_weekly"] = blackCrowReward;
        root["blackcrow_final_daily"] = blackCrowFinal;
        root["blackcrow_daily_522"] = blackCrowDaily522;
        root["blackcrow_daily_523"] = blackCrowDaily523;
        root["blackcrow_daily_524"] = blackCrowDaily524;
        root["blackcrow_daily_525"] = blackCrowDaily525;
        root["sirocco_raid_daily"] = siroccoRaidDaily;
        root["sirocco_raid_weekly"] = siroccoRaidWeekly;
        root["cosmofiend_daily"] = cosmoFiendDaily;
        root["cosmofiend_weekly"] = cosmoFiendWeekly;
        return root.ToJsonString();
    }

    // Effective counts for display (day/week reset applied in memory; not committed).
    public static DungeonCounts GetDungeonCounts(CharRow row, DateTimeOffset now)
    {
        NormalizeDungeonCountsState(row.StateJson, now, out var counts);
        return counts;
    }

    // Record one clear of a counted dungeon. Returns the saved row when a counter
    // moved, the input row unchanged when the dungeon is not counted, null when
    // the save lost the optimistic-concurrency race.
    public CharRow RecordDungeonClear(CharRow expected, uint dungeonId, DateTimeOffset now)
    {
        if (expected == null) return null;
        // FIX-0001. These gate 153 story maps (6343–6350) are not a weekly Evildom admission.
        if (dungeonId is >= 5430u and <= 5435u) return expected;
        bool isOculus = IsOculusDungeon(dungeonId);
        bool isFiend = !isOculus && IsFiendWarDungeon(dungeonId);
        if (!isOculus && !isFiend) return expected;
        string state = NormalizeDungeonCountsState(expected.StateJson, now, out var counts);
        var root = JsonNode.Parse(state)!.AsObject();
        if (isOculus)
        {
            root["oculus_daily"] = counts.OculusDaily + 1;
            root["oculus_weekly"] = counts.OculusWeekly + 1;
            root["oculus_reward_weekly"] = counts.OculusRewardWeekly + 1;
        }
        else
        {
            root["fiend_daily"] = counts.FiendDaily + 1;
            root["fiend_weekly"] = counts.FiendWeekly + 1;
        }
        return CommitCharacterState(expected, root.ToJsonString());
    }

    // Confirm the exact card and close the refundable admission in one write.
    private static bool PlanOculusBonus(JsonObject root,DungeonCounts counts,OculusRun run)
    {
        root.Remove("special_entry_kind");root.Remove("special_entry_fatigue");
        root.Remove("oculus_entry_unlimited");
        root.Remove("special_entry_day");root.Remove("special_entry_week");
        if(run.Rules.Mode==3)
        {
            if(counts.OculusAbyssRewardDaily>=1)return false;
            root["oculus_abyss_reward_daily"]=counts.OculusAbyssRewardDaily+1;
        }
        else
        {
            if(counts.OculusRewardWeekly>=run.Rules.Reward)return false;
            root["oculus_reward_weekly"]=counts.OculusRewardWeekly+1;
        }
        return true;
    }

    // An admission belongs to one character, one mode and one run. Keep
    // its stamp for C46 retries, but remove refund rights upon completion.
    private static bool ExilePaid(JsonObject root,ExileRun run) =>
        root["exile_entry_id"] is JsonValue id && id.TryGetValue<long>(out var stamp) &&
        stamp==run.StartsAt.UtcTicks && root["exile_entry_mode"] is JsonValue m &&
        m.TryGetValue<int>(out int mode) && mode==run.Mode;

    internal static bool ExilePaid(CharRow row,ExileRun run) =>
        row!=null && run!=null && ExilePaid(JsonNode.Parse(row.StateJson)!.AsObject(),run);

    private static bool PlanExileReward(JsonObject root,DungeonCounts counts,ExileRun run,long tick)
    {
        if (!ExilePaid(root,run) || root["exile_entry_day"]==null ||
            root["exile_entry_week"]==null || root["exile_entry_fatigue"]?.GetValue<int>()!=ExileRun.FatigueCost)
            return false;
        root.Remove("exile_entry_day");
        root.Remove("exile_entry_week");
        root.Remove("exile_entry_fatigue");
        root.Remove("exile_entry_unlimited"); root.Remove("exile_entry_debit");
        root["exile_final_tick"]=tick;
        if(counts.ExileClearRewardWeekly<ExileRun.WeeklyCardCap)
            root["exile_card_weekly"]=counts.ExileClearRewardWeekly+1;
        if(counts.ExileBossRewardWeekly<ExileRun.WeeklyBossRewardCap)
            root["exile_boss_reward_weekly"]=counts.ExileBossRewardWeekly+1;
        return true;
    }

    internal static bool CrowPaid(CharRow? row,BlackCrowRun run,bool open=false)
    {
        if(row==null || run==null || run.StartedAt==default)return false;
        var root=JsonNode.Parse(row.StateJson)!.AsObject();
        return root["blackcrow_entry_id"] is JsonValue id && id.TryGetValue<long>(out long stamp) &&
            stamp==run.StartedAt.UtcTicks && ReadCount(root,"blackcrow_entry_map")==run.EntryDungeon &&
            ReadCount(root,"blackcrow_entry_difficulty")==run.Difficulty &&
            (!open || root["blackcrow_entry_day"]!=null && root["blackcrow_entry_week"]!=null &&
             ReadCount(root,"blackcrow_entry_fatigue")==(BlackCrowRun.IsChargedDungeon(run.EntryDungeon)?BlackCrowRun.FatigueCost:1));
    }

    private static void CloseCrowEntry(JsonObject root)
    {
        root.Remove("blackcrow_entry_day");
        root.Remove("blackcrow_entry_week");
        root.Remove("blackcrow_entry_fatigue");
        root.Remove("blackcrow_entry_unlimited"); root.Remove("blackcrow_entry_debit");
    }

    private static bool PlanCrowBonus(JsonObject root,DungeonCounts c,uint dungeon)
    {
        CloseCrowEntry(root);
        if(BlackCrowRun.IsDailyDungeon(dungeon))
        {
            string key="blackcrow_daily_"+(dungeon-100000000u);
            if(ReadCount(root,key)>0)return false;
            root[key]=1;
            return true;
        }
        if(c.BlackCrowRewardWeekly>=BlackCrowRun.WeeklyRewardCap ||
           c.BlackCrowFinalDaily>=BlackCrowRun.FinalRewardDailyCap)return false;
        root["blackcrow_reward_weekly"]=c.BlackCrowRewardWeekly+1;
        root["blackcrow_final_daily"]=c.BlackCrowFinalDaily+1;
        return true;
    }
}
