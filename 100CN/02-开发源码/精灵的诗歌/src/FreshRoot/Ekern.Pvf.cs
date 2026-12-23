#nullable enable
using System;
using System.Collections.Generic;
using Entry = FreshRoot.EpicQuests.Entry;
using Layout = FreshRoot.SirocoQuestChain.Layout;

namespace FreshRoot;

// WDM 48, Legend/Ekern. Order follows each DGN grid; the first two
// mazes drop through the introduction to a layered room on the same tile.
internal static partial class Ekern
{
    internal const uint Temple = 5097, Trial = 5098, Daily = 2942, Checker = 53764;
    internal static bool Is(uint dungeon) => dungeon is Temple or Trial;
    internal static Entry? Find(uint dungeon) => Entries.GetValueOrDefault(dungeon);

    private static readonly Dictionary<uint, Entry> Entries = new()
    {
        [5097] = new(5097, 90, 2, 0, [10161610, 5],
            [
                new(0, 5097, 74199, 74195, 0,
                    [
                        new(74199, 4, 0, false),
                        new(74204, 4, 0, true),
                        new(74198, 3, 0, false),
                        new(74214, 3, 1, false),
                        new(74213, 2, 1, false),
                        new(74197, 2, 0, false),
                        new(74196, 1, 0, false),
                        new(74195, 0, 0, false)
                    ], 0),
                new(0, 5097, 74218, 74203, 0,
                    [
                        new(74218, 0, 0, false),
                        new(74205, 0, 0, true),
                        new(74200, 1, 0, false),
                        new(74215, 2, 0, false),
                        new(74201, 2, 1, false),
                        new(74202, 3, 1, false),
                        new(74203, 4, 1, false)
                    ], 1)
            ]),
        [5098] = new(5098, 90, 2, 0, [10161610, 5],
            [
                new(0, 5098, 300001, 300002, 0,
                    [
                        new(300001, 0, 2, false),
                        new(300003, 1, 2, false),
                        new(300006, 2, 2, false),
                        new(300005, 2, 1, false),
                        new(300004, 1, 1, false),
                        new(300002, 1, 0, false)
                    ], 0)
            ])
    };

    internal static bool CanMove(GameSession s, Layout route, SirocoQuestChain.Room target)
    {
        if (s.SettlementStarted || s.SpecialRunKind != 0 || route.Quest != 0 ||
            route.Dungeon != s.DungeonId || !Is(route.Dungeon)) return false;
        var here = SirocoQuestChain.CurrentRoom(route,s);
        if (here == null) return false;
        int from = Array.IndexOf(route.Rooms,here), to = Array.IndexOf(route.Rooms,target);
        if (from < 0 || to < 0) return false;
        // A normal return to the starting tile is addressed to the intro;
        // revisiting it must still cross the drop and preserve the kill list.
        bool backToIntro = route.Dungeon == Temple && from == 2 && to == 0;
        return (backToIntro || Math.Abs(from-to) == 1) &&
            (to < from || GameServer.StoryRoomCleared(s,here.Id));
    }
}

