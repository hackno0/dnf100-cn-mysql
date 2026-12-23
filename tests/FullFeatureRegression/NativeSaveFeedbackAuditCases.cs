using System.Collections.Concurrent;
using System.Diagnostics;
using System.Text;
using System.Text.Json;
using FreshRoot;
using MySqlConnector;

internal static class NativeSaveFeedbackAuditCases
{
    internal static void Run(AppConfig cfg, CharStore store, FileLog log, string output, GameServer game,
        ConcurrentDictionary<int, GameSession> online, Action<string, Action> test, Action<bool, string> check,
        Func<GameSession, ushort, byte[], Task> dispatch,
        Func<GameSession, List<(byte Class, ushort Op, byte[] Body)>> frames, bool blocks = false)
    {
        string suffix = Guid.NewGuid().ToString("N")[..8], account = "feedback" + suffix;
        store.CreateAccount(account, "synthetic-native-save-feedback");
        var row = store.CreateCharacter(account, "存" + suffix, 0, 0, 0)!;
        var s = new GameSession { Authed = true, Account = account, Selected = row, Stream = new MemoryStream(),
            Phase = "Town", Town = 38, Area = 1, GamePort = 10019 }; online.TryAdd(row.Id, s);
        void Send(ushort op, byte[] body)
        {
            ((MemoryStream)s.Stream!).SetLength(0); dispatch(s, op, body).GetAwaiter().GetResult();
        }
        bool Ack(ushort op) => frames(s).Last(f => f.Class == 1 && f.Op == op).Body[0] == 1;
        void Fault(string sql)
        {
            string database = new MySqlConnectionStringBuilder(MySqlNativeStorage.Connection(cfg)).Database;
            var start = new ProcessStartInfo("docker") { UseShellExecute = false, CreateNoWindow = true,
                RedirectStandardInput = true, RedirectStandardOutput = true, RedirectStandardError = true };
            foreach (string arg in new[] { "exec", "-i", "dnf100-stage1-mysql", "sh", "-c",
                "MYSQL_PWD=\"$MYSQL_ROOT_PASSWORD\" exec mysql -uroot " + database }) start.ArgumentList.Add(arg);
            using var child = Process.Start(start)!; child.StandardInput.WriteLine(sql); child.StandardInput.Close();
            child.StandardOutput.ReadToEnd(); child.StandardError.ReadToEnd();
            if (!child.WaitForExit(20000) || child.ExitCode != 0) throw new InvalidOperationException("Owned native feedback fault setup failed");
        }
        const string trigger = "CREATE TRIGGER audit_native_feedback_reject BEFORE UPDATE ON cn100_world FOR EACH ROW SIGNAL SQLSTATE '45000' SET MESSAGE_TEXT='synthetic native options or blocks failure';";
        const string remove = "DROP TRIGGER IF EXISTS audit_native_feedback_reject;";
        try
        {
            if (!blocks)
            {
                test("native bindings fail with original profile feedback and accept the unchanged request after SQL recovery", () => {
                    byte[] initial = NativeGameOptions.Counted(Encoding.ASCII.GetBytes("ATTACK\t45\nJUMP\t46\n"));
                    byte[] next = NativeGameOptions.Counted(Encoding.ASCII.GetBytes("ATTACK\t47\nJUMP\t48\n"));
                    Send(198, initial);
                    check(frames(s).Count(f => f.Op == 440) == 1 && store.ReadNativeOptions(account).Character(row.Id).Bindings!.SequenceEqual(initial[4..]),
                        "the original complete native bindings establish one real persisted starting profile");
                    var original = s.Selected!; Fault(trigger);
                    try {
                        Send(198, next);
                        check(!frames(s).Any(f => f.Op == 440) && frames(s).Any(f => f.Op == 488) &&
                            store.ReadNativeOptions(account).Character(row.Id).Bindings!.SequenceEqual(initial[4..]) &&
                            new CharStore(cfg, log, output).ReadNativeOptions(account).Character(row.Id).Bindings!.SequenceEqual(initial[4..]) &&
                            s.Selected!.StateJson == original.StateJson,
                            "failed original binding persistence publishes no new map and reports failure while preserving the actual saved profile");
                    }
                    finally { Fault(remove); }
                    Send(198, next);
                    check(frames(s).Count(f => f.Op == 440) == 1 &&
                        new CharStore(cfg, log, output).ReadNativeOptions(account).Character(row.Id).Bindings!.SequenceEqual(next[4..]),
                        "the exact unchanged binding request retries after SQL recovery and publishes its one committed map");
                    Send(198, next); check(!frames(s).Any(f => f.Op == 440), "the already committed original binding request creates no reset loop");
                });
                test("account character phrase and flag options preserve their prior values across SQL rejection", () => {
                    var main = new byte[NativeGameOptions.MainSize]; var values = new byte[NativeCharacterOptions.Size]; var phrases = new byte[300];
                    Encoding.ASCII.GetBytes("hello").CopyTo(phrases, 0);
                    foreach (var sample in new (ushort Op, byte[] Body)[] {
                        (197, NativeGameOptions.Counted(main)), (439, NativeGameOptions.Counted(values)),
                        (368, [0, ..NativeGameOptions.Counted(phrases)]), (1932, [0, 1]) })
                    {
                        string before = JsonSerializer.Serialize(store.ReadNativeOptions(account)); Fault(trigger);
                        try {
                            Send(sample.Op, sample.Body);
                            check(frames(s).Any(f => f.Op == 488) && JsonSerializer.Serialize(store.ReadNativeOptions(account)) == before &&
                                JsonSerializer.Serialize(new CharStore(cfg, log, output).ReadNativeOptions(account)) == before,
                                "an actual original options save reports SQL rejection without partially replacing account or character settings");
                        }
                        finally { Fault(remove); }
                        Send(sample.Op, sample.Body);
                        check(JsonSerializer.Serialize(store.ReadNativeOptions(account)) != before &&
                            JsonSerializer.Serialize(new CharStore(cfg, log, output).ReadNativeOptions(account)) == JsonSerializer.Serialize(store.ReadNativeOptions(account)),
                            "the unchanged actual original options form persists after SQL recovery");
                    }
                });
            }
            else
            {
                string targetAccount = "blocked" + suffix, group = "团" + suffix;
                store.CreateAccount(targetAccount, "synthetic-blacklist-target");
                var target = store.CreateCharacter(targetAccount, "名" + suffix, 0, 0, 0)!;
                store.SetAdventureGroup(targetAccount, group);
                byte[] Name()
                {
                    using var memory = new MemoryStream(); using var writer = new BinaryWriter(memory);
                    NativeSocialText.Write(writer, target.Name, 30); writer.Write((byte)0); NativeSocialText.Write(writer, group, 16);
                    return memory.ToArray();
                }
                byte[] Note(string text)
                {
                    using var memory = new MemoryStream(); using var writer = new BinaryWriter(memory);
                    NativeSocialText.Write(writer, group, 16); NativeSocialText.Write(writer, text, 40); return memory.ToArray();
                }
                test("native blacklist add memo and removal return authoritative prior contents after SQL rejection", () => {
                    foreach (var sample in new (ushort Op, byte[] Body, int BeforeCount, string BeforeNote)[] {
                        (118, Name(), 0, ""), (1530, Note("原生备注"), 1, ""), (119, Name(), 1, "原生备注") })
                    {
                        string before = JsonSerializer.Serialize(store.BlockList(account)); Fault(trigger);
                        try {
                            Send(sample.Op, sample.Body);
                            check((sample.Op == 1530 || !Ack(sample.Op)) && frames(s).Any(f => f.Op == 488) &&
                                frames(s).Any(f => f.Class == 1 && f.Op == 120 && f.Body[0] == 1 && BitConverter.ToUInt16(f.Body, 1) == sample.BeforeCount) &&
                                JsonSerializer.Serialize(store.BlockList(account)) == before &&
                                JsonSerializer.Serialize(new CharStore(cfg, log, output).BlockList(account)) == before,
                                "failed actual blacklist mutation restores its prior native list and reports the rejected write");
                        }
                        finally { Fault(remove); }
                        Send(sample.Op, sample.Body);
                        var list = store.BlockList(account);
                        check((sample.Op == 1530 || Ack(sample.Op)) &&
                            (sample.Op == 118 ? list.Length == 1 && list[0].Account == targetAccount :
                                sample.Op == 1530 ? list is [{ Note: "原生备注" }] : list.Length == 0) &&
                            JsonSerializer.Serialize(new CharStore(cfg, log, output).BlockList(account)) == JsonSerializer.Serialize(list),
                            "the exact original blacklist request retries once after durable storage recovery");
                    }
                    Send(119, Name()); check(!Ack(119) && store.BlockList(account).Length == 0,
                        "a repeated native blacklist removal keeps the account list empty");
                });
            }
        }
        finally { online.TryRemove(row.Id, out _); }
    }
}
