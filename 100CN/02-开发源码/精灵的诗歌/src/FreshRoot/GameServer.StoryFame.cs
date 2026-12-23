#nullable enable
using System.Linq;
namespace FreshRoot;

public sealed partial class GameServer
{
    // CN100 DGN [enter limit anti evil] together with the same dungeon's
    // [difficult] all value in etc/dungeonetc/antievilinfo.etc.
    // Do not promote the standard mine's recommended value to an entry lock.
    private bool MeetsStoryFame(GameSession s, uint dungeon)
    {
        int minimum = StormLane.Is(dungeon) ? 7743
            : dungeon is 100000199 or 100000209 or 100000210 or 100000211
                      or 100000212 or 100000214 or 100000215 ? 9885 : 0;
        if (minimum == 0) return true;

        bool Eligible(CharRow character)
        {
            int current = _store.EquippedFame(character,out bool missing);
            if (current >= minimum) return true;
            // Unknown contributions must not wrongly lock this member out.
            // The rest of the roster is still checked independently.
            if (missing) return true;
            _log.Write($"DIAG story-entry16 dungeon={dungeon} reason=fame value={current} required={minimum}");
            return false;
        }

        if (!CurrentPlayer(s) || s.Selected is not { } currentRow ||
            currentRow.AccountId!=s.Account || !Eligible(currentRow)) return false;
        if (s.PartyId == 0) return true;
        var members=_parties.Members(s.PartyId);
        if (!members.Any(p=>p.Item1==s.Account && p.Item2==currentRow.Id)) return false;
        foreach (var (account, id) in members)
        {
            if (id == currentRow.Id) continue;
            if (!_online.TryGetValue((int)id, out var member) || !CurrentPlayer(member) ||
                member.Selected is not { } row || row.Id != id || member.Account != account ||
                member.PartyId != s.PartyId || member.GamePort != s.GamePort || !Eligible(row)) return false;
        }
        return true;
    }
}
