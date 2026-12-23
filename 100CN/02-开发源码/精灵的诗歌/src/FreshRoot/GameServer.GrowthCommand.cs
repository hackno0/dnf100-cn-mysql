using System;
using System.Linq;

namespace FreshRoot;

internal static class GrowthCommand
{
    internal const uint Town = 154;
    internal const uint Instructor = 400001413;
    internal static bool IsQuest(uint id) => id is 8895 or 8896;
    internal static bool IsDungeon(uint id) => id is >= 400002101 and <= 400002104;
}

public sealed partial class GameServer
{
    // Both instructors and both quests reference event 368. Consult the same
    // effective event list as the quest catalog, including scheduled closure.
    private bool GrowthCommandOpen(GameSession s) =>
        CurrentPlayer(s) && s.Phase == "Town" && s.Selected.Level >= 100
        && Activities.VisibleEventIds().Contains((ushort)368);

    private bool GrowthCommandDialogue(GameSession s, uint quest)
    {
        if (!GrowthCommandOpen(s)) return false;
        // The first quest speaks to 400001412 in Seria's room. The second
        // starts at the same NPC but must be completed with 400001413 in HQ.
        return quest switch
        {
            8895 => s.Town == 38 && s.Area == 1,
            8896 => s.Town == GrowthCommand.Town && s.Area == 0
                && CharStore.GetCompletedQuests(s.Selected).Contains(8895u),
            _ => false
        };
    }

    private void CheckGrowthCommandArea(GameSession s, uint previousTown, uint previousArea,
        int previousX, int previousY, byte previousDir, byte[] body)
    {
        if (s.Town != GrowthCommand.Town) return;
        // chn_growth_command_town.twn: area 0 needs level 100 and 8895.
        // area 1 is the adjoining dungeon lobby, reached from the main map.
        bool leaving = previousTown == GrowthCommand.Town && previousArea == 0 &&
            s.Area == 0 && body.Length >= 20 && BitConverter.ToUInt32(body, 16) == GrowthCommand.Instructor;
        bool open = GrowthCommandOpen(s);
        if (leaving || (previousTown == GrowthCommand.Town && !open))
        {
            s.Town = 38; s.Area = 1; s.X = 450; s.Y = 234; s.Dir = 5;
            return;
        }
        if (open && ((s.Area == 0 && CharStore.GetCompletedQuests(s.Selected).Contains(8895u))
            || (s.Area == 1 && previousTown == GrowthCommand.Town && previousArea <= 1))) return;
        s.Town = previousTown; s.Area = previousArea;
        s.X = previousX; s.Y = previousY; s.Dir = previousDir;
        _log.Write("DIAG growth-command area rejected: check event 368, town, level and quest 8895");
    }
}
