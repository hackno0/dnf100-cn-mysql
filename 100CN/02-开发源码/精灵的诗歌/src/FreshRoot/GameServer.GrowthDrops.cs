using System.Collections.Generic;
using System.Linq;

namespace FreshRoot;

public sealed partial class GameServer
{
    // Only the [difficulty dropitem list] of the four 0421_growth_booster dungeons.
    // Quantities and the single cumulative bonus roll per boss are provisional
    // offline settings. The client has no corresponding historical rate table.
    private static readonly Dictionary<uint, (long Item, int Quantity, (int Upper, long Item)[] Bonus)> GrowthLoot = new()
    {
        [400002101] = (10317419, 1, [(20, 490023251), (30, 490026030), (35, 490026029), (37, 490026028)]),
        [400002102] = (10319615, 3, [(20, 490023247), (25, 10319635), (27, 490023248)]),
        [400002103] = (10316031, 1, [(20, 10316032), (45, 490025851)]),
        [400002104] = (490021192, 1, [(20, 490021193), (45, 490025851)])
    };

    private List<DungeonGroundDrop> RollGrowthDrops(GameSession s, ushort actor)
    {
        var rows = new List<DungeonGroundDrop>(2);
        if (s.Selected == null || !CurrentPlayer(s) || !GrowthLoot.TryGetValue(s.DungeonId, out var loot)
            || !TryGetRoomMonsterFor(s, actor, out var code, out _, out _)) return rows;
        bool boss = (s.DungeonId, s.MapId, code) is
            (400002101, 400006461, 407004380) or
            (400002102, 400006458, 407004381) or
            (400002102, 400006455, 407004382) or
            (400002103, 400006452, 407004383) or
            (400002104, 400006449, 407004384);
        // Keep both the picked and unpicked rows as the receipt for this run.
        if (!boss || s.GroundDrops.Values.Any(d => d.Map == s.MapId && d.Item == loot.Item)) return rows;
        ushort scene = checked((ushort)(1000 + s.GroundDrops.Count));
        void Add(long item, int count)
        {
            uint key = (uint)(70000 + scene);
            while (s.GroundDrops.ContainsKey(key)) { scene = checked((ushort)(scene + 1)); ++key; }
            var row = new DungeonGroundDrop(key, scene++, item, count, s.MapId);
            s.GroundDrops.Add(key, row);
            rows.Add(row);
        }
        Add(loot.Item, loot.Quantity);
        int roll = System.Random.Shared.Next(100);
        foreach (var bonus in loot.Bonus)
        {
            if (roll >= bonus.Upper) continue;
            Add(bonus.Item, 1);
            break;
        }
        return rows;
    }
}
