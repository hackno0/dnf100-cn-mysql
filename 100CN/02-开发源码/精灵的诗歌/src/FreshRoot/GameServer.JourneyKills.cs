#nullable enable
using System;
using System.Collections.Generic;
using System.Linq;

namespace FreshRoot;

public sealed partial class CharStore
{
    // One absolute result per account, never one record per mob. Every version
    // in (FromVersion, Version] is a kill in the same service day and week.
    internal sealed record JourneyKillRun(int Day, int Week, long FromVersion,
        long Version, int Today, long Total);

    internal KeyValuePair<string, JourneyKillRun>[] ReadJourneyKills()
    {
        lock (_gate) return _file.JourneyKills?.ToArray() ?? [];
    }

    // Caller holds the auction lock, just as in CommitAuctionEdits.
    // Stage only this table. Do not publish it on a failed durable write or
    // disturb LatestAuctionChange, which belongs to the two-file transaction.
    internal bool SaveJourneyKill(string account, JourneyKillRun kill)
    {
        lock (_gate)
        {
            var db = _file.Stage();
            db.JourneyKills = _file.JourneyKills is {} saved ? new(saved) : new();
            if (db.JourneyKills.TryGetValue(account, out var last) && last != null &&
                last.Day == kill.Day && last.Week == kill.Week && last.Version == kill.FromVersion &&
                last.FromVersion >= 0 && last.FromVersion < last.Version &&
                last.Today == kill.Today - 1 && last.Total == kill.Total - 1)
                kill = kill with { FromVersion = last.FromVersion };
            db.JourneyKills[account] = kill;
            try { SaveFile(db); return true; }
            catch (Exception) { return false; } // SaveFile logged it. Retry via the full auction commit.
        }
    }
}

public sealed partial class GameServer
{
    // Only the two kill counters and Version change here. Rollover, claims,
    // mail, pickup, other journey facts and market edits use the original commit.
    private bool TrySaveJourneyKill(AuctionState state, string account, Festival old, Festival updated)
    {
        var before = old.Journey;
        var after = updated.Journey;
        if (state.Pending != null || state.History.Count > 2000 ||
            before.Day != after.Day || before.Week != after.Week ||
            before.Version < 0 || after.Version != before.Version + 1 ||
            before.TodayMonsters < 0 || after.TodayMonsters <= 0 ||
            before.Progress[1] < 0 || after.Progress[1] <= 0 ||
            after.TodayMonsters != before.TodayMonsters + 1 ||
            after.Progress[1] != before.Progress[1] + 1) return false;

        var kill = new CharStore.JourneyKillRun(after.Day, after.Week, before.Version,
            after.Version, after.TodayMonsters, after.Progress[1]);
        // Match StageMarket's copy-on-write boundary without copying any listings.
        var festivals = new Dictionary<string, Festival>(state.Festivals) { [account] = updated };
        if (!_store.SaveJourneyKill(account, kill)) return false;
        state.Festivals = festivals;
        return true;
    }

    // Called while loading, after resolving any Pending transaction, before
    // exposing the auction. A regular save can already include part or all of
    // a run. Never replay events, replace the whole book or restore claim flags.
    private void RestoreJourneyKills(AuctionState state)
    {
        // These receipts belong only to the standalone file store.
        if (_store.PostgresUp || state.Festivals is not { Count: > 0 }) return;
        foreach (var (account, run) in _store.ReadJourneyKills())
        {
            if (run == null || !state.Festivals.TryGetValue(account, out var festival) ||
                festival?.Journey is not {} book) continue;
            if (book.Version >= run.Version) continue;
            if (book.Day != run.Day || book.Week != run.Week ||
                run.FromVersion < 0 || book.Version < run.FromVersion ||
                book.Progress is not { Length: 12 } || book.Progress[1] < 0 || book.TodayMonsters < 0 ||
                run.Total < 0 || run.Today < 0 ||
                run.Total - book.Progress[1] != run.Version - book.Version ||
                (long)run.Today - book.TodayMonsters != run.Version - book.Version)
            {
                _log.Write("danjin-journey-kill-snapshot mismatch, kept auction progress");
                continue;
            }
            long[] progress = [..book.Progress];
            progress[1] = run.Total;
            state.Festivals[account] = festival with
            {
                Journey = book with { Progress = progress, TodayMonsters = run.Today, Version = run.Version }
            };
        }
    }
}
