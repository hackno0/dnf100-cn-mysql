#nullable enable
using System;
using System.Collections.Generic;
using System.Linq;
using Layout = FreshRoot.SirocoQuestChain.Layout;
using Room = FreshRoot.SirocoQuestChain.Room;

namespace FreshRoot;

// CN100 kor_shonan_holy.wdm, Dragon_Kurun_kor/*.dgn and the 14 native maps.
// The two adjacent story entries 9617/9618 retain their own quest gates.
internal static class KurunCN
{
    internal static bool Is(uint dungeon) => dungeon is 3200 or 3201 or 3202;

    private static readonly Dictionary<uint, Layout> Routes = new()
    {
        [3200] = new(0,3200,38115,38119,0,
            [new(38115,0,0,false),new(38116,1,0,false),new(38117,2,0,false),new(38118,3,0,false),new(38119,4,0,false)],0),
        [3201] = new(0,3201,38120,38124,0,
            [new(38120,0,1,false),new(38121,1,1,false),new(38122,1,0,false),new(38123,1,2,false),new(38124,2,2,false)],0),
        [3202] = new(0,3202,38125,38128,0,
            [new(38125,0,0,false),new(38126,1,0,false),new(38127,2,0,false),new(38128,3,0,false)],0),
    };

    internal static Layout? Find(uint dungeon) => Routes.GetValueOrDefault(dungeon);

    internal static bool CanMove(GameSession s, Layout route, Room target)
    {
        if (s.SettlementStarted || s.SettlementPublished || s.PlayerDead ||
            route != Find(s.DungeonId) || SirocoQuestChain.CurrentRoom(route,s) is not { } here)
            return false;
        // 3201 has an optional north chamber and a return to the fork.
        return Math.Abs(here.X-target.X)+Math.Abs(here.Y-target.Y)==1 &&
            GameServer.StoryRoomCleared(s,here.Id);
    }

    // 8557 specifies 10 crystals from this area, without a monster rule or
    // rate in CN100. Solo fallback: one ground pickup for an actual final
    // room clear while short. No entry grant, free hand-in or stockpiling.
    internal static bool Crystal(GameSession s, ushort actor)
    {
        if (!Is(s.DungeonId) || s.SpecialRunKind!=0 || s.SettlementStarted ||
            s.Selected is not { } row || s.ActiveDungeonRoute is not { } route ||
            route!=Find(s.DungeonId) || route.Boss!=s.MapId ||
            !s.AcceptedQuests.Contains(8557u) || !CharStore.GetAcceptedQuests(row).Contains(8557u) ||
            CharStore.GetCompletedQuests(row).Contains(8557u) ||
            !QuestCatalog.CharacterEligible(row,8557) || QuestCollectionDrops.Held(row,10094602)>=10 ||
            s.GroundDrops.Values.Any(d=>d.Item==10094602)) return false;

        var dead=s.KilledByMap.GetValueOrDefault(s.MapId);
        return Packets.BaseRoomMonsters(s.MapId).All(m=>
            m.Item1==actor || dead?.Contains(m.Item1)==true || Packets.IsExtendedFriend(s.MapId,m.Item1));
    }
}