public static partial class Packets
{
    private static void LoadEkernRooms(Dictionary<uint, ExtendedRoom> rooms)
    {
        static ExtendedRoom Room(uint id, byte x, byte y, int start, int level,
            int boss, uint[] codes)
        {
            var actors = new long[codes.Length][];
            var enemies = new int[codes.Length];
            for (int i = 0; i < codes.Length; ++i)
            {
                enemies[i] = start + i;
                actors[i] = [enemies[i], codes[i], level, i == boss ? 3 : 0, 0, 255];
            }
            return new(id,x,y,actors,enemies);
        }
        rooms[74199] = Room(74199, 4, 0, 402, 90, -1, []);
        rooms[74204] = Room(74204, 4, 0, 402, 90, -1, [107001857, 107001827, 107001827, 107001857, 107001822, 107001822, 107001858, 107001857, 107001857, 107001858, 107001858]);
        rooms[74198] = Room(74198, 3, 0, 413, 90, -1, [107001823, 107001823, 107001823, 107001835, 107001833, 107001833, 107001833, 107001833, 107001835, 107001835, 107001835, 107001835, 107001862]);
        rooms[74214] = Room(74214, 3, 1, 426, 90, -1, [107001725, 107001725, 107001725, 107001725, 107001726, 107001726, 107001726, 107001726, 107001726, 107001726, 107001725, 107001725, 107001726, 107001726, 107001726, 107001726, 107001725, 107001725, 107001726, 107001726]);
        rooms[74213] = Room(74213, 2, 1, 446, 90, -1, [107001833, 107001833, 107001835, 107001833, 107001726, 107001726, 107001726, 107001726, 107001853, 107001835, 107001835, 107001726, 107001726]);
        rooms[74197] = Room(74197, 2, 0, 459, 90, -1, [107001833, 107001833, 107001833, 107001827, 107001827, 107001827, 107001827, 107001833, 107001833, 107001827, 107001833, 107001827]);
        rooms[74196] = Room(74196, 1, 0, 471, 90, -1, [107001827, 107001827, 107001827, 107001827, 107001827, 107001829, 107001829, 107001829, 107001829, 107001829, 107001726, 107001726, 107001726, 107001726, 107001833, 107001833, 107001833, 107001833, 107001861]);
        rooms[74195] = Room(74195, 0, 0, 490, 90, 0, [107001723]);
        rooms[74218] = Room(74218, 0, 0, 402, 90, -1, []);
        rooms[74205] = Room(74205, 0, 0, 402, 90, -1, [107001857, 107001827, 107001827, 107001857, 107001822, 107001822, 107001858, 107001857, 107001857, 107001858, 107001858]);
        rooms[74200] = Room(74200, 1, 0, 413, 90, -1, [107001847, 107001727, 107001847, 107001847, 107001847, 107001847, 107001847, 107001727, 107001847, 107001847, 107001727, 107001847, 107001847, 107001847, 107001847, 107001847, 107001727, 107001847, 107001847, 107001847, 107001847, 107001847, 107001847, 107001727, 107001847, 107001847, 107001727, 107001727, 107001847, 107001847, 107001847, 107001847, 107001722]);
        rooms[74215] = Room(74215, 2, 0, 446, 90, -1, [107001843, 107001843, 107001843, 107001843, 107001843, 107001841, 107001841, 107001841, 107001841, 107001841, 107001839, 107001839, 107001839, 107001839, 107001839]);
        rooms[74201] = Room(74201, 2, 1, 461, 90, -1, [107001831, 107001837, 107001837, 107001837, 107001843, 107001843, 107001843, 107001841, 107001841, 107001841, 107001839, 107001839, 107001839]);
        rooms[74202] = Room(74202, 3, 1, 474, 90, -1, [107001851, 107001837, 107001837, 107001837, 107001837, 107001837, 107001837, 107001837, 107001837, 107001837, 107001837, 107001845, 107001845, 107001845, 107001845, 107001845, 107001841, 107001841, 107001841, 107001841, 107001841, 107001837, 107001837, 107001837, 107001837, 107001837]);
        rooms[74203] = Room(74203, 4, 1, 500, 90, 0, [107001724]);
        rooms[300001] = Room(300001, 0, 2, 402, 90, -1, []);
        rooms[300003] = Room(300003, 1, 2, 402, 90, -1, [107001863]);
        rooms[300006] = Room(300006, 2, 2, 403, 90, -1, [107002528]);
        rooms[300005] = Room(300005, 2, 1, 404, 90, -1, [107002527]);
        rooms[300004] = Room(300004, 1, 1, 405, 90, -1, [107001864]);
        rooms[300002] = Room(300002, 1, 0, 406, 90, 0, [107001865, 70358, 70358, 70358]);
    }
}
