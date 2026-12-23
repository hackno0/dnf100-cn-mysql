#nullable enable
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;

namespace FreshRoot;

internal static partial class ElfForest
{
    internal sealed record Room(uint Map, byte X, byte Y, byte Doors, uint WarpTo, uint Monster, bool Goal)
    {
        public bool LeadsTo(Room next)
        {
            if (WarpTo != 0 && WarpTo == next.Map) return true;
            return (next.X - X, next.Y - Y) switch
            {
                ( 1, 0) => (Doors & 1) != 0 && (next.Doors & 4) != 0,
                (-1, 0) => (Doors & 4) != 0 && (next.Doors & 1) != 0,
                ( 0,-1) => (Doors & 2) != 0 && (next.Doors & 8) != 0,
                ( 0, 1) => (Doors & 8) != 0 && (next.Doors & 2) != 0,
                _ => false
            };
        }
    }

    internal sealed record Stage(int Index, uint Dungeon, int Previous, int Seconds, byte Level,
        uint FirstBox, uint RepeatBox, uint Start, uint Finish, Room[] Rooms)
    {
        internal int StartRoom => Array.FindIndex(Rooms,r => r.Map == Start);
        internal int Destination(int room,byte x,byte y)
        {
            if (room<0 || room>=Rooms.Length) return -1;
            int next=Array.FindIndex(Rooms,r=>r.X==x && r.Y==y);
            return next>=0 && Rooms[room].LeadsTo(Rooms[next]) ? next : -1;
        }

        internal bool Unlocked(uint mask) => Previous < 0 || (mask & (1u << Previous)) != 0;
        internal void ApplyInfo(byte[] info)
        {
            var end = Rooms.Single(r => r.Map == Finish && r.Goal);
            info[7] = 0;
            info[8] = end.X;
            info[9] = end.Y;
        }
    }

    internal sealed record Run(string Account, int Character, Stage Stage, long Revision)
    {
        internal readonly Guid Id = Guid.NewGuid();
        // 只在首次读图完成启动。重发加载、来回走门和传送都不重置。
        internal readonly Stopwatch Clock = new();
        private bool FirstRoomLoaded;
        internal bool UserStatePublished;
        internal bool TryStartFirstLoad(GameSession s)
        {
            if (FirstRoomLoaded || Clock.IsRunning || s.Phase != "DungeonSelect" ||
                s.Room != Stage.StartRoom || !Matches(s)) return false;
            FirstRoomLoaded=true;
            Clock.Start();
            return true;
        }
        internal readonly HashSet<int> Taken = new();
        internal long NextThrow;
        internal uint ThrownAt;
        internal bool Won;
        internal bool Paid;
        internal bool Timely => Clock.IsRunning && Clock.Elapsed < TimeSpan.FromSeconds(Stage.Seconds);
        internal bool Matches(GameSession s) => Account == s.Account && s.Selected?.Id == Character &&
            Stage.Dungeon == s.DungeonId && s.Room >= 0 && s.Room < Stage.Rooms.Length &&
            s.MapId == Stage.Rooms[s.Room].Map && s.PartyId == 0 && s.SpecialRunKind == 0;
    }

    private static readonly Dictionary<uint,Stage> Table = Build().ToDictionary(r=>r.Dungeon);
    internal static IEnumerable<Stage> Stages => Table.Values;
    internal static Stage? Find(uint dungeon) => Table.GetValueOrDefault(dungeon);
    internal static ushort Actor(int index) => checked((ushort)(402 + index));
}

public static partial class Packets
{
    internal static byte[] ForestTimerStart(ElfForest.Stage stage)
    {
        var data=new byte[8];
        System.Buffers.Binary.BinaryPrimitives.WriteInt32LittleEndian(data,stage.Seconds);
        // This read is ignored by the native forest (type 125) handler.
        // Neutral compatibility placeholder, not a claim about the official value.
        const int unusedByForest125=0;
        System.Buffers.Binary.BinaryPrimitives.WriteInt32LittleEndian(data.AsSpan(4),unusedByForest125);
        return data;
    }

    private static void LoadElfForestRooms()
    {
        foreach (var stage in ElfForest.Stages)
        for (int i = 0; i < stage.Rooms.Length; i++)
        {
            var r = stage.Rooms[i];
            // 其余房间的陷阱和障碍由原版 .map 放置。空房绝不补普通怪。
            (ushort,uint,byte,byte,byte,byte)[] actors = r.Monster == 0 ? [] :
                [(ElfForest.Actor(i), r.Monster, stage.Level, (byte)(r.Goal ? 3 : 0), 0, 255)];
            // The forest contributes only its own maps.
            StartMapRooms.TryAdd(r.Map, (r.X,r.Y,actors));
        }
    }
}
