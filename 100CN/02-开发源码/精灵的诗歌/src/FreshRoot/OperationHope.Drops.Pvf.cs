#nullable enable
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json.Nodes;

namespace FreshRoot;

internal static partial class OperationHope
{
    // The three [list] blocks of independent_drop.etc (1770..1772) are
    // identical. 1116 distinct entries, each weight 100000. The newer job
    // branches are present in the personal lists and the dictionary only.
    private static readonly Lazy<uint[]> OrdinaryBossPool = new(BuildOrdinaryBossPool);
    private static uint[] BuildOrdinaryBossPool() =>
        GearByJob.Where(p => p.Key != (2,5) && p.Key != (11,5))
            .SelectMany(p => p.Value).Distinct().Order().ToArray();

    // This run already verifies the admission token. C39 rejects repeated
    // actors. Only an actor from the original paid route may create a drop.
    internal static void AppendHopeLoot(GameSession s,ushort actor,uint monster,byte type,
        List<(long Item,long Count)> result, Random rng)
    {
        if (s.DungeonId != CharStore.HopeDungeon || s.Hope is not { } run || !run.Active(s) ||
            s.Selected is not { } row || s.SettlementStarted || s.SpecialRunKind != 0 ||
            !Cells.TryGetValue(s.MapId,out var room) || actor < 402 ||
            actor - 402 >= room.Monsters.Length ||
            (s.KilledByMap.TryGetValue(s.MapId,out var dead) && dead.Contains(actor))) return;
        int code = room.Monsters[actor - 402];
        if (Math.Abs(code) != monster || (code < 0 ? 3 : 0) != type) return;
        if (code < 0 && Ends.Contains(s.MapId) && monster is 107005223 or 107002892 or 107002807)
            result.Add((Draw(row,rng),1));

        // independent_drop_card.etc rows 513..519. All five columns
        // agree. Ordinary quest items and weekly mission items are separate.
        void Card(uint item,int chance)
        {
            if (rng.Next(1_000_000) < chance) result.Add((item,1));
        }
        switch (monster)
        {
            case 107002807: Card(10307423,133); Card(10307426,133); Card(10307427,133); break;
            case 107005223: Card(10307429,400); break;
            case 107002892: Card(10307431,200); Card(10307433,200); break;
            case 107001276: Card(10307435,400); break;
        }
    }

    // itemdropinfo_clearreward.etc, type 76, 8523 slot 0, 3000+4000+3000.
    // 10307438 x10 is separately listed for privilege service, not here.
    internal const uint BrightFragment = 10307917;
    internal static uint FragmentCount(Random rng) => rng.Next(10000) switch
    {
        < 3000 => 130u,
        < 7000 => 140u,
        _ => 200u
    };

    internal static bool IsFragmentReward(long item,long count) =>
        item == BrightFragment && count is 130 or 140 or 200;

    internal static Dictionary<int,(uint Item,uint Count)[]> FragmentDisplay(SettlementCardRound round) =>
        round.HopeCounts.ToDictionary(p => p.Key,
            p => new (uint Item,uint Count)[] { (BrightFragment,p.Value) });

    internal static JsonObject FragmentMail(uint count) =>
        new() { ["hope_fragments"] = count };

    internal static bool ReadFragmentMail(JsonNode? value,out uint item,out uint count)
    {
        item = BrightFragment;
        count = 0;
        return value is JsonObject p && p["hope_fragments"] is JsonValue c &&
            c.TryGetValue(out count) && IsFragmentReward(item,count);
    }
}
