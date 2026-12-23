using System;
using System.Collections.Generic;
using System.Linq;

namespace FreshRoot;

// Eight [condition under clear] subtype 11 quests and the explicit full-room
// objective of 3553 ([clear map] 92472 -1). These CN100 mazes have one
// continuous path, no layers and no warps. The file order is not door order.
internal static class StoryFullClear
{
    private static readonly Dictionary<uint,uint[]> Paths = new()
    {
        [3536] = [92314,92313,92317,92316,92315,92312,92311,92310,92318],
        [3543] = [92370,92371,92372,92373,92374,92375,92377,92376,92378,92379,92380],
        [3551] = [92444,92445,92449,92446,92447,92448,92450,92451,92452],
        [3552] = [92453,92454,92458,92455,92457,92456,92459,92460,92461],
        [3553] = [92463,92462,92465,92469,92464,92466,92468,92471,92470,92472],
        [3639] = [91831,91832,91833,91834,91835,91839,91838,91836,91837],
        [3666] = [313051,313058,313057,313056,313055,313053,313052,313054,313059],
        [3751] = [76620,76621,76622,76623,76624,76625,76626,76627,76628],
        [3876] = [70540,70541,70542,70543,70544,70545,70546,70547,70548],
    };

    internal static bool Required(uint quest) => Paths.ContainsKey(quest);

    internal static bool Finished(GameSession s,uint quest) =>
        !Paths.TryGetValue(quest,out var path) || path.All(map=>GameServer.StoryRoomCleared(s,map));

    internal static bool CanSettle(GameSession s) =>
        !Required(s.SirocoChainQuest) || (s.Selected != null &&
        CharStore.WisdomReady(s.Selected,s.SirocoChainQuest) && Finished(s,s.SirocoChainQuest));

    internal static bool CanMove(GameSession s,uint to)
    {
        if (!Paths.TryGetValue(s.SirocoChainQuest,out var path)) return true;
        int from = Array.IndexOf(path,s.MapId), next = Array.IndexOf(path,to);
        return !s.SettlementStarted && from >= 0 && next >= 0 && Math.Abs(next-from) == 1 &&
            GameServer.StoryRoomCleared(s,s.MapId);
    }
}
