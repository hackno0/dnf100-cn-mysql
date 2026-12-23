using System.Collections.Generic;
using System.Security.Cryptography;

namespace FreshRoot;

internal static class AdventureSmartDrop
{
    // smartdroptable.etc: PLACE_OF_GENT has its own IDs. LAND_OF_MEMORY
    // and MINE_OF_ABYSS share the other table. [drop item] is unrestricted.
    private static readonly int[] GentCommon =
    [
        100301120, 100312830, 100322709, 100345236, 100353397, 100390324
    ];
    private static readonly int[] Common =
    [
        100301122, 100312832, 100322711, 100345238, 100353399, 100390326,
        400310334, 400300335, 400320338
    ];

    // Match [smart drop item] by the equipment.lst family, material and slot.
    // Each armor slot has one Gent item and two Memory/Abyss items.
    private readonly record struct Gear(int Gent, int Memory, int Alternative = 0);
    private static readonly Gear[] Cloth =
    [
        new(100050885, 100050887, 100050888), new(100100786, 100100788, 100100789),
        new(100150756, 100150758, 100150759), new(100200730, 100200732, 100200733),
        new(100250748, 100250750, 100250751)
    ];
    private static readonly Gear[] Leather =
    [
        new(100060746, 100060748, 100060749), new(100110733, 100110735, 100110736),
        new(100160673, 100160675, 100160676), new(100210697, 100210699, 100210700),
        new(100260713, 100260715, 100260716)
    ];
    private static readonly Gear[] Light =
    [
        new(100070687, 100070689, 100070690), new(100120679, 100120681, 100120682),
        new(100170654, 100170656, 100170657), new(100220654, 100220656, 100220657),
        new(100270651, 100270653, 100270654)
    ];
    private static readonly Gear[] Heavy =
    [
        new(100080710, 100080712, 100080713), new(100130691, 100130693, 100130694),
        new(100180659, 100180661, 100180662), new(100230662, 100230664, 100230665),
        new(100280654, 100280656, 100280657)
    ];
    private static readonly Gear[] Plate =
    [
        new(100090512, 100090514, 100090515), new(100140507, 100140509, 100140510),
        new(100190478, 100190480, 100190481), new(100240485, 100240487, 100240488),
        new(100290498, 100290500, 100290501)
    ];

    private static readonly Gear ShortSword = new(101000856, 101000858);
    private static readonly Gear Blade = new(101011021, 101011023);
    private static readonly Gear Blunt = new(101020802, 101020804);
    private static readonly Gear HeavySword = new(101030886, 101030888);
    private static readonly Gear LightSword = new(101040583, 101040585);
    private static readonly Gear Knuckle = new(102000622, 102000624);
    private static readonly Gear Gauntlet = new(102010677, 102010679);
    private static readonly Gear Claw = new(102020579, 102020581);
    private static readonly Gear BoxingGlove = new(102030571, 102030573);
    private static readonly Gear Revolver = new(104000652, 104000654);
    private static readonly Gear Automatic = new(104010635, 104010637);
    private static readonly Gear Musket = new(104020622, 104020624);
    private static readonly Gear HandCannon = new(104030635, 104030637);
    private static readonly Gear BowGun = new(104040646, 104040648);
    private static readonly Gear Spear = new(106000602, 106000604);
    private static readonly Gear Pole = new(106010627, 106010629);
    private static readonly Gear Rod = new(106020671, 106020673);
    private static readonly Gear Staff = new(106030703, 106030705);
    private static readonly Gear Broom = new(106040575, 106040577);
    private static readonly Gear Cross = new(108000595, 108000597);
    private static readonly Gear Rosary = new(108010584, 108010586);
    private static readonly Gear Totem = new(108020494, 108020496);
    private static readonly Gear Scythe = new(108030608, 108030610);
    private static readonly Gear BattleAxe = new(108040558, 108040560);
    private static readonly Gear Dagger = new(109000561, 109000563);
    private static readonly Gear TwinSword = new(109010513, 109010515);
    private static readonly Gear Wand = new(109030488, 109030490);
    private static readonly Gear Chakra = new(109040369, 109040371);
    private static readonly Gear Pike = new(114000300, 114000302);
    private static readonly Gear Halberd = new(114010281, 114010283);
    private static readonly Gear BeamSpear = new(114020183, 114020185);
    private static readonly Gear Javelin = new(114030183, 114030185);
    private static readonly Gear LongBlade = new(116000202, 116000204);
    private static readonly Gear ShortBlade = new(116010176, 116010178);
    private static readonly Gear MetalSword = new(116020178, 116020180);
    private static readonly Gear CoreSword = new(116030216, 116030218);

