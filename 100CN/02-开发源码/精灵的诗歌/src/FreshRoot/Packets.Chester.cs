using System;
using System.Linq;

namespace FreshRoot;

public static partial class Packets
{
    // These dungeons require their PVF rooms, never the generic empty-room fallback.
    private static void ValidateChesterRooms()
    {
        for (uint dungeon = 100000176; dungeon <= 100000181; dungeon++)
        {
            var rooms = DungeonRooms(dungeon);
            if (rooms.Length == 0 || rooms.Any(id => !StartMapRooms.ContainsKey(id)))
                throw new InvalidOperationException($"Chester dungeon {dungeon}: missing room data.");
            var coordinates = rooms.Select(id => (StartMapRooms[id].X, StartMapRooms[id].Y));
            if (coordinates.Distinct().Count() != rooms.Length)
                throw new InvalidOperationException($"Chester dungeon {dungeon}: duplicate room coordinates.");
            if (!TryGetBossRoomCoords(dungeon, out _, out _))
                throw new InvalidOperationException($"Chester dungeon {dungeon}: missing boss room.");
        }
    }
}
