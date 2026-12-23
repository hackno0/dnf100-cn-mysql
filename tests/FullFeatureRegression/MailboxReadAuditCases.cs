using System.Collections.Concurrent;
using System.Diagnostics;
using System.Reflection;
using System.Runtime.ExceptionServices;
using FreshRoot;
using MySqlConnector;

internal static class MailboxReadAuditCases
{
    internal static void Run(AppConfig cfg, CharStore store, FileLog log, string output, GameServer game,
        ConcurrentDictionary<int, GameSession> online, Action<string, Action> test, Action<bool, string> check,
        Func<GameSession, ushort, byte[], Task> dispatch,
        Func<GameSession, List<(byte Class, ushort Op, byte[] Body)>> frames)
    {
        string suffix = Guid.NewGuid().ToString("N")[..8], account = "mailread" + suffix;
        store.CreateAccount(account, "synthetic-original-mailbox-read-recovery");
        var row = store.CreateCharacter(account, "信" + suffix, 0, 0, 0)!;
        var s = new GameSession { Authed = true, Account = account, Selected = row, Stream = new MemoryStream(),
            Phase = "Town", Town = 38, Area = 1, GamePort = 10019 }; online.TryAdd(row.Id, s);
        var state = typeof(GameServer).GetField("_auctionState", BindingFlags.NonPublic | BindingFlags.Instance)!;
        var alarm = typeof(GameServer).GetMethod("SelectMailboxAlarmAsync", BindingFlags.NonPublic | BindingFlags.Instance)!;
        ulong letter = game.GmSendMailAsync(row.Id, account, 3300, 2, 0, "读取恢复测试", "合成邮箱的原附件").GetAwaiter().GetResult();
        byte[] original = store.ReadNativeDocument("auction-mailbox")!;
        void Alarm()
        {
            ((MemoryStream)s.Stream!).SetLength(0);
            try { ((Task)alarm.Invoke(game, [s.Stream, s])!).GetAwaiter().GetResult(); }
            catch (TargetInvocationException e) when (e.InnerException != null) { ExceptionDispatchInfo.Capture(e.InnerException).Throw(); }
        }
        void Fault(string sql)
        {
            var options = new MySqlConnectionStringBuilder(MySqlNativeStorage.Connection(cfg));
            if (!System.Text.RegularExpressions.Regex.IsMatch(options.Database, @"^dnf100_audit_\d{8}_\d{6}$"))
                throw new InvalidOperationException("Mailbox read fault requires an owned disposable schema");
            var start = new ProcessStartInfo("docker") { UseShellExecute = false, CreateNoWindow = true,
                RedirectStandardInput = true, RedirectStandardOutput = true, RedirectStandardError = true };
            foreach (string arg in new[] { "exec", "-i", "dnf100-stage1-mysql", "sh", "-c",
                "MYSQL_PWD=\"$MYSQL_ROOT_PASSWORD\" exec mysql -uroot " + options.Database }) start.ArgumentList.Add(arg);
            using var child = Process.Start(start)!; child.StandardInput.WriteLine(sql); child.StandardInput.Close();
            child.StandardOutput.ReadToEnd(); child.StandardError.ReadToEnd();
            if (!child.WaitForExit(20000) || child.ExitCode != 0) throw new InvalidOperationException("Owned mailbox document read-fault setup failed");
        }
        try
        {
            test("selection mailbox read failure reports deferred mail without fabricating an empty inbox", () => {
                state.SetValue(game, null);
                // Rename only this newly owned schema's independent document
                // table. Restore it before creating any new storage reader.
                Fault("RENAME TABLE cn100_documents TO audit_hidden_cn100_documents;");
                try {
                    Alarm();
                    check(frames(s).Any(f => f.Op == 488) && !frames(s).Any(f => f.Op == 99) && state.GetValue(game) == null &&
                        s.Selected!.StateJson == row.StateJson && s.Phase == "Town" && online.GetValueOrDefault(row.Id) == s,
                        "failed actual MySQL mailbox reading defers the notification and retains current character plus uninitialized mailbox state");
                }
                finally { Fault("RENAME TABLE audit_hidden_cn100_documents TO cn100_documents;"); }
                check(store.ReadNativeDocument("auction-mailbox")!.SequenceEqual(original),
                    "the original actual mailbox document remains exactly intact across failed reading");
                Alarm();
                check(frames(s).Any(f => f.Op == 99 && f.Body.SequenceEqual(new byte[] { 1, 0 })) && state.GetValue(game) != null,
                    "the same current character reloads its actual unread mail when document access recovers");
            });
            test("the actual native selection rejects unreadable shared records before success and retries after recovery", () => {
                state.SetValue(game,null); online.TryRemove(row.Id,out _); s.Selected=null;
                s.Roster=store.ListCharacters(account); s.Phase="Roster";
                ((MemoryStream)s.Stream!).SetLength(0);
                Fault("RENAME TABLE cn100_documents TO audit_hidden_cn100_documents;");
                try {
                    dispatch(s,4,BitConverter.GetBytes((ushort)row.Slot)).GetAwaiter().GetResult();
                    check(s.Selected==null && !online.ContainsKey(row.Id) && s.Phase=="Roster" &&
                        frames(s).Any(f=>f.Class==1&&f.Op==4&&f.Body[0]==0)&&!frames(s).Any(f=>f.Op==23)&&
                        frames(s).Any(f=>f.Op==488)&&state.GetValue(game)==null,
                        "the actual original C4 rejects inaccessible shared records before binding the character or publishing a town");
                }
                finally { Fault("RENAME TABLE audit_hidden_cn100_documents TO cn100_documents;"); }
                check(store.ReadNativeDocument("auction-mailbox")!.SequenceEqual(original),
                    "actual native selection cannot create an empty replacement for the unavailable original mailbox");
                ((MemoryStream)s.Stream!).SetLength(0);
                dispatch(s,4,BitConverter.GetBytes((ushort)row.Slot)).GetAwaiter().GetResult();
                check(s.Selected?.Id==row.Id&&online.GetValueOrDefault(row.Id)==s&&s.Phase=="Town"&&
                    frames(s).Any(f=>f.Class==1&&f.Op==4&&f.Body[0]==1)&&frames(s).Any(f=>f.Op==23),
                    "the exact same original C4 completes full character selection and town publication after shared records recover");
                Alarm();check(frames(s).Any(f=>f.Op==99&&f.Body.SequenceEqual(new byte[]{1,0})),
                    "the selected original role receives its real unread count after the same document becomes readable");
            });
            test("the recovered original letter grants its actual attachment once and retains its durable receipt", () => {
                ((MemoryStream)s.Stream!).SetLength(0);
                dispatch(s, 95, [1, 0, 0, 0, ..BitConverter.GetBytes(letter)]).GetAwaiter().GetResult();
                long count = CharStore.GetInventory(s.Selected!).Where(i => i.ItemId == 3300).Sum(i => i.Count);
                check(count == 2 && new CharStore(cfg, log, output).FindCharacter(row.Id)!.StateJson == s.Selected.StateJson,
                    "the actual recovered letter's two original attachments commit to the same MySQL character");
                string before = s.Selected!.StateJson; dispatch(s, 95, [1, 0, 0, 0, ..BitConverter.GetBytes(letter)]).GetAwaiter().GetResult();
                check(s.Selected!.StateJson == before && CharStore.GetInventory(s.Selected).Where(i => i.ItemId == 3300).Sum(i => i.Count) == 2,
                    "the repeated original claim after document-read recovery cannot pay its actual mail attachment twice");
            });
        }
        finally { online.TryRemove(row.Id, out _); }
    }
}
