using System.Collections.Concurrent;
using System.Reflection;
using System.Runtime.ExceptionServices;
using FreshRoot;

internal static class GuildSceneAuditCases
{
    internal static void Run(AppConfig cfg, CharStore store, FileLog log, string output, GameServer game,
        ConcurrentDictionary<int, GameSession> online, Action<string, Action> test, Action<bool, string> check,
        Func<GameSession, ushort, byte[], Task> dispatch,
        Func<GameSession, List<(byte Class, ushort Op, byte[] Body)>> frames)
    {
        var owned = new List<GameSession>(); string suffix = Guid.NewGuid().ToString("N")[..7];
        GameSession Role(int n)
        {
            string account = "guildscene" + n + suffix; store.CreateAccount(account, "synthetic-owned-guild-scenes");
            var row = store.CreateCharacter(account, "厅" + n + suffix, 0, 0, 0)!;
            row = store.SetLevel(account, row.Id, 100)!; row = store.SetGold(account, row.Id, 500000)!;
            var s = new GameSession { Authed = true, Account = account, Selected = row, Stream = new MemoryStream(),
                Phase = "Town", Town = 40, Area = 0, X = 500, Y = 200, GamePort = 10019, BackpackInitSent = true };
            online.TryAdd(row.Id, s); owned.Add(s); return s;
        }
        var a = Role(0); var b = Role(1); var other = Role(2); var guest = Role(3);
        var serialized = typeof(GameServer).GetMethod("DispatchAsync", BindingFlags.NonPublic | BindingFlags.Instance)!;
        var presence = typeof(GameServer).GetMethod("SyncTownPresenceAsync", BindingFlags.NonPublic | BindingFlags.Instance)!;
        byte group = ((byte[])typeof(GameServer).GetMethod("ChannelOp1For", BindingFlags.NonPublic | BindingFlags.Instance)!.Invoke(game, [a])!)[7];
        void Call(MethodInfo method, object?[] args)
        {
            try { ((Task)method.Invoke(game, args)!).GetAwaiter().GetResult(); }
            catch (TargetInvocationException e) when (e.InnerException != null) { ExceptionDispatchInfo.Capture(e.InnerException).Throw(); }
        }
        void Send(GameSession s, ushort op, byte[] body) => Call(serialized, [s.Stream, s, "synthetic-guild-scene", op, body]);
        void Clear()
        {
            foreach (var s in owned) { ((MemoryStream)s.Stream!).SetLength(0); s.LastChatTick = 0; }
        }
        byte[] Text(string value, int prefix = -1, string? second = null)
        {
            using var memory = new MemoryStream(); using var writer = new BinaryWriter(memory);
            if (prefix >= 0) writer.Write((byte)prefix); NativeSocialText.Write(writer, value, 240);
            if (second != null) NativeSocialText.Write(writer, second, 240); return memory.ToArray();
        }
        void Create(GameSession s, string name)
        {
            Send(s, 156, Text(name)); Send(s, 733, Text(name, 0)); Send(s, 68, BitConverter.GetBytes(1));
            check(store.GuildFor(s.Selected, DateTimeOffset.UtcNow)?.Group.Name == name, "the scene fixture actually creates its own persisted guild through the original native dialog");
        }
        byte[] Chat(byte mode, string text)
        {
            using var memory = new MemoryStream(); using var writer = new BinaryWriter(memory);
            writer.Write(mode); writer.Write(new byte[6]); NativeSocialText.Write(writer, text, 255); return memory.ToArray();
        }
        void Area(GameSession s, uint town, byte area) => Send(s, 36,
            [..BitConverter.GetBytes(town), area, ..BitConverter.GetBytes((ushort)500), ..BitConverter.GetBytes((ushort)200), 5]);
        static byte[] Invite(GameSession to) => [..BitConverter.GetBytes((ushort)to.Selected!.Id), 0, ..BitConverter.GetBytes(12u), 0, 0, 0, 0, 0, 0];
        static byte[] Trade(GameSession to) => [..BitConverter.GetBytes((ushort)to.Selected!.Id), 1, ..BitConverter.GetBytes(0u), ..BitConverter.GetBytes(0u)];
        bool Ack(GameSession s, ushort op) => frames(s).Last(f => f.Class == 1 && f.Op == op).Body[0] == 1;
        void PeerSet(GameSession viewer, params GameSession[] expected)
        {
            var ids = expected.Select(p => p.Selected!.Id).ToHashSet();
            check(viewer.KnownTownActors.Keys.ToHashSet().SetEquals(ids), "the native town actor cache contains exactly this guild room's actual current peers");
        }
        try
        {
            Create(a, "厅甲" + suffix); Create(other, "厅乙" + suffix);
            Send(b, 348, Text("厅甲" + suffix, second: "合成同会成员"));
            Send(a, 350, [..BitConverter.GetBytes(b.Selected!.Id), group]);
            check(store.GuildFor(b.Selected, DateTimeOffset.UtcNow)?.Group.Id == store.GuildFor(a.Selected, DateTimeOffset.UtcNow)?.Group.Id,
                "the real sibling scene participant joins the first guild through its original application and approval");
            test("native guild-hall entry publishes only the same actual guild's actors and ordinary speech", () => {
                foreach (var s in owned) Area(s, 8, 0); Clear(); Call(presence, [a, (ushort)36, Array.Empty<byte>(), false]);
                PeerSet(a, b); PeerSet(b, a); PeerSet(other); PeerSet(guest);
                check(!frames(other).Any(f => f.Op == 2) && !frames(guest).Any(f => f.Op == 2),
                    "another actual guild and an unaffiliated character receive no foreign hall actor profiles");
                Clear(); Send(a, 17, Chat(3, "原生公会大厅普通聊天"));
                check(frames(a).Any(f => f.Op == 12) && frames(b).Any(f => f.Op == 12) &&
                    !frames(other).Any(f => f.Op == 12) && !frames(guest).Any(f => f.Op == 12),
                    "native ordinary speech remains within the actual owning guild hall");
                Clear(); Send(a, 35, [..BitConverter.GetBytes((ushort)510), ..BitConverter.GetBytes((ushort)205), 5, 0, 0]);
                check(frames(b).Any(f => f.Op == 22) && !frames(other).Any(f => f.Op == 22) && !frames(guest).Any(f => f.Op == 22),
                    "native hall movement reaches same-guild viewers and no unrelated guild or guest");
            });
            test("guild-hall native invitations and trade require the same real room owner", () => {
                Clear(); Send(a, 10, Invite(other));
                check(!Ack(a, 10) && !frames(other).Any(f => f.Op == 7), "a native party invite cannot reach another actual guild's private hall");
                Clear(); Send(a, 10, Trade(other));
                check(!Ack(a, 10) && !frames(other).Any(f => f.Op == 7), "native trade cannot cross two independently owned guild halls");
                Clear(); Send(a, 10, Invite(b));
                check(Ack(a, 10) && frames(b).Any(f => f.Op == 7), "the same original party invitation still works within the real same-guild hall");
                Clear(); Send(b, 11, [..BitConverter.GetBytes((ushort)a.Selected!.Id), 0, ..BitConverter.GetBytes(0u)]);
            });
            test("leaving the guild retires private-hall visibility while public streets remain shared", () => {
                var result = store.GuildDo(b.Selected!, GuildAction.Leave, DateTimeOffset.UtcNow);
                check(result.Ok, "the actual native guild member leaves through the original guild state transition"); b.Selected = result.Row;
                Clear(); Call(presence, [b, (ushort)36, Array.Empty<byte>(), false]);
                PeerSet(a); PeerSet(b);
                check(frames(a).Any(f => f.Op == 6 && BitConverter.ToUInt16(f.Body) == b.Selected.Id),
                    "the former same-guild native actor is explicitly removed when its actual hall owner changes");
                foreach (var s in owned) Area(s, 40, 0); Clear(); Call(presence, [a, (ushort)36, Array.Empty<byte>(), false]);
                PeerSet(a, b, other, guest); PeerSet(other, a, b, guest);
                Send(a, 17, Chat(3, "普通街道继续共享"));
                check(owned.All(s => frames(s).Any(f => f.Op == 12)), "original public street ordinary chat still reaches every real same-scene account");
            });
        }
        finally { foreach (var s in owned) online.TryRemove(s.Selected!.Id, out _); }
    }
}
