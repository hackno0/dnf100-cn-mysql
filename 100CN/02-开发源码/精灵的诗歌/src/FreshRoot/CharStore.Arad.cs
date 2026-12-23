#nullable enable
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Text.Json;

namespace FreshRoot;

public sealed partial class CharStore
{
    // A connection boundary distinguishes offline time from online time.
    // Count simultaneous local characters once, even on a channel change.
    private readonly Dictionary<string, HashSet<int>> _aradOnline = new();

    private static AradAccount? ReadArad(AdventureAccount account)
    {
        if (string.IsNullOrEmpty(account.AradState)) return new();
        try
        {
            var value = JsonSerializer.Deserialize<AradAccount>(account.AradState);
            return value is { Skills.Length: 4, Roster: not null, Campaign: not null, Gabriel: not null }
                ? value : null;
        }
        catch (JsonException) { return null; } // Never replace an unreadable roster.
    }

    internal byte[]? AdventureSkillView(string account,int level)
    {
        lock (_gate)
        {
            var state = ReadArad(AdventureData(account));
            return state == null ? null : Packets.AradSkills(level,state.Skills);
        }
    }

    internal void MarkAradConnection(string account, int id, bool connected)
    {
        if (PostgresUp || string.IsNullOrEmpty(account)) return;
        lock (_gate)
        {
            if (!_aradOnline.TryGetValue(account, out var online))
            {
                if (!connected) return;
                _aradOnline[account] = online = new();
            }
            if (connected)
            {
                if (!online.Add(id) || online.Count > 1) return;
            }
            else
            {
                if (!online.Remove(id)) return;
                if (online.Count == 0) _aradOnline.Remove(account);
            }
            var data = AdventureData(account);
            if (ReadArad(data) is not { } state || state.Campaign.Runs.Count == 0) return;
            AradCampaign.Advance(state.Campaign, DateTimeOffset.UtcNow, !connected);
            // The local ordinary fight cannot survive leaving its game scene.
            // Long expeditions continue when all local clients have left.
            if (connected || online.Count == 0 || state.ActivePlayer == id)
            {
                state.Campaign.Runs.RemoveAll(r => AradCampaign.Resolve(r.Dungeon)?.Raid == null);
                state.ActivePlayer = 0;
            }
            SaveAdventureData(account, data with { AradState = JsonSerializer.Serialize(state) });
        }
    }

    private static AradSeat ReadAradMember(byte[] body) =>
        new(BitConverter.ToUInt32(body, 1), BitConverter.ToUInt32(body, 5), body[0]);

    private static bool SetAradPreset(AradAccount state, ushort op, byte[] body)
    {
        if (body.Length < 8) return false;
        uint index = BitConverter.ToUInt32(body);
        if (index > 10) return false;
        var existing = index == 0 ? state.Current : state.Roster.Presets.FirstOrDefault(p => p.Index == index);
        string name = existing?.Name ?? "";
        var seats = existing?.Seats ?? new AradSeat[4];
        if (op == 1798)
        {
            if (body.Length != 73) return false;
            seats = new AradSeat[4];
            for (int i = 0; i < 4; i++)
                seats[i] = Packets.ReadAradSeat(body.AsSpan(25 + 12 * i));
        }
        else
        {
            int length = BitConverter.ToInt32(body, 4);
            if (index == 0 || length is < 1 or > 20 || length != body.Length - 8) return false;
            var encoding = Encoding.GetEncoding(54936);
            name = encoding.GetString(body, 8, length);
            if (string.IsNullOrWhiteSpace(name) || !encoding.GetBytes(name).AsSpan().SequenceEqual(body.AsSpan(8)))
                return false;
        }
        var preset = new AradPreset(index, name, seats);
        if (index != 0) return AradRoster.SavePreset(state.Roster, preset);
        var members = new HashSet<(bool, int)>();
        foreach (var seat in seats)
        {
            if (seat.Empty) continue;
            var unit = AradRoster.Resolve(state.Roster, seat);
            if (unit == null || !members.Add((unit.Own,unit.Id))) return false;
        }
        state.Current = preset;
        return true;
    }

