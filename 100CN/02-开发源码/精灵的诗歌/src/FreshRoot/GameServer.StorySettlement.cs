#nullable enable
using System;
using System.Text.Json.Nodes;

namespace FreshRoot;

public sealed partial class GameServer
{
    // Ordinary scenario routes have an explicit target (or their original
    // boss). Dedicated runs, tutorials and raids own separate settlement rules.
    private static bool IsOrdinaryStory(GameSession s) =>
        DaybreakCard.OnRoute(s) || Ekern.OnRoute(s) || LukeNormal.OnRoute(s) ||
        s.ActiveDungeonRoute is { Quest: > 0 } route && route.Quest == s.SirocoChainQuest &&
        route.Dungeon == s.DungeonId && s.SpecialRunKind == 0 && s.SoulTournament == null &&
        s.GrowthRun == null && s.AccelerationRun == null && s.MiangRun == null && s.Hope == null &&
        s.WatcherRun == null && s.SiroccoChallenge == null && IsStoryDropRoom(s) &&
        s.DungeonId != CharStore.RevelationDungeon && !BladeSongDungeons.IsBladeSongDungeon(s.DungeonId) &&
        !AntonRaidCatalog.IsAntonRaidDungeon((int)s.DungeonId) && SpecialDungeons.Find(s.DungeonId) == null;

    private bool PendingClearOnExit(GameSession s) =>
        s.SettlementStarted && !s.SettlementPublished &&
        (s.Gathering?.Won(s)==true || s.ForestRun != null || s.GrowthRun != null || s.AccelerationRun != null || s.MiangRun != null ||
         RubyFloor03.Find(s)?.Won(s)==true ||
         s.Grief?.Won(s)==true ||
         s.Abaddon?.Won(s)==true ||
         s.Expedition?.Won(s)==true ||
         s.Neo?.Won(s)==true && NeoUnlocked(s) ||
         s.DarkRun is {} dark && dark.Won(s) && DarkActive(s,dark) ||
         s.SanctuaryRun is {} sanctuary && sanctuary.Won(s) && SanctuaryOpen(sanctuary) ||
         s.DungeonId is CharStore.RevelationDungeon or CharStore.HopeDungeon || ClearedPaidRaidRoom(s) ||
         (!_store.PostgresUp && IsOrdinaryStory(s) && s.Phase == "Dungeon" &&
          SirocoQuestChain.IsEndRoom(s.ActiveDungeonRoute!,s.MapId)));

    private static uint OrdinaryClearBasis(GameSession s) =>
        StoryEntry.NoCombatExp(s.DungeonId) ? 0u :
        (uint)Math.Min(uint.MaxValue, (ulong)Packets.ClearExpFor(s.DungeonId, 1.0, s.DungeonDifficulty) * 3uL);

    private (uint Exp, bool UsedPotion, bool UsedJoann) ClearExperience(GameSession s, uint basis)
    {
        var amount = s.Selected!.Level >= 100 ? 0u : AdventureRules.ClearReward(basis, s.Adventure.Level);
        // CN100 premiumlist_new.etc, types 128/129 and 56. Both percentages
        // use the same personal clear reward. Never multiply one by the other.
        int premiumRate = (s.Perks.HasRewardGrade ? 20 : 0) + (s.Perks.BlackDiamond ? 5 : 0);
        if (amount>0 && premiumRate!=0)
            amount=(uint)Math.Min(uint.MaxValue,(ulong)amount*(uint)(100+premiumRate)/100);
        // [exp bonus rate] 2.0 adds twice the clear EXP. Kill XP, quest XP,
        // zero-XP rooms and adventure-group XP have separate rules.
        if (amount>0 && SummerFruit.HasClearElixir(s.Selected,DateTimeOffset.UtcNow))
            amount=(uint)Math.Min(uint.MaxValue,(ulong)amount*3);
        bool boosted = amount > 0 && AssaultPotionActive(s);
        if (boosted) amount = (uint)Math.Min(uint.MaxValue, (ulong)amount * 3 / 2);
        bool joann = amount is > 0 and < uint.MaxValue &&
            JoannBonus(s,Packets.ExperienceDungeonLevel(s.DungeonId));
        if (joann) amount=(uint)Math.Min(uint.MaxValue,(ulong)amount*2);
        return (amount,boosted,joann);
    }

