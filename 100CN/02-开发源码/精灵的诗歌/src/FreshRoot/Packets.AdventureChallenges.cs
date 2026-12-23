#nullable enable
using System;
using System.Buffers.Binary;
using System.IO;
using System.Linq;

namespace FreshRoot;

public sealed partial class CharStore
{
    internal int GetFeaturedChallenge(string account)
    {
        lock (_gate)
            return _file.AdventureAccounts.TryGetValue(account, out var data)
                ? data.FeaturedChallenge : 0;
    }

    // C1723 selects a fully achieved category. It neither grants a reward
    // nor chooses a single stage of a multi-stage challenge.
    internal bool SetFeaturedChallenge(string account, byte[] body)
    {
        if (PostgresUp || body.Length != 2) return false;
        int category = BinaryPrimitives.ReadInt16LittleEndian(body);
        if (category <= 0) return false;
        lock (_gate)
        {
            if (!_file.AdventureAccounts.TryGetValue(account, out var data) ||
                data.FeaturedChallenge == category) return false;
            var rules = ChallengeCatalog.Rules.Where(r => r.Category == category).ToArray();
            if (rules.Length == 0) return false;
            var ledger = ChallengeLedger.Read(data.ChallengeState);
            if (!rules.All(rule => ledger.Finished.ContainsKey(rule.Id))) return false;
            SaveAdventureData(account, data with { FeaturedChallenge = category });
            return true;
        }
    }
}

public static partial class Packets
{
    // Third column in CN100 adventurechallenge.etc [challenge list].
    // The two CN-only categories explicitly belong to tab 2.
    private static byte AdventureChallengeTab(int category) => category switch
    {
        >= 1001 and <= 1018 => 1,
        >= 2001 and <= 2026 or 10000 or 10001 => 2,
        >= 3001 and <= 3018 => 3,
        >= 4001 and <= 4022 => 4,
        _ => throw new ArgumentOutOfRangeException(nameof(category))
    };

    // The client traverses this list from back to front and looks each
    // value up in the category table, not in the individual mission table.
    private static void WriteRecentChallengeCategories(BinaryWriter writer, ChallengeView[] rows)
    {
        var recent = rows.Where(v => v.Completed)
            .GroupBy(v => ChallengeCatalog.Find(v.Id)!.Category)
            .OrderBy(group => group.Max(v => v.FinishedDate))
            .ThenBy(group => group.Key)
            .ToArray();
        writer.Write(checked((short)recent.Length));
        foreach (var group in recent) writer.Write(checked((short)group.Key));
    }

    private static void WriteChallengeRow(BinaryWriter writer, ChallengeView row, bool visitor)
    {
        writer.Write(checked((short)row.Id));
        if (!visitor) writer.Write(row.Count);
        writer.Write(row.Completed);
    }

    // N1763 for the player and N1773 when inspecting another team.
    // The reader loops from 1 while tab < end, i.e. four groups for end=5.
    // The public view omits the integer progress value from every row.
    internal static byte[] AdventureChallenges(ChallengeView[] rows, int featured, bool visitor = false)
    {
        using var stream = new MemoryStream();
        using var writer = new BinaryWriter(stream);
        var tabs = rows.ToLookup(v => AdventureChallengeTab(ChallengeCatalog.Find(v.Id)!.Category));
        writer.Write((byte)5);
        for (byte tab = 1; tab < 5; tab++)
        {
            var entries = tabs[tab];
            writer.Write(tab);
            writer.Write(checked((short)entries.Count()));
            foreach (var row in entries) WriteChallengeRow(writer, row, visitor);
        }
        WriteRecentChallengeCategories(writer, rows);
        writer.Write(featured);
        return stream.ToArray();
    }

    // N1765. Only a real change should produce an individual achievement popup.
    internal static byte[] AdventureChallengeChanged(ChallengeView[] rows, ChallengeView changed)
    {
        using var stream = new MemoryStream();
        using var writer = new BinaryWriter(stream);
        writer.Write(AdventureChallengeTab(ChallengeCatalog.Find(changed.Id)!.Category));
        WriteChallengeRow(writer, changed, false);
        WriteRecentChallengeCategories(writer, rows);
        return stream.ToArray();
    }
}

