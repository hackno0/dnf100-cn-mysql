using System.Diagnostics;
using System.Reflection;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using FreshRoot;
using MySqlConnector;

var cfg = new AppConfig();
Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
string connection = MySqlNativeStorage.Connection(cfg);
var options = new MySqlConnectionStringBuilder(connection);
if (options.Server != "127.0.0.1" || options.Port != 33360 || options.Database != "dnf100_stage1")
    throw new InvalidOperationException("Regression is restricted to the dedicated local stage1 database.");
string artifacts = Path.GetFullPath(Path.Combine(Environment.CurrentDirectory, "artifacts", "mysql-native"));
Directory.CreateDirectory(artifacts);
if (args is ["--restart-probe", var probeRoot, var expectedGold])
{
    var probe = new CharStore(cfg, new FileLog(probeRoot), probeRoot);
    if (CharStore.GetGold(probe.FindCharacter(1)!) != int.Parse(expectedGold)) return 2;
    Console.WriteLine("PASS independent-process MySQL reload");
    return 0;
}

var results = new List<object>();
int assertions = 0;
void Check(bool value, string name)
{
    assertions++;
    if (!value) throw new InvalidOperationException("FAIL " + name);
}
void Throws(Action action, string name)
{
    bool threw = false;
    try { action(); } catch { threw = true; }
    Check(threw, name);
}
void Sql(string text)
{
    // Fault triggers are installed by the disposable container administrator;
    // the game account keeps its normal database permissions.
    if (text.StartsWith("CREATE TRIGGER", StringComparison.Ordinal) || text.StartsWith("DROP TRIGGER", StringComparison.Ordinal))
    {
        var start = new ProcessStartInfo("docker") { RedirectStandardInput = true, RedirectStandardOutput = true,
            RedirectStandardError = true, UseShellExecute = false };
        foreach (string part in new[] { "exec", "-i", "dnf100-stage1-mysql", "sh", "-c",
            "MYSQL_PWD=\"$MYSQL_ROOT_PASSWORD\" exec mysql -uroot dnf100_stage1" }) start.ArgumentList.Add(part);
        using var child = Process.Start(start)!;
        child.StandardInput.WriteLine(text + ";"); child.StandardInput.Close();
        string error = child.StandardError.ReadToEnd(); child.WaitForExit();
        if (child.ExitCode != 0) throw new InvalidOperationException("Fault-trigger setup failed: " + error);
        return;
    }
    using var db = new MySqlConnection(connection); db.Open();
    using var cmd = new MySqlCommand(text, db); cmd.ExecuteNonQuery();
}
long Scalar(string text)
{
    using var db = new MySqlConnection(connection); db.Open();
    using var cmd = new MySqlCommand(text, db); return Convert.ToInt64(cmd.ExecuteScalar());
}
void Test(string name, Action action)
{
    var watch = Stopwatch.StartNew(); int before = assertions;
    action();
    results.Add(new { name, assertions = assertions - before, milliseconds = watch.ElapsedMilliseconds });
    Console.WriteLine($"PASS {name}: {assertions - before} assertions");
}

CharStore.InitializeMySql(cfg);
Sql("DROP TRIGGER IF EXISTS cn100_test_reject_character");
Sql("DROP TRIGGER IF EXISTS cn100_test_reject_world");
Sql("DELETE FROM cn100_characters; DELETE FROM cn100_accounts; DELETE FROM cn100_documents; UPDATE cn100_world SET revision=0,globals_json='{}' WHERE singleton=1");
string root = Path.Combine(artifacts, Guid.NewGuid().ToString("N"));
Directory.CreateDirectory(root);
CharStore Reload() => new(cfg, new FileLog(root), root);
var store = Reload();