public static partial class Packets
{
    private static void LoadKurunRooms(Dictionary<uint, ExtendedRoom> map)
    {
        map.Add(38115, new(38115,0,0,
            [[402,69027,87,0,0,255], [403,69028,87,0,0,255], [404,69035,87,0,0,255], [405,69028,87,0,0,255], [406,69027,87,0,0,255], [407,69035,87,0,0,255]],
            [402,403,404,405,406,407]));
        map.Add(38116, new(38116,1,0,
            [[408,69027,87,0,0,255], [409,69027,87,0,0,255], [410,69035,87,0,0,255], [411,69035,87,0,0,255], [412,69027,87,0,0,255], [413,69027,87,0,0,255], [414,69027,87,0,0,255]],
            [408,409,410,411,412,413,414]));
        map.Add(38117, new(38117,2,0,
            [[415,69027,87,0,0,255], [416,69027,87,0,0,255], [417,69028,87,0,0,255], [418,69028,87,0,0,255], [419,69027,87,0,0,255], [420,69035,87,0,0,255], [421,69035,87,0,0,255], [422,69035,87,0,0,255]],
            [415,416,417,418,419,420,421,422]));
        map.Add(38118, new(38118,3,0,
            [[423,69027,87,0,0,255], [424,69027,87,0,0,255], [425,69028,87,0,0,255], [426,69027,87,0,0,255], [427,69028,87,0,0,255], [428,69035,87,0,0,255], [429,69035,87,0,0,255]],
            [423,424,425,426,427,428,429]));
        map.Add(38119, new(38119,4,0,
            [[430,69037,87,3,0,255]],
            [430]));
        map.Add(38120, new(38120,0,1,
            [[431,69029,87,0,0,255], [432,69030,87,0,0,255], [433,69029,87,0,0,255], [434,69030,87,0,0,255], [435,69027,87,0,0,255], [436,69027,87,0,0,255]],
            [431,432,433,434,435,436]));
        map.Add(38121, new(38121,1,1,
            [[437,69036,87,0,0,255], [438,69036,87,0,0,255], [439,69027,87,0,0,255], [440,69027,87,0,0,255], [441,69029,87,0,0,255]],
            [439,440,441],Teams:new(){[437]=0,[438]=0,[439]=100,[440]=100,[441]=100}));
        map.Add(38122, new(38122,1,0,
            [[442,69034,87,0,0,255], [443,69027,87,0,0,255], [444,69036,87,0,0,255], [445,69030,87,0,0,255], [446,69032,87,0,0,255], [447,69036,87,0,0,255], [448,69027,87,0,0,255], [449,69027,87,0,0,255], [450,69030,87,0,0,255], [451,69029,87,0,0,255], [452,69029,87,0,0,255]],
            [443,445,448,449,450,451,452],Teams:new(){[442]=0,[443]=100,[444]=0,[445]=100,[446]=0,[447]=0,[448]=100,[449]=100,[450]=100,[451]=100,[452]=100}));
        map.Add(38123, new(38123,1,2,
            [[453,69029,87,0,0,255], [454,69027,87,0,0,255], [455,69027,87,0,0,255], [456,69030,87,0,0,255], [457,69027,87,0,0,255], [458,69027,87,0,0,255], [459,69029,87,0,0,255]],
            [453,454,455,456,457,458,459]));
        map.Add(38124, new(38124,2,2,
            [[460,69033,87,3,0,255], [461,69027,87,0,0,255], [462,69027,87,0,0,255], [463,69027,87,0,0,255], [464,69027,87,0,0,255]],
            [460,461,462,463,464]));
        map.Add(38125, new(38125,0,0,
            [[465,69027,87,0,0,255], [466,69027,87,0,0,255], [467,69027,87,0,0,255], [468,69762,87,0,0,255], [469,69762,87,0,0,255]],
            [465,466,467,468,469]));
        map.Add(38126, new(38126,1,0,
            [[470,69762,87,0,0,255], [471,69027,87,0,0,255], [472,69027,87,0,0,255], [473,69029,87,0,0,255], [474,69029,87,0,0,255], [475,69585,87,0,0,255]],
            [470,471,472,473,474,475]));
        map.Add(38127, new(38127,2,0,
            [[476,69762,87,0,0,255], [477,69027,87,0,0,255], [478,69027,87,0,0,255], [479,69585,87,0,0,255], [480,69585,87,0,0,255], [481,69760,87,0,0,255], [482,59823,87,0,0,255]],
            [476,477,478,479,480,481,482]));
        map.Add(38128, new(38128,3,0,
            [[483,69761,87,3,0,255]],
            [483]));
    }
}
