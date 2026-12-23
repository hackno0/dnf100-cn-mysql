using System.Collections.Concurrent;
using System.Diagnostics;
using System.Text.Json;
using FreshRoot;
using MySqlConnector;

internal static class SkinStorageAuditCases
{
    internal static void Run(AppConfig cfg, CharStore store, FileLog log, string output, GameServer game,
        ConcurrentDictionary<int, GameSession> online, Action<string, Action> test, Action<bool, string> check,
        Func<GameSession, ushort, byte[], Task> dispatch,
        Func<GameSession, List<(byte Class, ushort Op, byte[] Body)>> frames, bool catalog = true)
    {
        var owned = new List<GameSession>(); var observations = new List<object>();
        GameSession Role(int job = 0, string? account = null)
        {
            string suffix = Guid.NewGuid().ToString("N")[..8];
            if (account == null) { account = "skin" + suffix; store.CreateAccount(account, "synthetic-current-skin-storage"); }
            var row = store.CreateCharacter(account, "肤" + suffix, job, store.ListCharacters(account).Count, 0)!;
            row = store.SetLevel(account, row.Id, 100)!;
            var s = new GameSession { Authed = true, Account = account, Selected = row, Stream = new MemoryStream(),
                Phase = "Town", Town = 38, Area = 1, GamePort = 10019 }; online.TryAdd(row.Id, s); owned.Add(s); return s;
        }
        void Send(GameSession s, ushort op, byte[] body)
        {
            ((MemoryStream)s.Stream!).SetLength(0); dispatch(s, op, body).GetAwaiter().GetResult();
        }
        bool Ack(GameSession s, ushort op) => frames(s).Last(f => f.Class == 1 && f.Op == op).Body[0] == 1;
        static byte[] Choice(int type, int[] ids)
        {
            var body = new byte[44]; BitConverter.GetBytes(type).CopyTo(body, 0);
            Buffer.BlockCopy(ids, 0, body, 4, ids.Length * 4); return body;
        }
        static byte[] Use(int slot) => [..BitConverter.GetBytes((ushort)slot), 0, ..BitConverter.GetBytes(0u), ..BitConverter.GetBytes(203u), ..BitConverter.GetBytes(0UL)];
        int Add(GameSession s, long item)
        {
            var grant = store.AddInventoryItem(s.Account!, s.Selected!.Id, item, 2);
            if (grant.Row == null) throw new InvalidOperationException("The owned original emote voucher does not fit");
            s.Selected = grant.Row; return grant.Slot;
        }
        long Held(GameSession s, long item) => CharStore.GetInventory(s.Selected!).Where(i => i.ItemId == item).Sum(i => i.Count);
        void Projection(GameSession s, int type, int[] expected)
        {
            var body = frames(s).Last(f => f.Class == 0 && f.Op == 1546).Body;
            int[] values = type == 1 ? expected.Where(i => i != 0).ToArray() : expected;
            int offset = type == 1 ? 3 : 1;
            check(body.Length == offset + 4 * values.Length && body[0] == type &&
                (type != 1 || BitConverter.ToUInt16(body, 1) == values.Length) &&
                values.Select((id, n) => BitConverter.ToInt32(body, offset + n * 4) == id).All(v => v),
                "the actual native skin projection publishes only this character's exact selected positions");
        }
        void Reject(GameSession s, byte[] body, string label)
        {
            var before = s.Selected!; Send(s, 1565, body);
            check(!Ack(s, 1565) && s.Selected!.StateJson == before.StateJson &&
                new CharStore(cfg, log, output).FindCharacter(before.Id)!.StateJson == before.StateJson, label);
        }
        void Fault(string sql)
        {
            string database = new MySqlConnectionStringBuilder(MySqlNativeStorage.Connection(cfg)).Database;
            var start = new ProcessStartInfo("docker") { UseShellExecute = false, CreateNoWindow = true,
                RedirectStandardInput = true, RedirectStandardOutput = true, RedirectStandardError = true };
            foreach (string arg in new[] { "exec", "-i", "dnf100-stage1-mysql", "sh", "-c",
                "MYSQL_PWD=\"$MYSQL_ROOT_PASSWORD\" exec mysql -uroot " + database }) start.ArgumentList.Add(arg);
            using var child = Process.Start(start)!; child.StandardInput.WriteLine(sql); child.StandardInput.Close();
            child.StandardOutput.ReadToEnd(); child.StandardError.ReadToEnd();
            if (!child.WaitForExit(20000) || child.ExitCode != 0) throw new InvalidOperationException("Owned current skin-storage fault setup failed");
        }
        try
        {
            if(catalog)test("every currently declared skin choice has a real native save and exact original selection projection across all jobs", () => {
                for (int job = 0; job < 16; job++)
                {
                    var s = Role(job);
                    for (int type = 0; type <= 4; type++)
                    {
                        int width = SkinStorage.Width(type); var catalog = SkinUnlocks.All(s.Selected!, type); int ordinal = 0;
                        foreach (int id in catalog)
                        {
                            var chosen = new int[width]; chosen[type == 0 ? SkinUnlocks.RequestFrame(id) ? 1 : 0 : ordinal++ % width] = id;
                            var before = s.Selected!; byte[] body = Choice(type, chosen); Send(s, 1565, body);
                            check(Ack(s, 1565) && frames(s).Last(f => f.Class == 1 && f.Op == 1565).Body.SequenceEqual((byte[])[1, ..body]) &&
                                SkinStorage.Read(s.Selected!, type).SequenceEqual(chosen),
                                $"current native skin {job}/{type}/{id} stores its exact valid own-job selection");
                            Projection(s, type, chosen);
                            check(CharStore.GetInventory(s.Selected!).SequenceEqual(CharStore.GetInventory(before)) &&
                                CharStore.GetEquipment(s.Selected!).SequenceEqual(CharStore.GetEquipment(before)) &&
                                new CharStore(cfg, log, output).FindCharacter(before.Id)!.StateJson == s.Selected.StateJson,
                                "skin selection changes no physical bag or equipment copy and persists its exact complete state in MySQL");
                        }
                        Send(s, 1565, Choice(type, new int[width])); check(Ack(s, 1565), "the original native skin dialog explicitly clears this selected type");
                        Projection(s, type, new int[width]); observations.Add(new { job, type, choices = catalog.Length });
                    }
                    online.TryRemove(s.Selected!.Id, out _);
                    File.WriteAllText(Path.Combine(output, "current-skin-choice-coverage.json"), JsonSerializer.Serialize(observations, new JsonSerializerOptions { WriteIndented = true }));
                }
            });
            test("all seven original emote vouchers preserve account ownership and independent per-character shortcuts", () => {
                var a = Role(); var b = Role(account: a.Account); var stranger = Role();
                for (long item = 490020245; item <= 490020251; item++)
                {
                    int slot = Add(a, item), skin = InstantEmotes.Skin(item); var use = Use(slot); Send(a, 507, use);
                    check(Ack(a, 507) && Held(a, item) == 1 && store.ReadEmotes(a.Selected!)!.Owned(skin) &&
                        store.ReadEmotes(b.Selected!)!.Owned(skin) && !store.ReadEmotes(stranger.Selected!)!.Owned(skin),
                        "one actual original emote voucher enters only its owning account ledger and consumes exactly one source");
                    var before = a.Selected!; Send(a, 507, use);
                    check(!Ack(a, 507) && a.Selected!.StateJson == before.StateJson && Held(a, item) == 1,
                        "an already owned original account emote retains the second actual voucher");
                }
                int[] ids = Enumerable.Range(410000054, 4).ToArray(); Send(a, 1565, Choice(3, ids));
                check(Ack(a, 1565) && SkinStorage.Read(a.Selected!, 3).SequenceEqual(ids) && SkinStorage.Read(b.Selected!, 3).All(i => i == 0),
                    "account emote ownership never overwrites a sibling character's four actual shortcut positions");
                // Town38/area1 is Seria's private room. Use a real public
                // town context for the independently owned visible peer.
                a.Town=stranger.Town=40;a.Area=stranger.Area=2;
                stranger.KnownTownActors.TryAdd(a.Selected!.Id, 0); Send(b, 1565, Choice(3, new int[4]));
                ((MemoryStream)stranger.Stream!).SetLength(0); Send(a, 1551, BitConverter.GetBytes(ids[0]));
                byte[] expected = [..BitConverter.GetBytes((ushort)a.Selected!.Id), ..BitConverter.GetBytes(ids[0])];
                check(frames(a).Any(f => f.Op == 1523 && f.Body.SequenceEqual(expected)) && frames(stranger).Any(f => f.Op == 1523 && f.Body.SequenceEqual(expected)),
                    "an actually selected emote publishes its original effect to the sender and a real visible same-scene peer");
                Send(a, 1551, BitConverter.GetBytes(410000060)); check(!frames(a).Any(f => f.Op == 1523),
                    "a valid owned emote outside the actual four selected shortcuts cannot publish a display effect");
            });
            test("skin forms reject foreign jobs unsupported positions padding and dungeon edits without state changes", () => {
                var s = Role(15); Reject(s, Choice(1, [430000161, 0, 0, 0, 0, 0, 0, 0, 0, 0]),
                    "another profession's original artbook cut-in cannot replace current skin choices");
                Reject(s, Choice(0, [50000, 0]), "the request frame cannot occupy the ordinary native portrait-frame position");
                var padding = Choice(2, [1]); padding[43] = 1; Reject(s, padding, "nonzero unused native choice positions cannot rewrite skin selection");
                s.Phase = "Dungeon"; Reject(s, Choice(2, [1]), "a dungeon context cannot rewrite the town skin choices");
            });
            test("actual emote voucher and skin selection SQL failures retain their original data and retry once", () => {
                var s = Role(); const long item = 490020245; int slot = Add(s, item); byte[] use = Use(slot);
                const string sql = "CREATE TRIGGER audit_skin_storage_reject BEFORE UPDATE ON cn100_world FOR EACH ROW SIGNAL SQLSTATE '45000' SET MESSAGE_TEXT='synthetic actual skin storage failure';";
                Fault(sql);
                try {
                    var before = s.Selected!; Send(s, 507, use);
                    check(!Ack(s, 507) && s.Selected!.StateJson == before.StateJson && Held(s, item) == 2 &&
                        !store.ReadEmotes(s.Selected)!.Owned(410000054), "failed original emote ownership persistence retains the actual voucher and account ledger");
                }
                finally { Fault("DROP TRIGGER IF EXISTS audit_skin_storage_reject;"); }
                Send(s, 507, use); check(Ack(s, 507) && Held(s, item) == 1 && store.ReadEmotes(s.Selected!)!.Owned(410000054),
                    "the same actual original emote voucher retries once after SQL recovery");
                byte[] choice = Choice(3, [410000054, 0, 0, 0]); Fault(sql);
                try { Reject(s, choice, "failed actual skin-choice persistence returns rejection with the original saved positions"); Projection(s, 3, new int[4]); }
                finally { Fault("DROP TRIGGER IF EXISTS audit_skin_storage_reject;"); }
                Send(s, 1565, choice); check(Ack(s, 1565) && SkinStorage.Read(s.Selected!, 3)[0] == 410000054,
                    "the unchanged original skin choice retries after durable storage recovery");
                Send(s, 1565, Choice(3, new int[4])); var beforeRace = s.Selected!;
                var tasks = Enumerable.Range(0, 2).Select(n => Task.Run(() => store.SetSkinChoice(beforeRace, 3, [410000054, 0, 0, 0]))).ToArray(); Task.WaitAll(tasks);
                check(tasks.Count(t => t.Result != null) == 1, "one exact character snapshot accepts only one simultaneous changed skin selection");
                s.Selected = store.FindCharacter(beforeRace.Id)!;
                check(SkinStorage.Read(s.Selected, 3)[0] == 410000054 && new CharStore(cfg, log, output).FindCharacter(beforeRace.Id)!.StateJson == s.Selected.StateJson,
                    "the actual chosen skin and complete character data survive concurrent selection and MySQL reopen");
            });
        }
        finally { foreach (var s in owned) online.TryRemove(s.Selected!.Id, out _); }
    }
}
