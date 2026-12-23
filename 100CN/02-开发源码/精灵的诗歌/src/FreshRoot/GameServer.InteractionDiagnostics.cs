using System;
namespace FreshRoot;
public sealed partial class GameServer
{
    // These are peer/social, dungeon-entry and past-quest requests only. Never trace authentication or chat bodies.
    private void TracePlayerInteraction(GameSession session, ushort opcode, byte[] body)
    {
        if (session.Selected == null || opcode is not (2 or 10 or 11 or 12 or 13 or 14 or 15 or 16 or 113 or 116 or 1422 or 80 or 204 or 205 or 208)) return;
        session.InteractionTraceCounts.TryGetValue(opcode, out int count);
        if (count >= 16) return;
        session.InteractionTraceCounts[opcode] = count + 1;
        string payload = body.Length <= 64 ? Convert.ToHexString(body) : "oversize-omitted";
        _log.Write($"DIAG player-interaction op={opcode} char={session.Selected.Id} port={session.GamePort} phase={session.Phase} town={session.Town}/{session.Area} xy={session.X},{session.Y} length={body.Length} payload={payload}");
    }
}