    // Match smartdropjob.etc by branch name. Script order differs from the
    // character's grow_type for Dark Templar (2) and Demon Slayer (3).
    private static readonly Dictionary<(int Job, int Branch), Gear[]> Personal = new()
    {
        [(0, 1)] = [LightSword, .. Light],
        [(0, 2)] = [Blade, .. Cloth],
        [(0, 3)] = [HeavySword, .. Heavy],
        [(0, 4)] = [ShortSword, .. Plate],
        [(0, 5)] = [Blade, .. Leather],

        [(1, 1)] = [Knuckle, .. Cloth],
        [(1, 2)] = [BoxingGlove, .. Light],
        [(1, 3)] = [Claw, .. Heavy],
        [(1, 4)] = [Gauntlet, .. Light],

        [(2, 1)] = [Revolver, .. Leather],
        [(2, 2)] = [HandCannon, .. Heavy],
        [(2, 3)] = [Automatic, .. Cloth],
        [(2, 4)] = [Musket, .. Leather],
        [(2, 5)] = [Automatic, .. Light],

        [(3, 1)] = [Staff, .. Cloth],
        [(3, 2)] = [Rod, .. Cloth],
        [(3, 3)] = [Spear, .. Leather],
        [(3, 4)] = [Broom, .. Leather],
        [(3, 5)] = [Broom, .. Plate],

        [(4, 1)] = [Cross, .. Plate],
        [(4, 2)] = [Totem, .. Light],
        [(4, 3)] = [Rosary, BattleAxe, .. Cloth, .. Plate],
        [(4, 4)] = [Scythe, .. Heavy],

        [(5, 1)] = [Revolver, .. Leather],
        [(5, 2)] = [HandCannon, .. Heavy],
        [(5, 3)] = [Automatic, .. Cloth],
        [(5, 4)] = [BowGun, .. Leather],

        [(6, 1)] = [Dagger, TwinSword, .. Leather],
        [(6, 2)] = [Wand, .. Light],
        [(6, 3)] = [Chakra, .. Cloth],
        [(6, 4)] = [Dagger, .. Leather],

        [(7, 1)] = [Knuckle, .. Cloth],
        [(7, 2)] = [BoxingGlove, .. Light],
        [(7, 3)] = [Claw, .. Heavy],
        [(7, 4)] = [Gauntlet, .. Light],

        [(8, 1)] = [Staff, .. Cloth],
        [(8, 2)] = [Rod, .. Leather],
        [(8, 3)] = [Spear, .. Leather],
        [(8, 4)] = [Pole, .. Leather],
        [(8, 5)] = [Broom, .. Cloth],

        // [NONE] in smartdropjob.etc. CharStore normalizes both to branch 0.
        [(9, 0)] = [ShortSword, HeavySword, .. Cloth, .. Light],
        [(10, 0)] = [Broom, .. Plate],

        [(11, 1)] = [HeavySword, .. Light],
        [(11, 2)] = [ShortSword, .. Plate],
        [(11, 3)] = [HeavySword, .. Heavy],
        [(11, 4)] = [LightSword, .. Leather],
        [(11, 5)] = [Blade, .. Leather],

        [(12, 1)] = [HeavySword, .. Plate],
        [(12, 2)] = [ShortSword, .. Heavy],
        [(12, 3)] = [Blunt, .. Plate],
        [(12, 4)] = [Blade, .. Light],

        [(13, 1)] = [Halberd, .. Heavy],
        [(13, 2)] = [Pike, .. Light],
        [(13, 3)] = [BeamSpear, .. Heavy],
        [(13, 4)] = [Javelin, .. Leather],

        [(14, 1)] = [Cross, .. Plate],
        [(14, 2)] = [BattleAxe, .. Heavy],
        [(14, 3)] = [Rosary, .. Cloth],
        [(14, 4)] = [Scythe, .. Heavy],

        [(15, 1)] = [LongBlade, .. Light],
        [(15, 2)] = [ShortBlade, .. Leather],
        [(15, 3)] = [MetalSword, .. Heavy],
        [(15, 4)] = [CoreSword, .. Cloth]
    };

    internal static int Pick(CharRow row, bool gent = false)
    {
        // The special reward roll already selected a smart drop. The table
        // gives no per-item weights, so each eligible ID gets one ticket.
        var items = new List<int>(gent ? GentCommon : Common);
        if (row is not null && Personal.TryGetValue((row.Job, CharStore.GetGrowType(row) & 15), out var matches))
        {
            foreach (var gear in matches)
            {
                items.Add(gent ? gear.Gent : gear.Memory);
                if (!gent && gear.Alternative != 0) items.Add(gear.Alternative);
            }
        }
        return items[RandomNumberGenerator.GetInt32(items.Count)];
    }
}
