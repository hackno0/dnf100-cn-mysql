using System;
using System.Linq;
using System.Text.Json;

namespace FreshRoot;

// Sirocco conquest mode (希洛克征战模式) data.
// Evidence:
//   S100: SirocoChallengeLocation.cs (etc/dungeonetc/sirocochallenge.etc),
//     ChannelCatalog.cs:500 ("siroco_challenge", "[sirocochallenge]", 73),
//     SceneService.cs:727-743 (type 73 -> waiting room; leaving -> returning
//     point), ChannelAdmissionCatalog.cs:129 (type 73 checks only
//     Level >= MinimumLevel), DungeonAdmissionService.cs:32-37.
//   Live channel_info_s100.etc: group 110 type 73 [sirocochallenge],
//     "希洛克征战模式", Lv.100~100, dungeons 100000531-539.
//   sirocochallenge.etc (PVF-extracted, authoritative):
//     [limit daily enter count] 1, [limit weekly enter count] 2,
//     [need fatigue] 30, [limit level] 100, [limit anti evil] 13284,
//     [waiting area] 40 8 78 225, [returning area] 40 3 925 158,
//     [normal area] 40 7 78 225,
//     [account character limit] 3, [indicator object index] 109073149,
//     [ignore reward dungeon] 100000539.
//   9 DGN, 30 MAP, 21 MOB from the CN100 challenge maps. MAP supplies
//   each placement in order, including ordinary mobs and the six field elites.
//   The weekly three-character limit is handled by the local account store.
//   The anti-evil field is not a fame threshold.
public static class SiroccoChallengeDungeons
{
    public const byte Kind = 10;
    public const uint SequentialGateId = 194u;
    public const int MinLevel = 100;
    public const int FatigueCost = 30;
    public const int DailyEntryCap = 1;
    public const int WeeklyEntryCap = 2;
    public const int CoinLimit = 2;
    public const int DungeonTimeLimitSeconds = 300; // 5 min per dungeon (guides)
    public const uint WaitingTown = 40;
    public const uint WaitingArea = 8;
    public const int WaitingX = 78;
    public const int WaitingY = 225;
    public const uint ReturnTown = 40;
    public const uint ReturnArea = 3;
    public const int ReturnX = 925;
    public const int ReturnY = 158;

    // 100000531-539, in clear order (sirocochallenge.etc dungeon order).
    public static readonly uint[] ChallengeOrder =
        { 100000531u, 100000532u, 100000533u, 100000534u, 100000535u, 100000536u, 100000537u, 100000538u, 100000539u };

    public static bool IsChallengeDungeon(uint id) => id is >= 100000531u and <= 100000539u;

    public static readonly Lazy<SpecialDungeons.Layout[]> Layouts = new(() =>
    {
        using var f = typeof(SiroccoChallengeDungeons).Assembly.GetManifestResourceStream("FreshRoot.sirocco-challenge-layouts.json")!;
        return JsonSerializer.Deserialize<SpecialDungeons.Layout[]>(f)!;
    });

    public static SpecialDungeons.Layout Find(uint id) => Layouts.Value.FirstOrDefault(l => l.Id == id);

    internal static void LoadRooms()
    {
        using var f = typeof(SiroccoChallengeDungeons).Assembly.GetManifestResourceStream("FreshRoot.sirocco-challenge-rooms.json")!;
        foreach (var r in JsonSerializer.Deserialize<SpecialRoom[]>(f)!)
            Packets.RegisterStartMapRoom(r.Id, r.X, r.Y, r.Monsters);
    }

    internal sealed record SpecialRoom(uint Id, byte X, byte Y, long[][] Monsters);
}

public static partial class Packets
{
    internal static void RegisterStartMapRoom(uint id, byte x, byte y, long[][] monsters)
    {
        StartMapRooms[id] = (x, y, monsters.Select(m => ((ushort)m[0], (uint)m[1], (byte)m[2], (byte)m[3], (byte)m[4], (byte)m[5])).ToArray());
    }
}