    // All mutable state below belongs to a deserialized private copy. A rejected
    // operation cannot spend a ticket, claim a run, or partially update a bag.
    internal AradView? AradAction(CharRow expected, ushort op, byte[] body, Action<string>? declined = null, bool pcRoom = false)
    {
        AradView? Decline(string reason)
        {
            declined?.Invoke(reason);
            // Do not collect names, wallet balances or body contents.
            if (op == 1801) _log.Write("DIAG arad-draw declined " + reason);
            return null;
        }
        if (PostgresUp) return Decline("storage-mode");
        if (op == 1801 && body.Length != 4) return Decline("length");
        lock (_gate)
        {
            string account = expected.AccountId;
            var rows = _file.Characters.Where(c => c.AccountId == account).ToArray();
            var row = rows.FirstOrDefault(c => c.Id == expected.Id);
            if (row == null || row.StateJson != expected.StateJson || row.Level != expected.Level) return Decline("changed-character");
            var data = AdventureData(account);
            var state = ReadArad(data);
            if (state == null) return Decline("roster-data");
            var now = DateTimeOffset.UtcNow;
            int day = AdventureServiceDay();
            AradGabriel.RollOver(state.Gabriel, day);
            var roster = state.Roster;
            var campaign = state.Campaign;
            AradRoster.Sync(roster, rows);
            if (state.Current != null)
                for (int i = 0; i < state.Current.Seats.Length; ++i)
                    if (AradRoster.Resolve(roster, state.Current.Seats[i]) == null) state.Current.Seats[i] = default;
            AradCampaign.Advance(campaign, now, _aradOnline.ContainsKey(account));
            int credit = 0;
            bool encounter = false;
            string player = row.StateJson;
            AradPick[]? picks = null;
            AradSettlement? result = null;
            switch (op)
            {
                case 1395: // account overview only, no implicit reward
                    break;
                case 1800 when body.Length == 1:
                case 1805 when body.Length == 0:
                    if (!state.TutorialGift)
                    {
                        if (!data.Materials.Change(10316385, 10, out var welcome)) return null;
                        data = data with { Materials = welcome };
                        state.TutorialGift = true;
                    }
                    if (op == 1805)
                        credit = AradRoster.CreditLogin(state,day,AdventureRules.AdventureCoinLimit - data.Coins);
                    break;
                case 1795 when body.Length is 6 or 8:
                {
                    uint skill = BitConverter.ToUInt32(body);
                    if (skill == 4 && BitConverter.ToUInt16(body, 4) == 0)
                        Array.Clear(state.Skills);
                    else
                    {
                        if (skill >= 4 || body.Length != 8) return null;
                        int points = BitConverter.ToInt32(body, 4);
                        if (points < 0 || points > AdventureRules.MaximumLevel) return null;
                        state.Skills[skill] = points;
                        if (state.Skills.Sum() > TeamProgress(data, rows).Level) return null;
                    }
                    break;
                }
                case 1798:
                case 1799:
                    if (!SetAradPreset(state, op, body)) return null;
                    break;
                case 1801 when body.Length == 4:
                {
                    int kind = BitConverter.ToInt32(body);
                    int price = AradRoster.DrawCost(kind);
                    if (price < 1) return Decline("pick-kind");
                    if (!AradRoster.CanFitDraw(roster,kind)) return Decline("capsule-space");
                    if (kind == 2)
                    {
                        int gold = GetGold(row);
                        if (!AradRoster.GoldAvailable(roster, day)) return Decline("weekly-gold");
                        if (gold < price) return Decline("gold");
                        player = WithGold(player, gold - price);
                    }
                    else
                    {
                        if (!data.Materials.Pay(price, out var paid)) return Decline("tickets-or-gems");
                        data = data with { Materials = paid };
                    }
                    picks = AradRoster.Draw(roster, kind, day);
                    if (picks == null) return Decline("roster-capacity");
                    state.Recruited = true;
                    data = WithAradChallenges(data, mercenaries: roster.Mercenaries);
                    break;
                }
                case 1802 when body.Length == 13:
                    if (!AradRoster.UseCapsules(roster, ReadAradMember(body), BitConverter.ToInt32(body, 9))) return null;
                    // Guide 28 grants milestones automatically. An outstanding
                    // milestone is retried on C1836 when the wallet has space.
                    credit = AradRoster.ClaimLevelRewards(AradRoster.Resolve(roster, ReadAradMember(body))!,
                        AdventureRules.AdventureCoinLimit - data.Coins);
                    break;
                case 1803 when body.Length == 4:
                {
                    var offer = AradGabriel.Buy(state.Gabriel, BitConverter.ToUInt32(body));
                    if (offer == null || offer.Price <= 0) return Decline("gabriel-closed");
                    if (offer.Price > data.Coins) return Decline("coins");
                    if (!GrantAradItems(row, new() { [(int)offer.Item] = 1 }, ref player, ref data))
                        return Decline("gabriel-space");
                    data = data with { Coins = data.Coins - (int)offer.Price };
                    break;
                }
                case 1804 when body.Length == 0:
                    if (!AradGabriel.Close(state.Gabriel)) return null;
                    break;
                case 1836 when body.Length == 9:
                    if (AradRoster.Resolve(roster, ReadAradMember(body)) is not { } unit ||
                        (credit = AradRoster.ClaimLevelRewards(unit, AdventureRules.AdventureCoinLimit - data.Coins)) < 1)
                        return Decline("level-reward");
                    break;
                case 1793:
                case 1794:
                case 1833:
                case 1834:
                case 1835:
                    if (op == 1794 && state.ActivePlayer != row.Id) return null;
                    if (!AradBattle(op, body, now, state, out result, pcRoom)) return null;
                    if (op == 1793) state.ActivePlayer = row.Id;
                    if (op == 1794) state.ActivePlayer = 0;
                    if (result is { Won: true })
                    {
                        var stage = AradCampaign.Resolve(result.Dungeon)!;
                        credit = Math.Min(result.Coins, Math.Max(0, AdventureRules.AdventureCoinLimit - data.Coins));
                        if (credit != result.Coins)
                        {
                            campaign.SessionCoins = Math.Max(0, campaign.SessionCoins - (result.Coins - credit));
                            result = result with { Coins = credit, AttributeCoins = Math.Max(0, credit - (result.Coins - result.AttributeCoins)),
                                SessionCoins = campaign.SessionCoins };
                        }
                        if (stage.Raid != null)
                        {
                            string? delivery = QueueAradMail(player, result.Items);
                            if (delivery == null) return null;
                            player = delivery;
                        }
                        else
                        {
                            if (!GrantAradItems(row, result.Items, ref player, ref data)) return null;
                            encounter = AradGabriel.Encounter(state.Gabriel, day);
                        }
                        int exp = AradRoster.StageExp(stage.Id);
                        if (exp > 0)
                            foreach (var seat in result.Seats)
                                if (AradRoster.Resolve(roster, seat) is { } active)
                                {
                                    AradRoster.Gain(active, exp);
                                    credit += AradRoster.ClaimLevelRewards(active,
                                        AdventureRules.AdventureCoinLimit - data.Coins - credit);
                                }
                        data = WithAradChallenges(data, stage.Region, stage.Floor, stage.Mode,
                            daily: stage.Mode == 2, settledRaid: stage.Raid, hidden: result.Hidden, campaign: campaign);
                    }
                    break;
                default: return null;
            }

            if (credit < 0 || credit > AdventureRules.AdventureCoinLimit - data.Coins) return Decline("coin-capacity");
            var next = data with { Coins = data.Coins + credit, AradState = JsonSerializer.Serialize(state) };
            if (player != row.StateJson)
            {
                row = CommitTeamAndCharacter(row, next, player, row.Level);
                if (row == null) return Decline("save-conflict");
            }
            else if (_file.AdventureAccounts.GetValueOrDefault(account) != next)
            {
                // #2520 第八季任务 3 是“参加阿拉德冒险”。只在 C1793 核准新的一场时登记，
                // 随冒险团同次保存。打开页签、编队、讨伐、C1794 结束都不重复登记。
                if (op == 1793)
                    CommitWithPassFact(row, 60, 1, () =>
                    {
                        SaveAdventureData(account, next);
                        return row;
                    });
                else SaveAdventureData(account, next);
            }
            return new(row, rows, state, TeamProgress(next, rows), day, picks, credit, result, encounter);
        }
    }

    private static bool GrantAradItems(CharRow row, Dictionary<int,int> items, ref string player, ref AdventureAccount data)
    {
        var inventory = GetInventory(row);
        bool changed = false;
        foreach (var (item, count) in items)
        {
            if (count <= 0) return false;
            if (AdventureRules.Currency(item) == TeamCurrency.Summon)
            {
                if (!data.Materials.Change(item, count, out var more)) return false;
                data = data with { Materials = more };
            }
            else
            {
                if (!PlaceInBag(row, inventory, item, count, out var grant) || LockedInBag(row, grant.Slot)) return false;
                changed = true;
            }
        }
        if (!changed) return true;
        string? next = WriteReceivedItems(row, player, inventory);
        if (next == null) return false;
        player = next;
        return true;
    }
}
