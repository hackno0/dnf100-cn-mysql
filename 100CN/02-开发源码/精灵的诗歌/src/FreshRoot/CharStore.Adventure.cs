#nullable enable
using System;
using System.Collections.Generic;
using System.Linq;

namespace FreshRoot;

public sealed partial class CharStore
{
    // Existing saves already have a team name and per-character cumulative
    // EXP. Only the portions that cannot be reconstructed need new storage.
    private sealed record AdventureAccount(ulong Retired = 0, ulong Extra = 0,
        ulong Capsule = 0, Dictionary<int,int>? Display = null, int CapsuleWeek = 0, ulong Redeemed = 0,
        ulong Settled = 0, int Crystals = 0, int Month = 0, Dictionary<int,int>? Purchases = null,
        int LoginDay = 0, int LoginDays = 0, int CreatedDate = 0,
        Dictionary<int,ulong>? MasteryByCharacter = null,
        int Glory = 0, int Coins = 0,
        string ChallengeState = "", string AradState = "", AradMaterials Materials = default,
        AdventureRecord Record = default, byte[]? WeeklyDungeons = null, int FeaturedChallenge = 0,
        string EliteState = "", int RevelationWeek = -1, int RevelationRewards = 0,
        string SongWeek = "", int SongEarned = 0, int RevelationEntries = -1, string HopeAlbumWeek = "",
        Dictionary<long,ShopCounter>? PalacePurchases = null, int TreeQuests = 0,
        int SanctuaryQuests = 0, int SanctuaryDay = -1, int SanctuaryEntries = 0, int SanctuaryKills = 0,
        int NeoQuests = 0, AeternaProgress? Expedition = null, InstantEmotes? Emotes = null,
        Dictionary<int,FestivalRaidTally>? FestivalRaidWins = null,
        RecommendedWin03[]? RecommendedWins = null,long JourneyDismantled = 0,
        Dictionary<uint,long>? EpicPieces = null);

    // PVF capsule update date 2018-02-22 06:00, a Thursday. Use the
    // CN service day independently of the clock zone of the host PC.
    private static DateTime ServiceDay() =>
        DateTimeOffset.UtcNow.ToOffset(TimeSpan.FromHours(8)).AddHours(-6).Date;

    internal static int AdventureServiceDay() => DateOnly.FromDateTime(ServiceDay()).DayNumber;

    private static int AdventureDate(DateTimeOffset instant)
    {
        var date = instant.ToOffset(TimeSpan.FromHours(8));
        return date.Year * 10000 + date.Month * 100 + date.Day;
    }

    // C1436 is only a preview. Repeat the check inside the same lock as
    // registration, even when the client already received a positive preview.
    // Do not treat a second ordinary registration as a rename ticket.
    internal bool RegisterAdventureName(string account, string name, bool preview)
    {
        if (PostgresUp || string.IsNullOrWhiteSpace(account) || string.IsNullOrWhiteSpace(name))
            return false;
        lock (_gate)
        {
            bool existed = _file.AdventureGroups.TryGetValue(account, out var current);
            if (!string.IsNullOrWhiteSpace(current)) return current == name;
            if (_file.AdventureGroups.Any(kv => kv.Key != account &&
                    string.Equals(kv.Value, name, StringComparison.OrdinalIgnoreCase)))
                return false;
            if (preview) return true;
            var state = AdventureData(account);
            _file.AdventureGroups[account] = name;
            try
            {
                SaveAdventureData(account, state with { CreatedDate = AdventureDate(DateTimeOffset.UtcNow) });
                return true;
            }
            catch
            {
                if (existed) _file.AdventureGroups[account] = current!;
                else _file.AdventureGroups.Remove(account);
                throw;
            }
        }
    }

    private AdventureAccount AdventureData(string account)
    {
        var data = _file.AdventureAccounts.GetValueOrDefault(account) ?? new AdventureAccount();
        var today = ServiceDay();
        int week = (today - new DateTime(2018, 2, 22)).Days / 7;
        int month = today.Year * 100 + today.Month;
        if (data.CapsuleWeek != week) data = data with { Capsule = 0, CapsuleWeek = week };
        return data.Month == month ? data :
            data with { Month = month, Purchases = null, Glory = 0, Coins = 0,
                Materials = data.Materials with { Gem = 0, OtherGem = 0 } };
    }

    private static ulong SumExperience(ulong a, ulong b) => a > ulong.MaxValue - b ? ulong.MaxValue : a + b;

    private static AdventureProgress TeamProgress(AdventureAccount data, IEnumerable<CharRow> roster)
    {
        ulong baseExp = SumExperience(data.Retired, data.Extra);
        foreach (var member in roster) baseExp = SumExperience(baseExp, GetExp(member));
        return AdventureRules.Resolve(baseExp - Math.Min(data.Redeemed, baseExp), data.Capsule,
            data.Settled, data.Crystals) with { Glory = data.Glory, Coins = data.Coins, Materials = data.Materials };
    }

