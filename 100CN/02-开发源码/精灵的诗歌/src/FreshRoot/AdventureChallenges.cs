#nullable enable
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace FreshRoot;

internal sealed record ChallengeRule(int Id, int Category, string Kind, int Goal, int Main, int Sub,
    int[] Conditions, int[] Requires, int Item, int Quantity, int Emotion);

internal readonly record struct ChallengeView(int Id, int Count, int Goal, bool Completed, bool Claimed, int FinishedDate);

internal static partial class ChallengeCatalog
{
    // Define the indexes lazily. The generated rules are in a different partial file.
    private static readonly Lazy<Dictionary<int, ChallengeRule>> Index = new(BuildIndex);
    private static Dictionary<int, ChallengeRule> BuildIndex() => Rules.ToDictionary(r => r.Id);
    internal static ChallengeRule? Find(int id) => Index.Value.GetValueOrDefault(id);
}

internal sealed partial class ChallengeLedger
{
    public Dictionary<int,int> Counts { get; set; } = new();
    public Dictionary<int,int> Finished { get; set; } = new();
    public HashSet<int> Claimed { get; set; } = new();
    public Dictionary<int,HashSet<int>> Distinct { get; set; } = new();
    public int DailyDay { get; set; }
    public int DailyStreak { get; set; }
    [JsonIgnore] internal bool Dirty { get; private set; }

    internal static ChallengeLedger Read(string? text) => string.IsNullOrEmpty(text)
        ? new() : JsonSerializer.Deserialize<ChallengeLedger>(text) ?? new();

    internal ChallengeView View(ChallengeRule rule)
    {
        bool done = Finished.TryGetValue(rule.Id, out int date);
        bool claimed = Claimed.Contains(rule.Id) || (done && rule.Item == 0 && rule.Emotion == 0);
        return new(rule.Id, Counts.GetValueOrDefault(rule.Id), rule.Goal, done, claimed, date);
    }

    private bool Enabled(ChallengeRule rule) => !Finished.ContainsKey(rule.Id) && rule.Requires.All(Finished.ContainsKey);

    internal void Observe(ChallengeRule rule, int value)
    {
        if (!Enabled(rule)) return;
        int count = Math.Clamp(value, 0, rule.Goal);
        if (Counts.GetValueOrDefault(rule.Id) != count)
        {
            if (count == 0) Counts.Remove(rule.Id);
            else Counts[rule.Id] = count;
            Dirty = true;
        }
        if (count == rule.Goal)
        {
            Finished[rule.Id] = checked((int)DateTimeOffset.UtcNow.ToUnixTimeSeconds());
            Dirty = true;
        }
    }

    internal void Add(ChallengeRule rule, int amount = 1)
    {
        if (amount <= 0 || !Enabled(rule)) return;
        Observe(rule, (int)Math.Min(rule.Goal, (long)Counts.GetValueOrDefault(rule.Id) + amount));
    }

    internal void Remember(ChallengeRule rule, int key)
    {
        if (!Enabled(rule)) return;
        if (!Distinct.TryGetValue(rule.Id, out var seen)) Distinct[rule.Id] = seen = new();
        if (!seen.Add(key)) return;
        Dirty = true;
        Observe(rule, seen.Count);
    }

    // Yesterday still leaves all of today to continue the streak.
    // A missed service day only resets unfinished progress.
    internal int CurrentDailyStreak(int day) =>
        DailyDay > 0 && DailyDay >= day-1 ? DailyStreak : 0;

    internal void DailyClear(int day)
    {
        if (day <= DailyDay) return;
        DailyStreak = day == DailyDay + 1 ? DailyStreak + 1 : 1;
        DailyDay = day;
        Dirty = true;
    }
}

public sealed partial class CharStore
{
    private static AdventureAccount WithLedger(AdventureAccount account, ChallengeLedger state) =>
        state.Dirty ? account with { ChallengeState = JsonSerializer.Serialize(state) } : account;

    // Count new coin income, never purchases or a monthly balance reset.
    // Remember a full capsule bar even if it is redeemed before opening the tab.
    private static AdventureAccount WithAccountChallenges(AdventureAccount? old, AdventureAccount data)
    {
        int coins = data.Coins - (old != null && old.Month == data.Month ? old.Coins : 0);
        int capsules = (int)(data.Capsule / AdventureRules.CapsuleUnit);
        if (coins <= 0 && capsules == (int)((old?.Capsule ?? 0) / AdventureRules.CapsuleUnit) &&
            data.LoginDays == (old?.LoginDays ?? 0)) return data;
        var state = ChallengeLedger.Read(data.ChallengeState);
        foreach (var rule in ChallengeCatalog.Rules)
        {
            switch (rule.Kind)
            {
                case "get honor stone": state.Add(rule, coins); break;
                case "adventure capsule": state.Observe(rule, capsules); break;
                case "continuous login": state.Observe(rule, data.LoginDays); break;
            }
        }
        return WithLedger(data, state);
    }

    // Only the ordinary hand-in writes these flags. The past-quest button,
    // login catch-up and completion tickets only affect the generic quest list.
    private static bool StoryReceipt(CharRow row, int id) =>
        row.StateJson.Contains("challenge_handins", StringComparison.Ordinal) &&
        System.Text.Json.Nodes.JsonNode.Parse(row.StateJson)?["challenge_handins"]?[id.ToString()]?.GetValue<bool>() == true;

