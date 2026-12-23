#nullable enable
using System.IO;
using System.Linq;
using System.Threading.Tasks;

namespace FreshRoot;

public sealed partial class GameServer
{
    // CN100 [name] references in the 26 challenge reward .stk files.
    private static string AdventurePrizeName(int item) => item switch
    {
        10315778 => "冥域时空的象征",
        10313632 or 10313646 or 10313647 or 10314805 or 10315159 or 10319324 or 10320166
            => "冒险团挑战达成奖励",
        >=490017496 and <=490017501 or >=490017705 and <=490017716 => "冒险团挑战达成礼盒",
        _ => $"物品 {item}"
    };

    // Reading another player's team is never a reason to choose a recipient.
    // Only award on the account's own active character, in town. The normal
    // login inventory already includes the award if N13 has not been sent.
    private async Task SyncAdventureChallengesAsync(Stream stream, GameSession session,
        bool refreshRoster, bool retry, bool opening = false)
    {
        var row = session.Selected;
        if (row == null || row.AccountId != session.Account) return;
        string account = row.AccountId;
        int mastery = row.Level < 100 ? 0 : (int)AdventureMastery.Level(_store.CharacterMastery(row));
        bool town = session.Phase == "Town";
        refreshRoster |= mastery != session.ChallengeMasteryLevel;
        if (!opening && !refreshRoster && !(town && retry && session.ChallengeAwardPending) &&
            session.LastChallengeState == _store.AdventureChallengeToken(account)) return;

        var challenges = _store.AdventureChallenges(account, refreshRoster);
        session.ChallengeMasteryLevel = mastery;
        bool wasPending = session.ChallengeAwardPending;
        session.ChallengeAwardPending = false;
        var current = row;
        for (int index=0;index<challenges.Length;index++)
        {
            var challenge=challenges[index];
            if (!challenge.Completed || challenge.Claimed) continue;
            var updated = town ? _store.ClaimAdventureChallenge(current, challenge.Id) : null;
            if (updated == null)
            {
                session.ChallengeAwardPending = true;
                continue;
            }
            // Keep the snapshot in step with the successful item/emotion commit.
            challenges[index]=challenge with { Claimed=true };
            if (updated != current)
            {
                ApplyTicketRow(session, updated);
                current = updated;
            }
        }
        session.LastChallengeState = _store.AdventureChallengeToken(account);
        if (current != row && session.BackpackInitSent && session.AdventureOwner == row.Id)
        {
            await SendQuestInventoryChangesAsync(stream, session, row, current);
            await PublishBagReceiptAsync(stream,session,"冒险团挑战",row,current,AdventurePrizeName);
        }
        if (town && session.ChallengeAwardPending && session.BackpackInitSent && (opening || !wasPending))
            await ActivityTextAsync(stream,session,"冒险团挑战还有奖励未到账。请检查背包空间，回到城镇重新打开冒险团领取。");

        // N1763 replaces the owner's list. N1765 advances an existing entry
        // without losing the pin or redisplaying older completions as new.
        int featured = _store.GetFeaturedChallenge(account);
        var previous = session.ChallengeRows;
        bool reset = opening || session.AdventureOwner != row.Id || previous == null ||
            previous.Length != challenges.Length || session.FeaturedChallenge != featured;
        bool changed = false;
        if (reset)
        {
            await SendAsync(stream, session, 0, 1763, Packets.AdventureChallenges(challenges, featured),
                "adventure-challenges1763");
        }
        else
        {
            for (int i = 0; i < challenges.Length; ++i)
            {
                var entry = challenges[i];
                var old = previous![i];
                if (entry.Count == old.Count && entry.Completed == old.Completed) continue;
                changed = true;
                await SendAsync(stream, session, 0, 1765,
                    Packets.AdventureChallengeChanged(challenges, entry), "adventure-challenge1765");
            }
        }
        session.ChallengeRows = challenges;
        session.FeaturedChallenge = featured;
        if (reset || changed)
            await ShareChallengesAsync(session, challenges, featured);
    }

    private async Task ShareChallengesAsync(GameSession subject, ChallengeView[] challenges, int featured)
    {
        foreach (var other in OtherAdventureMembers(subject))
        {
            if (other.FeaturedChallenge == featured && other.ChallengeRows != null &&
                other.ChallengeRows.SequenceEqual(challenges)) continue;
            await SendToSessionAsync(other, 0, 1763, Packets.AdventureChallenges(challenges, featured),
                "adventure-shared-challenges1763");
            other.ChallengeRows = challenges;
            other.FeaturedChallenge = featured;
        }
    }

    private async Task SendVisitingChallengesAsync(Stream stream, GameSession viewer, string account)
    {
        var rows = _store.AdventureChallenges(account, refreshRoster: false);
        await SendAsync(stream, viewer, 0, 1773,
            Packets.AdventureChallenges(rows, _store.GetFeaturedChallenge(account), visitor: true),
            "adventure-visitor-challenges1773");
    }

    private async Task HandleFeaturedChallengeAsync(Stream stream, GameSession session, byte[] body)
    {
        if (!CurrentPlayer(session) || session.Selected == null || session.Account == null ||
            session.Selected.AccountId != session.Account || session.AdventureOwner != session.Selected.Id ||
            body.Length != 2 || !_store.SetFeaturedChallenge(session.Account, body))
        {
            await SendAsync(stream, session, 1, 1723, Packets.Fail(1), "adventure-feature-invalid");
            return;
        }
        session.FeaturedChallenge = _store.GetFeaturedChallenge(session.Account);
        await SendAsync(stream, session, 1, 1723, Packets.Ack(body), "adventure-feature1723");
        var rows = _store.AdventureChallenges(session.Account, refreshRoster: false);
        await ShareChallengesAsync(session, rows, session.FeaturedChallenge);
    }
}
