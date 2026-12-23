using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json.Nodes;

namespace FreshRoot;

public sealed partial class CharStore
{
    // The paid flag also covers a disconnect before the first boss. A
    // completed ninth dungeon clears the flag, never the daily/weekly debit.
    public sealed record SiroccoChallengeState(int Daily,int Weekly,uint[] Cleared,bool Open=false);

    private static uint[] ReadCleared(JsonObject root)
    {
        try
        {
            if (root["sirocochallenge_cleared"] is JsonArray arr)
                return arr.Select(n => n?.GetValue<uint>() ?? 0u).Where(v => v != 0).Distinct().ToArray();
        }
        catch { }
        return Array.Empty<uint>();
    }

    private static string NormalizeSiroccoChallengeState(string state, DateTimeOffset now, out SiroccoChallengeState counts)
    {
        var root = JsonNode.Parse(state)!.AsObject();
        string day = DungeonCountsDay(now);
        string week = DungeonCountsWeek(now);
        string prevDay = root["sirocochallenge_day"]?.GetValue<string>();
        string prevWeek = root["sirocochallenge_week"]?.GetValue<string>();
        int daily = ReadCount(root, "sirocochallenge_daily");
        int weekly = ReadCount(root, "sirocochallenge_weekly");
        uint[] cleared = ReadCleared(root);
        bool changed = false;
        if (!string.Equals(prevDay, day, StringComparison.Ordinal))
        {
            daily = 0; cleared = Array.Empty<uint>(); changed = true;
        }
        if (!string.Equals(prevWeek, week, StringComparison.Ordinal))
        {
            weekly = 0; cleared = Array.Empty<uint>(); changed = true;
        }
        bool open = !changed && daily>0 && weekly>0 &&
            (cleared.Length>0 || root["sirocochallenge_open"]?.GetValue<bool>()==true);
        counts = new SiroccoChallengeState(daily, weekly, cleared,open);
        if (!changed) return state;
        root.Remove("sirocochallenge_open");
        root["sirocochallenge_day"] = day;
        root["sirocochallenge_week"] = week;
        root["sirocochallenge_daily"] = daily;
        root["sirocochallenge_weekly"] = weekly;
        root["sirocochallenge_cleared"] = new JsonArray(cleared.Select(c => (JsonNode)c).ToArray());
        return root.ToJsonString();
    }

    public static SiroccoChallengeState GetSiroccoChallengeState(CharRow row, DateTimeOffset now)
    {
        NormalizeSiroccoChallengeState(row.StateJson, now, out var counts);
        return counts;
    }

    // All local characters share the account lock. Count each different
    // character only on its first successful admission in this Thursday week.
    public CharRow TryStartSiroccoChallengeRun(CharRow expected, DateTimeOffset now, out bool granted)
    {
        granted=false;
        if (expected==null || PostgresUp) return null;
        lock (_gate)
        {
            if (!_file.Characters.Contains(expected)) return null;
            string state=NormalizeSiroccoChallengeState(expected.StateJson,now,out var counts);
            if (counts.Open) { granted=true; return expected; }
            if (counts.Daily>=SiroccoChallengeDungeons.DailyEntryCap ||
                counts.Weekly>=SiroccoChallengeDungeons.WeeklyEntryCap ||
                GetFatigueAt(expected,now)<GmPanelRates.Cost(SiroccoChallengeDungeons.FatigueCost)) return expected;
            if (counts.Weekly==0 && _file.Characters.Count(c=>c.AccountId==expected.AccountId &&
                c.Id!=expected.Id && GetSiroccoChallengeState(c,now).Weekly>0)>=3) return expected;
            var root=JsonNode.Parse(state)!.AsObject();
            root["sirocochallenge_daily"]=counts.Daily+1;
            root["sirocochallenge_weekly"]=counts.Weekly+1;
            root["sirocochallenge_open"]=true;
            root.Remove(ConquestDraws);
            var debit=ChargeFatigueInState(root.ToJsonString(),SiroccoChallengeDungeons.FatigueCost,now);
            var saved=CommitCharacterState(expected,debit.State);
            granted=saved!=null;
            return saved;
        }
    }

    // Persist the exact draw and map sequence together. A full bag uses the
    // same pending-card recovery as the raids and cannot reroll the reward.
    internal CharRow SaveConquestRoom(GameSession s, DateTimeOffset now, out uint[][] items)
    {
        items=[];
        var row=s.Selected;
        if (row==null || s.Account!=row.AccountId || s.DungeonEnteredAt==default ||
            !s.SettlementStarted || s.SettlementPublished ||
            s.SiroccoChallenge is not {} run || run.CharId!=row.Id || run.CurrentDungeon!=s.DungeonId ||
            !SiroccoChallengeDungeons.IsChallengeDungeon(s.DungeonId) ||
            SiroccoChallengeDungeons.Find(s.DungeonId)?.Boss!=s.MapId ||
            !s.KilledByMap.TryGetValue(s.MapId,out var dead) ||
            !dead.Any(actor=>actor<=ushort.MaxValue && Packets.IsRoomBossActor(s.MapId,(ushort)actor)) || run.Expired(now)) return null;
        string json=NormalizeSiroccoChallengeState(row.StateJson,now,out var state);
        var root=JsonNode.Parse(json)!.AsObject();
        string key=RaidCardKey(s.DungeonEnteredAt);
        if (!state.Open || state.Cleared.Length>=9 ||
            SiroccoChallengeDungeons.ChallengeOrder[state.Cleared.Length]!=s.DungeonId ||
            root[RaidQueue] is not null and not JsonObject ||
            root["dungeon_reward_receipts"] is JsonObject done && done.ContainsKey(key)) return null;
        bool final=s.DungeonId==100000539;
        if(final)root.Remove("sirocochallenge_open");
        var cleared=new JsonArray();
        if(!final)
        {
            foreach(uint id in state.Cleared)cleared.Add(id);
            cleared.Add(s.DungeonId);
        }
        root["sirocochallenge_cleared"]=cleared;
        // N38 / C43 handle monster loot. Only the ninth clear has a card.
        if(!final)return CommitCharacterState(row,root.ToJsonString());
        items=SiroccoChallengeRewards.Card(s.Perks.HasRewardGrade);
        var pending=(root[RaidQueue]??=new JsonObject()).AsObject();
        if (pending.ContainsKey(key))return null;
        pending[key]=System.Text.Json.JsonSerializer.SerializeToNode(new SavedRaidCard(s.DungeonId,0,items));
        return CommitCharacterState(row,root.ToJsonString());
    }
}