    private AdventureAccount RefreshChallengeRoster(string account, AdventureAccount data, ChallengeLedger state)
    {
        var roster = _file.Characters.Where(c => c.AccountId == account).ToArray();
        var capped = roster.Where(c => c.Level == 100).ToArray();
        var mastery = capped.Where(AdventureMastery.Eligible)
            .Select(c => (c.Job, Branch: AdventureRules.Branch(c),
                Level: AdventureMastery.Level(data.MasteryByCharacter?.GetValueOrDefault(c.Id) ?? 0UL))).ToArray();
        var done = roster.ToDictionary(c => c.Id, c => GetCompletedQuests(c).ToHashSet());
        var progress = TeamProgress(data, roster);
        int today = AdventureServiceDay();
        var arad = string.IsNullOrEmpty(data.AradState) ? null : ReadArad(data);
        var recruits = arad?.Roster.Mercenaries;
        if (arad != null) ObserveAradRecords(state,arad.Campaign);
        foreach (var rule in ChallengeCatalog.Rules)
        {
            if (state.Finished.ContainsKey(rule.Id)) continue;
            switch (rule.Kind)
            {
                case "evildom war clear" when rule.Category==2008 && rule.Main==3:
                    state.Observe(rule,state.GatheringStreakAt(today));
                    break;
                case "arad adventure continuous limit dungeon clear":
                    state.Observe(rule,state.CurrentDailyStreak(today));
                    break;
                case "arad adventure mercenary pick" when recruits != null:
                    // Check the saved roster on opening, even before the next paid draw.
                    // Rules are ordered so 108 unlocks 109 without waiving its prerequisite.
                    ObserveRecruits(state,rule,recruits);
                    break;
                case "quest clear":
                    state.Observe(rule, roster.Count(c => StoryReceipt(c, rule.Sub)));
                    break;
                case "create character":
                    state.Observe(rule, capped.Length);
                    break;
                case "job master":
                    state.Observe(rule, rule.Conditions.Count(branch =>
                        mastery.Any(m => m.Job == rule.Main && m.Branch == branch && m.Level >= rule.Sub)));
                    break;
                case "multi job master":
                    state.Observe(rule, rule.Conditions.Count(job => mastery.Any(m => m.Job == job && m.Level >= rule.Sub)));
                    break;
                case "charac honor level":
                    state.Observe(rule, mastery.Count(m => m.Level >= rule.Main));
                    break;
                case "get title":
                    state.Observe(rule, roster.Count(c => (rule.Category != 2001 || c.Level == 100) &&
                        rule.Conditions.All(id => done[c.Id].Contains((uint)id))));
                    break;
                case "expert job master":
                    foreach (var row in roster)
                    {
                        var job = ExpertJobs.State(row);
                        if (job == null || (job["level"]?.GetValue<int>() ?? 0) < rule.Main) continue;
                        int generation = Math.Clamp(job["giveups"]?.GetValue<int>() ?? 0, 0, 255);
                        state.Remember(rule, (row.Id << 8) | generation);
                    }
                    break;
                case "adventure level": state.Observe(rule, progress.Level); break;
                case "adventure capsule": state.Observe(rule, (int)(progress.Capsule / AdventureRules.CapsuleUnit)); break;
                case "continuous login": state.Observe(rule, data.LoginDays); break;
            }
        }
        return WithLedger(data, state);
    }

    internal string AdventureChallengeToken(string account)
    {
        lock (_gate)
            return _file.AdventureAccounts.GetValueOrDefault(account)?.ChallengeState ?? "";
    }

    internal ChallengeView[] AdventureChallenges(string account, bool refreshRoster)
    {
        lock (_gate)
        {
            var data = AdventureData(account);
            var state = ChallengeLedger.Read(data.ChallengeState);
            if (refreshRoster && !PostgresUp)
            {
                var next = RefreshChallengeRoster(account, data, state);
                if (state.Dirty) SaveAdventureData(account, next);
            }
            return ChallengeCatalog.Rules.Select(state.View).ToArray();
        }
    }

    internal CharRow? ClaimAdventureChallenge(CharRow row, int id)
    {
        if (PostgresUp || ChallengeCatalog.Find(id) is not { } rule ||
            (rule.Item == 0 && rule.Emotion == 0)) return null;
        lock (_gate)
        {
            if (!_file.Characters.Any(c => c.Id == row.Id && c.AccountId == row.AccountId &&
                c.StateJson == row.StateJson)) return null;
            var data = AdventureData(row.AccountId);
            var state = ChallengeLedger.Read(data.ChallengeState);
            if (!state.Finished.ContainsKey(id) || !state.Claimed.Add(id)) return null;
            var next = data with { ChallengeState = JsonSerializer.Serialize(state) };
            if (rule.Emotion != 0)
            {
                SaveAdventureData(row.AccountId, next);
                return row;
            }
            var inventory = GetInventory(row);
            if (!PlaceInBag(row, inventory, rule.Item, rule.Quantity, out var grant) ||
                LockedInBag(row, grant.Slot)) return null;
            string? result = WriteReceivedItems(row, row.StateJson, inventory);
            return result == null ? null : CommitTeamAndCharacter(row, next, result, row.Level);
        }
    }

    internal int[] AdventureEmotions(string account)
    {
        lock (_gate)
        {
            var ledger = ChallengeLedger.Read(AdventureData(account).ChallengeState);
            return ledger.Claimed.Select(id => ChallengeCatalog.Find(id)?.Emotion ?? 0)
                .Where(i => i > 0).Order().ToArray();
        }
    }
}
