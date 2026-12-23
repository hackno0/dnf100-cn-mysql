using System.Collections.Generic;
using System.Linq;

namespace FreshRoot;

// CN100 [clear condition] [hunt boss] in multi-actor story endings.
// The monster code alone also matches two ordinary actors on map 310013.
// Keep the room placement and [boss] grade together with the original code.
internal sealed record StoryBoss(uint Dungeon,uint Map,ushort Actor,uint Code)
{
    private static readonly Dictionary<uint,StoryBoss> Targets = new()
    {
        [3158] = new(7159,311189,408,62245),
        [3437] = new(145,53600,449,1),
        [3438] = new(146,53655,462,1),
        [3439] = new(146,53617,447,1),
        [3440] = new(146,53625,450,1),
        [3441] = new(7162,311191,405,62245),
        [3770] = new(1006,310013,467,107003959),
        [3775] = new(236,310046,404,62824),
        [3777] = new(238,310063,453,107003959),
        [4861] = new(5114,312203,404,70216),
        [4862] = new(5114,312205,404,70216),
        [4863] = new(5114,312207,403,70216),
        [12108] = new(291100422,292106634,433,75099),
        [12110] = new(291100422,292106653,453,75099),
        [12111] = new(291100422,292106666,498,75099),
        [12308] = new(100000326,100001178,5108,109011607),
        [12320] = new(100000336,100001310,4904,109011607),
    };

    // All first-awakening variants at 53546 use hunt boss 1.
    // AIC 2005 starts scene 803 at half health. It removes APC slot 1,
    // then monster slot 1 (actor 416). Do not wait for a second APC death.
    private static readonly StoryBoss AwakeningEnd = new(SirocoQuestChain.FirstAwakening,53546,416,1);

    internal static bool Defeated(GameSession s,uint map)
    {
        if (s.ActiveDungeonRoute is not { Quest: > 0 } route || s.SirocoChainQuest != route.Quest) return false;
        var boss = route.Dungeon == SirocoQuestChain.FirstAwakening && route.Target == 53546
            ? AwakeningEnd : Targets.GetValueOrDefault(route.Quest);
        if (boss == null || boss.Dungeon != s.DungeonId || route.Dungeon != boss.Dungeon ||
            boss.Map != map || !SirocoQuestChain.IsEndRoom(route,map) ||
            !s.KilledByMap.TryGetValue(map,out var dead) || !dead.Contains(boss.Actor)) return false;
        return Packets.BaseRoomMonsters(map).Any(m => m.Item1 == boss.Actor &&
            m.Item2 == boss.Code && m.Item4 == 3);
    }

    // A die-cinematic can remove other enemies with IS REWARD 0.
    // Only classify their reports after the actual trigger in this room.
    private static bool AfterDefeat(GameSession s,ushort trigger,uint code) =>
        s.KilledByMap.TryGetValue(s.MapId,out var previous) && previous.Contains(trigger) &&
        Packets.BaseRoomMonsters(s.MapId).Any(m=>m.Item1==trigger && m.Item2==code);