Test("missing initial world head cannot publish a partial account", () =>
{
    Sql("DELETE FROM cn100_world WHERE singleton=1");
    Throws(() => store.CreateAccount("missinghead100", "synthetic-only-password"), "missing generation rejected");
    Check(!store.GetAccount("missinghead100").Exists, "no account in rejected memory view");
    Check(Scalar("SELECT COUNT(*) FROM cn100_accounts") == 0, "no account committed without a world head");
    Sql("INSERT INTO cn100_world VALUES (1,0,'{}')");
});

Test("native import is explicit and cannot be applied twice", () =>
{
    byte[] emptyNative = Encoding.UTF8.GetBytes("{\"Accounts\":[],\"Characters\":[],\"NextCharId\":1}");
    store.ImportNativeSave(emptyNative);
    Throws(() => store.ImportNativeSave(emptyNative), "even an empty native import has one committed generation");
    Check(!File.Exists(Path.Combine(root, "state", "store.json")), "import does not write its source as a live local database");
});

Test("MySQL schema and native account/character creation", () =>
{
    Check(store.Backend == "mysql", "authoritative backend");
    Check(store.CreateAccount("native100a", "synthetic-only-password"), "native account");
    Check(store.CreateAccount("native100b", "synthetic-only-password"), "second account");
    var a = store.CreateCharacter("native100a", "原生剑魂", 0, 0, 1);
    var b = store.CreateCharacter("native100b", "原生角色乙", 0, 0, 1);
    Check(a != null && b != null, "native creation routes");
    Check(Scalar("SELECT COUNT(*) FROM cn100_accounts") == 2, "separate MySQL account rows");
    Check(Scalar("SELECT COUNT(*) FROM cn100_characters") == 2, "separate MySQL character rows");
    Check(Scalar("SELECT COUNT(*) FROM information_schema.tables WHERE table_schema=DATABASE() AND table_name LIKE 'cn100_%' AND engine='InnoDB'") == 5, "InnoDB tables");
    Check(!File.Exists(Path.Combine(root, "state", "store.json")), "no local player save");
    Check(store.ValidateDb().Ok, "native database validation");
});

Test("100 character equipment and wallet survive reload", () =>
{
    var original = store.FindCharacter(1)!;
    using var oldJson = JsonDocument.Parse(original.StateJson);
    var paid = store.SetGold(original.AccountId, original.Id, 1234567)!;
    Check(CharStore.GetGold(paid) == 1234567, "gold set");
    var loaded = Reload().FindCharacter(1)!;
    Check(loaded.Name == original.Name && loaded.Job == original.Job && loaded.Level == original.Level, "native identity");
    Check(loaded.StateJson == paid.StateJson, "complete native equipment/state bytes");
    Check(CharStore.GetGold(loaded) == 1234567, "durable wallet");
});

Test("launcher credentials are verified by native account rules", () =>
{
    Check(AccountCredentials.Verify(store, "native100a", "synthetic-only-password"), "native credential accepted");
    Check(!AccountCredentials.Verify(store, "native100a", "wrong-synthetic-password"), "wrong password rejected");
    Check(!AccountCredentials.Verify(store, "absent100", "synthetic-only-password"), "absent account rejected");
    Check(!AccountCredentials.Verify(store, "native100a", ""), "empty credential rejected");
    Check(!AccountCredentials.Verify(store, "../native100a", "synthetic-only-password"), "invalid account rejected");
    Check(!store.GetAccount("absent100").Exists, "login never auto-registers");
});

Test("failed character transaction restores memory and durable state", () =>
{
    var before = store.FindCharacter(1)!;
    Sql("CREATE TRIGGER cn100_test_reject_character BEFORE UPDATE ON cn100_characters FOR EACH ROW SIGNAL SQLSTATE '45000' SET MESSAGE_TEXT='synthetic persistence failure'");
    try { Throws(() => store.SetGold(before.AccountId, before.Id, 9999999), "injected failure reaches caller"); }
    finally { Sql("DROP TRIGGER cn100_test_reject_character"); }
    Check(store.FindCharacter(1)!.StateJson == before.StateJson, "memory rollback");
    Check(Reload().FindCharacter(1)!.StateJson == before.StateJson, "transaction rollback");
    Check(store.SetGold(before.AccountId, before.Id, 1234567) != null, "recovery does not resurrect rejected value");
});