    internal AdventureProgress AdventureFor(string account)
    {
        lock (_gate)
            return TeamProgress(AdventureData(account), _file.Characters.Where(c => c.AccountId == account));
    }

    internal AradMaterials AdventureMaterials(string account)
    {
        lock (_gate) return AdventureData(account).Materials;
    }

    internal void NoteAdventureLogin(CharRow row)
    {
        lock (_gate)
        {
            if (PostgresUp || !_file.Characters.Any(c => c.Id == row.Id && c.AccountId == row.AccountId)) return;
            var old = AdventureData(row.AccountId);
            int day = AdventureServiceDay();
            if (old.LoginDay >= day) return;
            int days = old.LoginDay == day - 1 ? old.LoginDays + 1 : 1;
            SaveAdventureData(row.AccountId, old with { LoginDay = day, LoginDays = days });
        }
    }

    internal AdventureProfile GetAdventureProfile(string account)
    {
        lock (_gate)
        {
            var rows = _file.Characters.Where(c => c.AccountId == account).ToArray();
            var state = AdventureData(account);
            var members = AdventureRules.Members(rows);
            var collection = members.GroupBy(AdventureRules.Key).OrderBy(group => group.Key)
                .Select(group => group.FirstOrDefault(c => c.Id == state.Display?.GetValueOrDefault(group.Key))
                    ?? group.First()).ToArray();
            int since = state.CreatedDate;
            if (since == 0)
            {
                long now = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
                long firstRecord = rows.Select(GetCreated).Append(_file.Accounts.FirstOrDefault(a => a.Id == account)?.Created ?? 0)
                    .Where(v => v > 0 && v <= now).DefaultIfEmpty(now).Min();
                since = AdventureDate(DateTimeOffset.FromUnixTimeSeconds(firstRecord));
            }
            return new AdventureProfile(_file.AdventureGroups.GetValueOrDefault(account) ?? "",
                since, TeamProgress(state, rows), members, collection, rows.Length,
                state.LoginDay, state.LoginDays, state.Purchases ?? new Dictionary<int,int>(), state.Record,
                rows.Where(AdventureMastery.Eligible).ToDictionary(c => c.Id, c => AdventureMastery.Level(
                    state.MasteryByCharacter?.GetValueOrDefault(c.Id) ?? 0)));
        }
    }

    // Called only as part of a player-requested deletion, in the same save
    // as removal of that character. No operation runs on pre-existing saves.
    private AdventureAccount RetainedAdventureContribution(CharRow row)
    {
        var old = AdventureData(row.AccountId);
        var display = old.Display?.Where(kv => kv.Value != row.Id).ToDictionary();
        var mastery = old.MasteryByCharacter?.Where(pair => pair.Key != row.Id).ToDictionary();
        return old with {
            Retired = SumExperience(old.Retired, GetExp(row)), Display = display,
            TreeQuests = old.TreeQuests | GetCompletedQuests(row).Distinct().Sum(WorldTreeStory.Flag),
            SanctuaryQuests = old.SanctuaryQuests | GetCompletedQuests(row).Distinct().Sum(Sanctuary.Flag),
            NeoQuests = old.NeoQuests | GetCompletedQuests(row).Distinct().Sum(NeoDimensionCN.QuestBit),
            MasteryByCharacter = mastery };
    }

    private void SaveAdventureData(string account, AdventureAccount next)
    {
        bool existed = _file.AdventureAccounts.TryGetValue(account, out var previous);
        _file.AdventureAccounts[account] = WithAccountChallenges(previous, next);
        try { SaveFile(); }
        catch
        {
            if (existed) _file.AdventureAccounts[account] = previous!;
            else _file.AdventureAccounts.Remove(account);
            throw;
        }
    }

    private static AdventureAccount WithAdventureEarnings(AdventureAccount old, CharRow earner, ulong amount) =>
        WithCharacterMastery(old, earner, amount) with {
            Extra = SumExperience(old.Extra, amount),
            Capsule = Math.Min((ulong)AdventureRules.CapsuleCapacity, SumExperience(old.Capsule, amount)) };

