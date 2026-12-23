#nullable enable
using System.IO;
using System.Linq;
using System.Threading.Tasks;

namespace FreshRoot;

public sealed partial class GameServer
{
    // dungeon 4000 uses a shared map rather than a 13602-only story route.
    // downroom3.map (1,9) places one Cage_Hiden at 110,270 beside code 37073.
    private async Task<bool> HandleMermaidQuestAsync(Stream stream, GameSession s, uint code, byte[] body)
    {
        if (s.DungeonId != 4000 || code != 37080 || !QuestObjects.IsObjectReport(body)) return false;
        const uint quest = 13602;
        if (s.Phase != "Dungeon" || s.MapId != 11211 || s.SettlementStarted || s.SettlementPublished ||
            !CurrentPlayer(s) || s.Selected is not {} row || s.PlayerDead ||
            !s.AcceptedQuests.Contains(quest) || !QuestCatalog.RequirementsMet(row,quest) ||
            !CharStore.GetAcceptedQuests(row).Contains(quest) ||
            s.DestroyedQuestObjects.ContainsKey((s.MapId,code))) return true;

        var result = _store.RecordEpicHuntKill(row, s.DungeonId, code, s.DungeonDifficulty, 3, false, quest);
        if (result.Row == null) return true;
        s.DestroyedQuestObjects[(s.MapId,code)] = 1;
        if (result.Changed) ApplyTicketRow(s,result.Row);
        await SendAsync(stream,s,0,561,Packets.ActiveQuestList(
            QuestCatalog.EffectiveAccepted(result.Row,s.AcceptedQuests),result.Row),"mermaid-cage561");
        return true;
    }
}