Test("failed account creation cannot leak into next successful save", () =>
{
    Sql("CREATE TRIGGER cn100_test_reject_world BEFORE UPDATE ON cn100_world FOR EACH ROW SIGNAL SQLSTATE '45000' SET MESSAGE_TEXT='synthetic head failure'");
    try { Throws(() => store.CreateAccount("rejected100", "synthetic-only-password"), "account commit rejected"); }
    finally { Sql("DROP TRIGGER cn100_test_reject_world"); }
    Check(!store.GetAccount("rejected100").Exists, "rejected account absent from memory");
    Check(!Reload().GetAccount("rejected100").Exists, "rejected account absent from MySQL");
    Check(store.SetGold("native100a", 1, 1234567) != null, "later valid save");
    Check(!Reload().GetAccount("rejected100").Exists, "no later accidental publication");
});

Test("100 battle pass and blade activity use the same durable backend", () =>
{
    var row = store.FindCharacter(1)!;
    var pass = store.GetBattlePass(row.AccountId);
    pass.Experience = 321;
    Check(store.SaveBattlePass(row, pass) != null, "native battle pass save");
    Check(Reload().GetBattlePass(row.AccountId).Experience == 321, "battle pass reload");
    var blade = store.GetBladeSong(row.AccountId);
    blade.GuidePreference = !blade.GuidePreference;
    Check(store.SaveBladeSong(blade), "native blade activity save");
    Check(Reload().GetBladeSong(row.AccountId).GuidePreference == blade.GuidePreference, "blade activity reload");
    Check(!Directory.EnumerateFiles(Path.Combine(root, "state"), "store.json*").Any(), "activity writes do not bypass MySQL");
});

Test("native multi-character entry commit is atomic", () =>
{
    var rows = new[] { store.FindCharacter(1)!, store.FindCharacter(2)! };
    string[] plans = rows.Select(row =>
    {
        var state = JsonNode.Parse(row.StateJson)!.AsObject();
        state["mysql_entry_probe"] = 100;
        return state.ToJsonString();
    }).ToArray();
    var method = typeof(CharStore).GetMethod("CommitSpecialParty", BindingFlags.NonPublic | BindingFlags.Instance)!;
    Check(method.Invoke(store, [rows, plans]) is CharRow[], "native party transaction");
    Check(Reload().FindCharacter(1)!.StateJson == plans[0] && Reload().FindCharacter(2)!.StateJson == plans[1], "both native rows durable");
    rows = [store.FindCharacter(1)!, store.FindCharacter(2)!];
    string[] failedPlans = plans.Select(p => p.Replace(":100", ":101")).ToArray();
    Sql("CREATE TRIGGER cn100_test_reject_character BEFORE UPDATE ON cn100_characters FOR EACH ROW SIGNAL SQLSTATE '45000' SET MESSAGE_TEXT='synthetic party failure'");
    try { Check(method.Invoke(store, [rows, failedPlans]) == null, "native rejected party result"); }
    finally { Sql("DROP TRIGGER cn100_test_reject_character"); }
    Check(Reload().FindCharacter(1)!.StateJson == plans[0] && Reload().FindCharacter(2)!.StateJson == plans[1], "neither member partially changed");
});