    // The XP of a level-up from 99 is already in the character's total.
    // Only a character that was at the cap when handing in a quest has
    // a separate contribution. Save it together with the quest and loot.
    private CharRow? CommitQuestAndAdventure(CharRow row, string state, int level, uint experience,
        uint quest, int leaves)
    {
        bool earns=row.Level>=100 && experience!=0;
        int sanctuary=Sanctuary.Flag(quest);
        int neo=NeoDimensionCN.QuestBit(quest);
        if ((sanctuary!=0 || neo!=0) && PostgresUp) return null;
        if (PostgresUp || !earns && leaves==0 && sanctuary==0 && neo==0) return CommitCharacterState(row,state,level);
        lock (_gate)
        {
            var next=AdventureData(row.AccountId);
            if (neo!=0)
            {
                if ((next.NeoQuests&neo)!=0 || row.Level<100 || !QuestCatalog.RequirementsMet(row,quest)) return null;
                next=next with {NeoQuests=next.NeoQuests|neo};
            }
            if (leaves!=0)
            {
                int bit=WorldTreeStory.Flag(quest);
                if (bit==0 || leaves<0 || (next.TreeQuests&bit)!=0 ||
                    !next.Materials.Festival.Change(WorldTreeStory.Reward,leaves,out var wallet)) return null;
                next=next with {TreeQuests=next.TreeQuests|bit, Materials=next.Materials with { Festival=wallet }};
            }
            if (sanctuary!=0)
            {
                if ((next.SanctuaryQuests&sanctuary)!=0) return null;
                if (Sanctuary.ScenarioQuest(quest))
                {
                    if (!next.Materials.Festival.Change(Sanctuary.Mark,100,out var marks)) return null;
                    next=next with {Materials=next.Materials with {Festival=marks}};
                }
                next=next with {SanctuaryQuests=next.SanctuaryQuests|sanctuary};
            }
            if (earns) next=WithAdventureEarnings(next,row,experience);
            return CommitTeamAndCharacter(row,next,state,level);
        }
    }

    internal void CreditMaxLevelAdventure(CharRow expected, ulong amount)
    {
        if (expected.Level < 100 || amount == 0) return;
        lock (_gate)
        {
            var current = _file.Characters.FirstOrDefault(c => c.Id == expected.Id && c.AccountId == expected.AccountId);
            if (current == null || current.Level < 100) return;
            var old = AdventureData(expected.AccountId);
            SaveAdventureData(expected.AccountId, WithAdventureEarnings(old, current, amount));
        }
    }

    // The local account and its character live in the very same FileDb.
    // Stage the account change for the existing atomic compare-and-save.
    private CharRow? CommitTeamAndCharacter(CharRow row, AdventureAccount next, string state, int level,
        IReadOnlyList<GiftCatalog.Reward>? contracts = null)
    {
        if (PostgresUp || state == row.StateJson) return null;
        string account = row.AccountId;
        bool existed = _file.AdventureAccounts.TryGetValue(account, out var previous);
        _file.AdventureAccounts[account] = WithAccountChallenges(previous, next);
        CharRow? result = null;
        try
        {
            result = contracts == null ? CommitCharacterState(row, state, level) :
                CommitPremiumGift(row, state, contracts);
            return result;
        }
        finally
        {
            if (result == null)
            {
                if (existed) _file.AdventureAccounts[account] = previous!;
                else _file.AdventureAccounts.Remove(account);
            }
        }
    }

    internal CharRow? ClaimGrowthCapsule(CharRow row)
    {
        if (row.Level is < AdventureRules.CapsuleMinLevel or > AdventureRules.CapsuleMaxLevel)
            return null;
        lock (_gate)
        {
            var data = AdventureData(row.AccountId);
            ulong units = Math.Min((ulong)AdventureRules.CapsuleMaxCount, data.Capsule / AdventureRules.CapsuleUnit);
            if (units == 0) return null;
            ulong award = units * AdventureRules.CapsuleReward;
            var gain = AddExpToState(row.StateJson, award);
            if (gain.Level < row.Level || gain.TotalExp <= GetExp(row)) return null;
            var state = WithExpAndLevel(row.StateJson, gain.TotalExp, gain.Level);
            // One previously earned point can only contribute to the team once.
            var next = data with { Capsule = data.Capsule - units * AdventureRules.CapsuleUnit,
                Redeemed = SumExperience(data.Redeemed, award) };
            return CommitTeamAndCharacter(row, next, state, gain.Level);
        }
    }

    internal CharRow? SetAdventureDisplay(string account, int job, int branch, int character, int stage = 0)
    {
        lock (_gate)
        {
            var candidates = AdventureRules.Members(_file.Characters.Where(c => c.AccountId == account &&
                c.Job == job && AdventureRules.Branch(c) == branch && AdventureRules.Stage(c) >= stage));
            var selected = character == 0 ? candidates.FirstOrDefault() : candidates.FirstOrDefault(c => c.Id == character);
            if (selected == null) return null;
            var old = AdventureData(account);
            var display = old.Display == null ? new Dictionary<int,int>() : new Dictionary<int,int>(old.Display);
            if (character == 0) display.Remove(AdventureRules.Key(selected));
            else display[AdventureRules.Key(selected)] = character;
            SaveAdventureData(account, old with { Display = display });
            return selected;
        }
    }
}
