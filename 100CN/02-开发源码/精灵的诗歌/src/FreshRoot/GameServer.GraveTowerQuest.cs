#nullable enable
using System.IO;
using System.Linq;
using System.Threading.Tasks;

namespace FreshRoot;

public sealed partial class GameServer
{
    // 100003239_(0,11)_start.map places one quest-only Dummy.obj at
    // 622,782. The introduction is independent of floor-clear or title credit.
    private async Task<bool> HandleGraveTowerQuestAsync(Stream stream, GameSession s, uint code, byte[] body)
    {
        if (s.DungeonId!=100002473 || code!=109079575 || !QuestObjects.IsObjectReport(body)) return false;
        const uint quest=12476;
        if (s.Phase!="Dungeon" || s.MapId!=100003239 || s.PlayerDead ||
            s.SettlementStarted || s.SettlementPublished || !CurrentPlayer(s) ||
            s.Selected is not { Level: >=100 } row || !s.AcceptedQuests.Contains(quest) ||
            !CharStore.GetAcceptedQuests(row).Contains(quest) || !QuestCatalog.RequirementsMet(row,quest) ||
            s.DestroyedQuestObjects.ContainsKey((s.MapId,code))) return true;

        var result=_store.RecordEpicHuntKill(row,s.DungeonId,code,s.DungeonDifficulty,3,false,quest);
        if (result.Row==null) return true;
        s.DestroyedQuestObjects[(s.MapId,code)]=1;
        if (result.Changed) ApplyTicketRow(s,result.Row);
        await SendAsync(stream,s,0,561,Packets.ActiveQuestList(
            QuestCatalog.EffectiveAccepted(result.Row,s.AcceptedQuests),result.Row),"grave-tower-entry561");
        return true;
    }
}