Test("mailbox documents retain receipts and reject stale writers", () =>
{
    var a = new MySqlNativeStorage(cfg);
    var b = new MySqlNativeStorage(cfg);
    Check(a.ReadDocument("auction-mailbox") == null, "fresh document");
    Check(b.ReadDocument("auction-mailbox") == null, "same fresh generation");
    byte[] value = Encoding.UTF8.GetBytes("{\"Mails\":[{\"Id\":1,\"Claimed\":true}],\"receipt\":\"native100\"}");
    a.SaveDocument("auction-mailbox", value);
    Throws(() => b.SaveDocument("auction-mailbox", Encoding.UTF8.GetBytes("{}")), "stale insert rejected");
    var c = new MySqlNativeStorage(cfg);
    Check(c.ReadDocument("auction-mailbox")!.SequenceEqual(value), "receipt survives restart");
    b.ReadDocument("auction-mailbox");
    a.SaveDocument("auction-mailbox", value);
    Throws(() => b.SaveDocument("auction-mailbox", Encoding.UTF8.GetBytes("{}")), "stale update rejected");
    Check(new MySqlNativeStorage(cfg).ReadDocument("auction-mailbox")!.SequenceEqual(value), "stale receipt cannot overwrite");
});

Test("stale service cannot overwrite a newer world", () =>
{
    var stale = Reload();
    Check(store.SetGold("native100a", 1, 7654321) != null, "current service commit");
    Throws(() => stale.SetGold("native100a", 1, 1), "stale world rejected");
    Check(CharStore.GetGold(Reload().FindCharacter(1)!) == 7654321, "winner preserved");
});

Test("four native roles persist without cross-role balance changes", () =>
{
    store = Reload();
    Check(store.CreateCharacter("native100a", "并发甲", 0, 1, 1) != null, "third role");
    Check(store.CreateCharacter("native100b", "并发乙", 0, 1, 1) != null, "fourth role");
    var latency = new List<double>();
    var work = Enumerable.Range(1, 4).Select(id => Task.Run(() =>
    {
        var row = store.FindCharacter(id)!;
        for (int n = 1; n <= 10; n++)
        {
            var timer = Stopwatch.StartNew();
            var saved = store.SetGold(row.AccountId, id, id * 10000 + n);
            lock (latency) latency.Add(timer.Elapsed.TotalMilliseconds);
            if (saved == null) throw new InvalidOperationException("Native concurrent save rejected");
        }
    })).ToArray();
    Task.WaitAll(work);
    var loaded = Reload();
    for (int id = 1; id <= 4; id++)
        Check(CharStore.GetGold(loaded.FindCharacter(id)!) == id * 10000 + 10, "role balance " + id);
    latency.Sort();
    File.WriteAllText(Path.Combine(artifacts, "local-write-timing.json"), JsonSerializer.Serialize(new {
        operations = latency.Count, p50Ms = latency[latency.Count / 2], p95Ms = latency[(int)(latency.Count * .95) - 1],
        scope = "four native CharStore callers on one local MySQL instance; not gameplay or capacity acceptance" }));
    Check(store.SetGold("native100a", 1, 7654321) != null, "restart probe baseline");
});

Test("corrupt database rows cannot be loaded as a fresh or different character", () =>
{
    Sql("UPDATE cn100_characters SET character_name='synthetic-index-mismatch' WHERE character_id=1");
    try { Throws(() => Reload(), "index/state mismatch fails closed"); }
    finally { Sql("UPDATE cn100_characters SET character_name=JSON_UNQUOTE(JSON_EXTRACT(snapshot_json,'$.Name')) WHERE character_id=1"); }
    Check(CharStore.GetGold(Reload().FindCharacter(1)!) == 7654321, "original data remains after repair");
});

Test("native slot swaps retain both characters in one transaction", () =>
{
    var storage = new MySqlNativeStorage(cfg);
    var data = JsonNode.Parse(storage.CommittedSnapshot)!.AsObject();
    var characters = data["Characters"]!.AsArray();
    var a = characters.Single(c => c!["Id"]!.GetValue<int>() == 1)!;
    var b = characters.Single(c => c!["Id"]!.GetValue<int>() == 3)!;
    int slot = a["Slot"]!.GetValue<int>();
    a["Slot"] = b["Slot"]!.GetValue<int>(); b["Slot"] = slot;
    storage.Save(Encoding.UTF8.GetBytes(data.ToJsonString()));
    Check(Reload().FindCharacter(1)!.Slot == 1 && Reload().FindCharacter(3)!.Slot == 0, "both slot identities persisted");
    Check(Scalar("SELECT COUNT(*) FROM cn100_characters") == 4, "no character lost during swap");
    store = Reload();
});

