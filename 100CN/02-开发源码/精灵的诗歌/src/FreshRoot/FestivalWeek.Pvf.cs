// 仅原始字段。周任务按 0914 版，优享礼遇按 chn_privilegeservice.etc 当前季。
namespace FreshRoot;

internal static partial class FestivalRules
{
    internal sealed record WeeklyMission(int Id,string Kind,int Goal,int Points,uint[] Ids);
    internal static readonly WeeklyMission[] WeeklyMissions =
    [
        new(1,"special dungeon reward",12,20,[100000002,100000176,100000177,100000178,100000179,100000180,100000181,100000522,100000523,100000524,100000525]),
        new(2,"dungeon clear",2,20,[8523,5416,5436,5422,100002670,400000389,100000007,100000213,100002669,100000386,100000381,100002668,100000521,100000526,100000527,100002663]),
        new(3,"raid clear",2,30,[2,3,6,7]),
        new(4,"proper dungeon clear",22,20,[]),
        new(5,"dungeon clear",10,30,[100000214,100000212,100000215,100000199,100000209,100000210,100000211]),
        new(6,"dungeon type clear",20,30,[]),
        new(7,"curse of bloody fruit clear",1,35,[9739,9740,9741,9742,9743,9744,9745,9746,9747,9748,9749,100000630,100000631,100000632,100000633,100000634,100000635,100000636,100000637,100000638,100000639]),
        new(8,"daily login",3,20,[]),
    ];
    internal static readonly Award[] WeeklyPoints = [new(20,490023457,1), new(40,490023456,1), new(60,490023458,1), new(80,490023455,1), new(100,490023459,1)];
    // chn_weeklymissionrenewal and its 210914 weeklymission ui, frames 11-13.
    internal const int WeeklyCharacterCap = 3;
    internal const int WeeklyPointCap = 100;
    internal static int WeeklyRewardType(uint dungeon) =>
        System.Array.IndexOf(WeeklyMissions[0].Ids, dungeon) >= 0 ? 1 :
        System.Array.IndexOf(WeeklyMissions[1].Ids, dungeon) >= 0 ? 2 : 0;
    internal static int ThursdayWeek(System.DateTimeOffset now) =>
        (System.DateOnly.FromDateTime(now.ToOffset(System.TimeSpan.FromHours(8)).DateTime.AddHours(-6)).DayNumber - 3) / 7;

    internal const int Season = 8;
    internal static readonly Award PrivilegeDay = new(8,490709062,1);
    internal static readonly Award[] PrivilegeRewards = [new(5,490708182,1), new(15,490708183,1), new(25,490708184,1)];
    internal const int PrivilegeBuff = 1298, TeleportCooldown = 5;
    internal sealed record WeeklyGuide(int Mission,int Dungeon,int[] Npc,string Text,int Image,
        int[] Channel,int MinFame,int MaxFame,int Quest,int DisabledText);
    internal static readonly WeeklyGuide[] Guides =
    [
        new(1,100000002,[],"chn_mission_renew_explain_00",22,[22],3348,7112,12121,-1),
        new(1,100000176,[],"chn_mission_renew_explain_01",7,[22],7113,7472,12143,-1),
        new(1,100000178,[],"chn_mission_renew_explain_02",9,[22],7473,9884,12185,-1),
        new(1,100000522,[],"chn_mission_renew_explain_03",25,[22],9885,-1,12392,-1),
        new(2,8523,[],"chn_mission_renew_explain_04",2,[22],5415,7472,6170,-1),
        new(2,123,[],"chn_mission_renew_explain_05",10,[54],5415,7472,6352,100011034),
        new(2,123,[],"chn_mission_renew_explain_06",12,[63],7473,-1,12167,100011035),
        new(2,123,[],"chn_mission_renew_explain_07",23,[72],7948,9884,12361,300002876),
        new(2,123,[],"chn_mission_renew_explain_08",25,[73],9885,-1,12392,400001330),
        new(3,123,[],"chn_mission_renew_explain_09",13,[50],7473,9884,8672,300001654),
        new(3,123,[],"chn_mission_renew_explain_10",14,[51],7473,9884,8935,300001655),
        new(3,123,[],"chn_mission_renew_explain_11",15,[67,68],9885,13283,12312,300001849),
        new(3,123,[],"chn_mission_renew_explain_12",26,[76,78],11604,-1,12422,400001331),
        new(5,100000214,[],"chn_mission_renew_explain_17",22,[22],9885,-1,12121,-1),
        new(5,100000212,[],"chn_mission_renew_explain_18",7,[22],9885,-1,12143,-1),
        new(5,100000199,[],"chn_mission_renew_explain_19",9,[22],9885,-1,12185,-1),
        new(6,123,[],"chn_mission_renew_explain_14",17,[56],7743,9884,8721,300001652),
        new(7,-1,[385,0,42],"chn_mission_renew_explain_15",11,[22],7743,9884,12408,-1),
    ];
}