    private CharStore.StoryClear? SaveStoryClear(GameSession s,CharStore.RecommendedWin03? recommended)
    {
        if (!CurrentPlayer(s) || !StoryScene.EndConfirmed(s)) return null;
        uint basis = OpalExpAmount(OrdinaryClearBasis(s),OpalExp(s));
        var (experience,boosted,joann) = ClearExperience(s,basis);
        var before = s.Selected!;
        // The same pre-level-up draw is sent on N35 and survives a failed save.
        EnsureCardRound(s);
        var saved = _store.CommitStoryClear(s,experience,basis,BladeSongOpen(),recommended);
        if (saved == null)
        {
            // A different write may have advanced the same character. Keep the
            // room unsettled and start the next attempt from the saved snapshot.
            if (_store.FindCharacter(before.Id) is { } current && current.AccountId == s.Account &&
                current != before) ApplyTicketRow(s,current);
            _log.Write($"DIAG story progress pending dungeon={s.DungeonId}");
            return null;
        }
        if (EventCampaign(s) is {Fought:true} campaign)
            campaign.Saved=true;
        if (CharStore.GetExp(saved.Row) > CharStore.GetExp(before))
        {
            if (boosted) --s.AssaultPotionClears;
            if (joann) --s.JoannPotionClears;
        }
        ApplyTicketRow(s,saved.Row);
        return saved;
    }
}

public sealed partial class CharStore
{
    internal sealed record StoryClear(CharRow Row, int BeforeLevel, uint Experience);

    // Only the current entry can be settled. The most recent receipt is enough
    // because leaving the map discards the room and the next C16 sets a new time.
    internal StoryClear? CommitStoryClear(GameSession s, uint experience, uint basis, bool growthOpen,
        RecommendedWin03? recommended)
    {
        if (PostgresUp || !s.Authed || s.Phase != "Dungeon" || !s.SettlementStarted ||
            s.SettlementPublished || s.DungeonEnteredAt == default || s.SpecialRunKind != 0 ||
            s.Selected is not { } row || row.AccountId != s.Account ||
            s.ActiveDungeonRoute is not { } layout || layout.Quest != s.SirocoChainQuest ||
            (layout.Quest == 0 && !DaybreakCard.Won(s) && !Ekern.Won(s) && !LukeNormal.Won(s)) ||
            s.DungeonId != layout.Dungeon || !SirocoQuestChain.IsEndRoom(layout,s.MapId) ||
            !StoryScene.EndConfirmed(s)) return null;

        var state = PlanQuestAndTitleClear(row,s.DungeonId,s.DungeonDifficulty,default,null,s.EntryPetSerial);
        state = PetProgress.Grow(row,state,s.EntryPetSerial,s.PetFatiguePaid);
        int level = row.Level;
        if (level >= 100) experience = 0;
        if (experience > 0)
        {
            var gain = AddExpToState(state,experience);
            level = gain.Level;
            state = WithExpAndLevel(state,gain.TotalExp,level);
        }
        var root = JsonNode.Parse(state)!.AsObject();
        long entered = s.DungeonEnteredAt.UtcTicks;
        if (root["story_clear_entry"] is JsonValue last && last.TryGetValue<long>(out var old) && old == entered)
            return null;
        // Keep this in sync with the actual free-card selector. No receipt
        // can exist on a map that explicitly disables the result card.
        if (!StoryEntry.NoResultCard(s.DungeonId) && !PlanStoryCard(s,root)) return null;
        if (Ekern.Is(s.DungeonId) && !PlanEkernClear(s,row,root)) return null;
        if (LukeNormal.Is(s.DungeonId) && !PlanLukeNormal(s,row,ref root)) return null;
        root["story_clear_entry"] = entered;
        var saved = CommitClearProgress(s,row,root.ToJsonString(),level,growthOpen,null,basis,recommended);
        return saved == null ? null : new StoryClear(saved,row.Level,experience);
    }
}