Test("100 GM role preferences persist in MySQL and preserve corrupt state for repair", () =>
{
    GmApplication App(CharStore current)
    {
        var log = new FileLog(root);
        var table = ChannelTable.Load(Path.Combine(AppContext.BaseDirectory, "channel_info.etc"), log, false);
        var game = new GameServer(cfg, current, log, new AuthPending(), table, new ChannelHandoff(log));
        return new GmApplication(current, game, log, root);
    }
    var gm = App(store);
    var payload = JsonSerializer.SerializeToElement(new { characterId = 1, settings = new { pickup = true, quality = 7 } });
    Check(gm.Dispatch("convenience-set", payload).GetAwaiter().GetResult() != null, "native GM save");
    var loaded = JsonSerializer.SerializeToElement(App(Reload()).Dispatch("convenience-get", payload).GetAwaiter().GetResult());
    Check(loaded.GetProperty("found").GetBoolean(), "native GM preferences found after reload");
    Check(loaded.GetProperty("settings").GetProperty("quality").GetInt32() == 7, "preference content retained");
    Check(!File.Exists(Path.Combine(root, "state", "convenience.json")), "no local preference database");
    byte[] original = store.ReadNativeDocument("convenience")!;
    Sql("UPDATE cn100_documents SET payload='[]',revision=revision+1 WHERE document_key='convenience'");
    Throws(() => gm.Dispatch("convenience-set", payload).GetAwaiter().GetResult(), "corruption cannot become an empty preference map");
    Check(Encoding.UTF8.GetString(store.ReadNativeDocument("convenience")!) == "[]", "failed read does not overwrite evidence");
    store.SaveNativeDocument("convenience", original);
});

Test("database unavailable and missing configuration never create local saves", () =>
{
    string key = cfg.MySql.ConnectionStringEnvironment;
    try
    {
        Environment.SetEnvironmentVariable(key, null);
        Throws(() => Reload(), "missing configuration fails closed");
        var unavailable = new MySqlConnectionStringBuilder(connection) { Port = 33361, ConnectionTimeout = 1 };
        Environment.SetEnvironmentVariable(key, unavailable.ConnectionString);
        Throws(() => Reload(), "unavailable MySQL fails closed");
    }
    finally { Environment.SetEnvironmentVariable(key, connection); }
    Check(!File.Exists(Path.Combine(root, "state", "store.json")), "no fallback save");
    Check(CharStore.GetGold(Reload().FindCharacter(1)!) == 7654321, "existing assets preserved");
});

Test("independent process reload", () =>
{
    var start = new ProcessStartInfo("dotnet") { RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false };
    start.ArgumentList.Add(Assembly.GetExecutingAssembly().Location);
    start.ArgumentList.Add("--restart-probe"); start.ArgumentList.Add(root); start.ArgumentList.Add("7654321");
    using var process = Process.Start(start)!;
    string output = process.StandardOutput.ReadToEnd(); string error = process.StandardError.ReadToEnd();
    Check(process.WaitForExit(15000) && process.ExitCode == 0, "fresh process reads MySQL: " + error);
    Check(output.Contains("PASS independent-process"), "child probe completed");
});

File.WriteAllText(Path.Combine(artifacts, "result.json"), JsonSerializer.Serialize(new { backend = "MySQL", assertions, tests = results, root, gold = 7654321 }, new JsonSerializerOptions { WriteIndented = true }));
Console.WriteLine($"PASS all {results.Count} groups, {assertions} assertions; real MySQL, no player data");
return 0;
