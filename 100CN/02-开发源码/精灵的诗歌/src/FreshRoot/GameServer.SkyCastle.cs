#nullable enable
using System.IO;
using System.Linq;
using System.Threading.Tasks;

namespace FreshRoot;

public sealed partial class GameServer
{
    // new_westcoast.twn, gate 185. Do not manufacture any completion flags.
    private async Task SyncSkyCastleGateAsync(Stream stream, GameSession s)
    {
        if (s.Town != 40 || s.Area != 7 || s.Phase != "Town" ||
            s.SpecialRunKind != 0 || s.Selected is not { } row || row.AccountId != s.Account) return;
        var accepted = CharStore.GetAcceptedQuests(row);
        var active = QuestCatalog.EffectiveAccepted(row, accepted);
        s.AcceptedQuests = accepted;
        await SendQuestSnapshotAsync(stream, s, row, Packets.ActiveQuestList(active, row),
            "sky-gate561", "sky-gate342");
        await SendAsync(stream, s, 0, 21, Packets.QuestList(row.Level,
            QuestCatalog.Available(row, Activities)), "sky-gate21");
        var done = QuestCatalog.EffectiveCompleted(row);
        _log.Write($"DIAG west-coast-gate185 level={row.Level} area3161={done.Contains(3161u)} step3162={done.Contains(3162u)} story3163={active.Contains(3163u)} story3164={active.Contains(3164u)} pass3167={done.Contains(3167u)}");
    }

    // skycastle.wdm distinguishes two identically named towers.
    // An in-progress quest opens 11. Finishing the pass opens 10.
    private static string? SkyCastleEntryReason(GameSession s, uint dungeon, byte difficulty)
    {
        if (s.Selected is not { } row || row.AccountId != s.Account) return "character";
        if(s.Town!=40 || s.Area!=7)return "gate";
        if (row.Level < 17) return "level";
        if (difficulty > 1) return "difficulty";
        var done = QuestCatalog.EffectiveCompleted(row);
        if (!done.Contains(3161u)) return "area-quest";
        if (dungeon == 10) return done.Contains(3167u) ? null : "pass";
        var active = QuestCatalog.EffectiveAccepted(row, CharStore.GetAcceptedQuests(row));
        if (active.Any(q => (q is 3163u or 3164u) && QuestCatalog.RequirementsMet(row, q))) return null;
        return "active-quest";
    }
}