    // Only placements whose final CMT destruction explicitly has IS REWARD 0.
    // They still take part in the scene, room clear and duplicate suppression.
    internal static bool NoReward(GameSession s,uint actor) =>
        s.ActiveDungeonRoute is { } route && route.Quest == s.SirocoChainQuest &&
        route.Dungeon == s.DungeonId && (route.Quest,s.DungeonId,s.MapId,actor) switch
        {
            // Nested GROUP INFO members and confirmed die-cinematic targets.
            // Skasa's opening uses the entire group. The last room keeps its parent.
            (3327,45,92171,402 or 407 or 408 or 409) => true,  // CMT 544
            (3327,45,92182,463 or 464 or 465) => AfterDefeat(s,462,75037),  // CMT 548
            (3351,52,76377,449) => AfterDefeat(s,446,75076),  // CMT 616
            (3603,94,53350,465) => AfterDefeat(s,464,66402),  // CMT 16409
            (5976,291100309,59697,410) => AfterDefeat(s,409,109000040),  // CMT 3067
            (6035,291100308,59662,465 or 466) => true,  // CMT 3023
            (6037,291100308,59684,484) => AfterDefeat(s,482,107012914),  // CMT 3026
            (6042,291100321,292104960,447) => AfterDefeat(s,446,66481),  // CMT 3076
            (7975,9618,655964,419) => AfterDefeat(s,418,109008630),  // CMT 4538
            (7984,10,655757,412) => AfterDefeat(s,411,109008736),  // CMT 4338
            (7998,291100319,292105271,404 or 405 or 406 or 407 or 408 or 409 or 410 or 411 or 412 or 413 or 414 or 415 or 416 or 417 or 418 or 419) => true,  // CMT 3004
            (12129,291100426,292106713,490) => AfterDefeat(s,480,109010957),  // CMT 4659
            (12367,100000498,100001828,402 or 403 or 404 or 405) => true,  // CMT 13626, 13627, 13628, 13983
            (12369,100000499,100001840,402 or 403 or 404) => true,  // CMT 13622, 13623, 13624, 13989
            (12397,100000626,100002485,440) => AfterDefeat(s,441,109012733),  // CMT 12928
            (12400,100000628,100002501,450 or 451 or 452 or 453) => true,  // CMT 12934
            (12400,100000628,100002501,447) => AfterDefeat(s,448,109012737),  // CMT 12935
            (12416,100002477,100003294,407) => AfterDefeat(s,402,109012970),  // CMT 12955
            (12420,100002481,100003308,411 or 412 or 413 or 422) => AfterDefeat(s,410,109012974),  // CMT 12968
            (12424,100002484,100003323,427) => AfterDefeat(s,422,109012976),  // CMT 12974
            (12427,100002487,100003339,438) => AfterDefeat(s,437,109012972),  // CMT 12992
            (12430,400001383,400004001,413 or 414 or 415 or 416 or 417 or 418 or 419 or 420 or 421) => true,  // CMT 15002
            // CN100: opening ACT -> CMT -> DESTROY with explicit IS REWARD 0.
            // Match the quest, dungeon, room and spawn. A later fight in a
            // different maze may award a kill on the very same monster code.
            (6925,93,35804,468) => true,  // CMT 2450
            (5962,291100308,59593,498 or 499) => true,  // CMT 3021
            (6035,291100308,59662,459 or 460 or 462 or 463 or 464) => true,  // CMT 3023
            (5976,291100309,59697,408) => true,  // CMT 3066
            (6014,291100317,59814,445 or 446 or 454) => true,  // CMT 3053
            (6875 or 6876 or 6877 or 6878 or 6879,7123,70580,405) => true,  // CMT 6821
            (3976,312,76928,457) => true,  // CMT 2841
            (3981,312,76969,474) => true,  // CMT 2842
            (3239,150,91386,441) => true,  // CMT 307
            (3776,1007,310054,453) => true,  // CMT 2610
            (3516,7163,311192,402) => true,  // CMT 2241
            (6334,5407,500133,408) => true,  // CMT 14005
            (6332,5406,500146,446 or 448) => true,  // CMT 14002
            (6342,5410,500175,407) => true,  // CMT 14019
            (6223,291100373,651004,419) => true,  // CMT 13402
            (6223,291100373,651006,435 or 436) => true,  // CMT 13403
            (6223,291100373,651008,437) => true,  // CMT 13404
            (6302,9609,655502,422) => true,  // CMT 4103
            (6305,9610,655508,420) => true,  // CMT 4110
            (7965,9613,655577,421) => true,  // CMT 4130
            (7946,191,655718,425) => true,  // CMT 4313
            (7948,314,655726,419) => true,  // CMT 4319
            (7949,314,655731,424) => true,  // CMT 4346
            (7972,9616,655744,414) => true,  // CMT 4345
            (6350,5434,655904,429) => true,  // CMT 13606
            (7976,141,655966,402 or 403) => true,  // CMT 4551
            (6399,103,100000002,416) => true,  // CMT 2256
            (6406,103,100000005,415) => true,  // CMT 2257
            (6407,103,100000008,415) => true,  // CMT 2258
            (6069,100000005,100000155,402) => true,  // CMT 13705
            (6070,100000005,100000156,402) => true,  // CMT 13706
            (6071,100000005,100000157,402) => true,  // CMT 13707
            (12109,291100422,100000445,465) => true,  // CMT 4622
            (12307,100000326,100001160,3803) => true,  // CMT 13420
            (12318,100000336,100001296,3500 or 3503) => true,  // CMT 13922
            (12319,100000336,100001297,3603) => true,  // CMT 13950
            (12320,100000336,100001306,4500 or 4501) => true,  // CMT 13928
            (12320,100000336,100001309,4802) => true,  // CMT 13929
            (12357,100000493,100001805,403 or 404 or 405) => true,  // CMT 13969
            (12367,100000498,100001825,404 or 409) => true,  // CMT 13982
            (12377,100000557,100002028,405 or 406 or 407 or 408 or 409) => true,  // CMT 13466
            (12398,100000627,100002493,437) => true,  // CMT 12932
            (12463,7123,100003208,405) => true,  // CMT 13761
            (12463,7123,100003209,406 or 407 or 408 or 411 or 412) => true,  // CMT 13762
            (12463,7123,100003210,413 or 414 or 415 or 418) => true,  // CMT 13763
            (12427,100002487,100003337,411) => true,  // CMT 12990
            (12428,100002488,100003344,412) => true,  // CMT 12996
            (12498,7123,100003483,405 or 406 or 407 or 408) => true,  // CMT 13775
            (7990,291100293,292105241,449) => true,  // CMT 3001
            (7995,291100309,292105256,425 or 426) => true,  // CMT 3002
            (7996,291100317,292105275,485 or 487 or 488) => true,  // CMT 3006
            (6385,291100335,292105282,402) => true,  // CMT 2913
            (5938,291100268,292105444,402) => true,  // CMT 3121
            (5974,291100268,292105466,427 or 428) => true,  // CMT 3012
            (12105,291100421,292106559,404 or 405 or 406 or 407 or 408 or 409 or 411 or 412 or 413 or 414) => true,  // CMT 4613
            (12105,291100421,292106569,487) => true,  // CMT 4615
            (12115,291100423,292106592,486) => true,  // CMT 4632
            (12119,291100425,292106614,463) => true,  // CMT 4646
            (12107,291100422,292106624,404) => true,  // CMT 4618
            (12110,291100422,292106644,462) => true,  // CMT 4623
            (12127,291100426,292106680,404 or 405 or 406) => true,  // CMT 4652
            (12137,291100428,292106766,472) => true,  // CMT 4674
            (12141,291100430,292106810,404) => true,  // CMT 4685
            // Only the scripted removal is rewardless. Do not count the trigger
            // itself, an earlier kill, or an actor in another room as that removal.
            (3237,150,91366,450) => AfterDefeat(s,446,59752),  // CMT 305
            (6334,5407,500135,423) =>
                AfterDefeat(s,424,109008708) &&
                AfterDefeat(s,425,109008708) &&
                AfterDefeat(s,426,109008708) &&
                AfterDefeat(s,428,109009932),  // CMT 14006
            (6339,5408,500154,421 or 422 or 423 or 424) => AfterDefeat(s,419,109008646),  // CMT 14012
            (6304,9609,655514,406) => AfterDefeat(s,405,109008549),  // CMT 4114
            (7929,152,655524,424) => AfterDefeat(s,425,1301),  // CMT 4122
            (7956,311,655662,428) =>
                AfterDefeat(s,429,63768) ||
                AfterDefeat(s,432,63768),  // CMT 4229
            (7974,9616,655749,422) =>
                AfterDefeat(s,417,1070) &&
                AfterDefeat(s,418,1071) &&
                AfterDefeat(s,419,1071) &&
                AfterDefeat(s,420,1070) &&
                AfterDefeat(s,421,1070),  // CMT 4334
            (7915,242,655921,402 or 403 or 404) => true,  // CMT 4513
            (7915,242,655923,406 or 407) => true,  // CMT 4515
            (7924,36,655951,403 or 404) => true,  // CMT 4529
            (12216,100000287,100000995,426) => AfterDefeat(s,423,109011589),  // CMT 13909
            (12304,100000326,100001137,2200) => AfterDefeat(s,2204,109011602),  // CMT 13411
            (12305,100000326,100001147,3005) => AfterDefeat(s,3000,109011603),  // CMT 13416
            (12306,100000326,100001157,3705) => AfterDefeat(s,3700,109011693),  // CMT 13419
            (12317,100000336,100001290,2903) => AfterDefeat(s,2900,109011605),  // CMT 13919
            (12463,7123,100003209,409 or 410) => true,  // CMT 13762
            (12463,7123,100003210,416 or 417) => true,  // CMT 13763
            (7998,291100319,292105271,420) => true,  // CMT 3004
            (7998,291100319,292105274,434 or 435) => AfterDefeat(s,438,20313),  // CMT 3005
            (12103,291100421,292106558,407 or 409) =>
                AfterDefeat(s,402,109010762) &&
                AfterDefeat(s,403,109010760) &&
                AfterDefeat(s,404,109010760) &&
                AfterDefeat(s,405,109010759) &&
                AfterDefeat(s,406,109010759) &&
                AfterDefeat(s,408,109010762) &&
                AfterDefeat(s,410,109010762),  // CMT 4612
            (12118,291100423,292106599,452) =>
                AfterDefeat(s,445,109010761) &&
                AfterDefeat(s,446,109010761) &&
                AfterDefeat(s,447,109010759) &&
                AfterDefeat(s,448,109010765) &&
                AfterDefeat(s,449,109010760) &&
                AfterDefeat(s,450,109010759) &&
                AfterDefeat(s,451,109010756),  // CMT 4640
            (12133,291100427,292106732,465) => true,  // CMT 4665
            (3438,146,53655,462) => true,                       // 906, monster index 1
            (12108,291100422,292106634,432 or 433 or 434) => true, // 4620, slots 0,1,2
            (12110,291100422,292106653,453) => true,           // 4624, slot 2
            (12111,291100422,292106666,496 or 498) => true,    // 4627, slots 0,2 only
            _ => false
        };
}
