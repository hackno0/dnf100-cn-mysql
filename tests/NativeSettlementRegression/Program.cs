using System.Diagnostics;
using System.Diagnostics.CodeAnalysis;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using FreshRoot;
using MySqlConnector;

Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
var cfg = new AppConfig();
var connection = MySqlNativeStorage.Connection(cfg);
var options = new MySqlConnectionStringBuilder(connection);
if (options.Server != "127.0.0.1" || options.Port != 33360 ||
    !Regex.IsMatch(options.Database, @"^dnf100_settlement_[0-9]{8}_[0-9]{6}$"))
    throw new InvalidOperationException("Only a dedicated synthetic settlement schema is allowed.");
var output = Path.GetFullPath(Path.Combine("artifacts", "settlement-native", options.Database));
Directory.CreateDirectory(output);
var log = new FileLog(output);
CharStore Reload() => new(cfg, log, output);
if (args is ["--reload", var expectedGold, var receipt])
{
    var row = Reload().FindCharacter(1)!;
    bool ok = CharStore.GetGold(row) == int.Parse(expectedGold) &&
        JsonNode.Parse(row.StateJson)!["dungeon_reward_receipts"]?[receipt]?.GetValue<bool>() == true;
    Console.WriteLine(ok ? "PASS independent process sees paid receipt and wallet" : "FAIL reload");
    return ok ? 0 : 1;
}

CharStore.InitializeMySql(cfg);
var store = Reload();
if (store.Counts() != (0, 0)) throw new InvalidOperationException("Use a fresh synthetic schema for each run.");
if (!store.CreateAccount("settlement100", "synthetic-only-password") ||
    store.CreateCharacter("settlement100", "结算验证", 0, 0, 1) == null)
    throw new InvalidOperationException("Synthetic role initialization failed.");
store.SetGold("settlement100", 1, 10000);
int assertions = 0;
var results = new List<object>();
void Check([DoesNotReturnIf(false)] bool condition, string description)
{
    assertions++;
    if (!condition) throw new InvalidOperationException("FAIL " + description);
}
void Test(string name, Action test)
{
    int before = assertions;
    test();
    results.Add(new { name, assertions = assertions - before });
    Console.WriteLine($"PASS {name}: {assertions - before} assertions");
}
CharRow Current() => store.FindCharacter(1)!;
JsonObject State(CharRow row) => JsonNode.Parse(row.StateJson)!.AsObject();
long Quantity(CharRow row, long item) => CharStore.GetInventory(row).Where(x => x.ItemId == item).Sum(x => x.Count);
bool Paid(CharRow row, string key) => State(row)["dungeon_reward_receipts"]?[key]?.GetValue<bool>() == true;
void Seed(Action<JsonObject> change)
{
    // Fixture preparation only: preserve the complete native world, edit this
    // synthetic role, then use the real MySQL snapshot writer and reopen it.
    var storage = new MySqlNativeStorage(cfg);
    var world = JsonNode.Parse(storage.CommittedSnapshot)!.AsObject();
    var character = world["Characters"]!.AsArray().Single(x => x!["Id"]!.GetValue<int>() == 1)!;
    var state = JsonNode.Parse(character["StateJson"]!.GetValue<string>())!.AsObject();
    change(state);
    character["StateJson"] = state.ToJsonString();
    storage.Save(Encoding.UTF8.GetBytes(world.ToJsonString()));
    store = Reload();
}
string PendingCard(int ordinal, int gold = 500)
{
    string key = CharStore.RaidCardKey(DateTimeOffset.UtcNow.AddSeconds(ordinal));
    Seed(state =>
    {
        var pending = (state[CharStore.RaidQueue] ??= new JsonObject()).AsObject();
        pending[key] = JsonSerializer.SerializeToNode(new
        { Dungeon = 100000007u, Gold = gold, Items = new uint[][] { [3300u, 2u] }, ReservedSongs = 0, MissionWeek = 0, PrivilegeSource = 0 });
    });
    return key;
}

Test("one native pickup receipt credits only once", () =>
{
    var before = Current();
    var saved = store.GrantDungeonLoot(before, "pickup:stage2:1", [(3300, 3)], gold: 777)!;
    Check(saved != null, "native pickup accepted");
    Check(Quantity(saved, 3300) == Quantity(before, 3300) + 3, "native material amount");
    Check(CharStore.GetGold(saved) == CharStore.GetGold(before) + 777, "native wallet amount");
    var repeated = store.GrantDungeonLoot(saved, "pickup:stage2:1", [(3300, 3)], gold: 777)!;
    Check(repeated.StateJson == saved.StateJson, "repeat leaves full native state unchanged");
    Check(Paid(Reload().FindCharacter(1)!, "pickup:stage2:1"), "receipt durable with reward");
});

Test("saved raid draw rejects altered amount or gold", () =>
{
    string key = PendingCard(1);
    var before = Current();
    Check(store.GrantDungeonLoot(before, key, [(3300, 3)], 500) == null, "changed item count rejected");
    Check(store.GrantDungeonLoot(before, key, [(3300, 2)], 501) == null, "changed gold rejected");
    Check(store.GrantDungeonLoot(before, key, [(3300, 2)], 500, goldCost: 1) == null, "unexpected card charge rejected");
    Check(Reload().FindCharacter(1)!.StateJson == before.StateJson, "no partial asset or receipt commit");
});

Test("native pending card survives reconnect and is recovered once", () =>
{
    var before = Current();
    store = Reload();
    var recovered = store.RecoverRaidCards(Current());
    Check(Quantity(recovered, 3300) == Quantity(before, 3300) + 2, "saved draw recovered");
    Check(CharStore.GetGold(recovered) == CharStore.GetGold(before) + 500, "saved gold recovered");
    Check(State(recovered)[CharStore.RaidQueue] == null, "pending draw consumed with assets");
    Check(store.RecoverRaidCards(recovered).StateJson == recovered.StateJson, "recovery repeat does not pay twice");
    Check(Reload().FindCharacter(1)!.StateJson == recovered.StateJson, "recovered state durable");
});

Test("full bag keeps the exact raid draw pending without paying gold", () =>
{
    string key = PendingCard(2, 600);
    var range = CharStore.BagRange(Current(), 3300);
    Seed(state =>
    {
        var inventory = new JsonArray();
        for (int slot = range.Start; slot <= range.End; slot++)
            inventory.Add(new JsonArray(slot, 3300, int.MaxValue));
        state["inventory"] = inventory;
    });
    var before = Current();
    var attempt = store.GrantDungeonLoot(before, key, [(3300, 2)], 600);
    Check(attempt == null, "full material tab rejected");
    Check(Reload().FindCharacter(1)!.StateJson == before.StateJson, "full bag does not consume receipt or pay gold");
    Seed(state => state["inventory"] = new JsonArray());
    var empty = Current();
    var recovered = store.RecoverRaidCards(empty);
    Check(Quantity(recovered, 3300) == 2, "same draw delivered after space is available");
    Check(CharStore.GetGold(recovered) == CharStore.GetGold(before) + 600, "gold paid only with successful delivery");
    Check(Paid(recovered, key), "recovery receipt saved");
});

void Fault(string sql)
{
    // The disposable container administrator installs fault triggers. The game
    // user keeps its normal privileges and binary-log safety stays enabled.
    var info = new ProcessStartInfo("docker")
    { RedirectStandardInput = true, RedirectStandardOutput = true, RedirectStandardError = true,
      UseShellExecute = false, CreateNoWindow = true };
    foreach (string part in new[] { "exec", "-i", "dnf100-stage1-mysql", "sh", "-c",
        "MYSQL_PWD=\"$MYSQL_ROOT_PASSWORD\" exec mysql -uroot " + options.Database })
        info.ArgumentList.Add(part);
    using var child = Process.Start(info)!;
    child.StandardInput.WriteLine("DELIMITER $$");
    child.StandardInput.WriteLine(sql + "$$");
    child.StandardInput.Close();
    child.StandardOutput.ReadToEnd();
    child.StandardError.ReadToEnd();
    if (!child.WaitForExit(20000) || child.ExitCode != 0)
        throw new InvalidOperationException("Synthetic fault trigger setup did not complete.");
}
Test("MySQL failure rolls back reward and pending-card consumption", () =>
{
    string key = PendingCard(3, 700);
    var before = Current();
    Fault("CREATE TRIGGER settlement_reject BEFORE UPDATE ON cn100_characters FOR EACH ROW SIGNAL SQLSTATE '45000' SET MESSAGE_TEXT='synthetic settlement failure'");
    bool rejected = false;
    try { rejected = store.GrantDungeonLoot(before, key, [(3300, 2)], 700) == null; }
    catch { rejected = true; }
    finally { Fault("DROP TRIGGER settlement_reject"); }
    Check(rejected, "caller receives no successful settlement");
    Check(Current().StateJson == before.StateJson, "in-memory assets and card restored");
    Check(Reload().FindCharacter(1)!.StateJson == before.StateJson, "durable assets and card rolled back");
    var recovered = store.RecoverRaidCards(Current());
    Check(Quantity(recovered, 3300) == Quantity(before, 3300) + 2, "retry credits original draw once");
    Check(CharStore.GetGold(recovered) == CharStore.GetGold(before) + 700, "retry credits original gold once");
    Check(Paid(recovered, key), "retry receipt durable");
});

Test("stale character snapshot cannot duplicate a native reward", () =>
{
    var before = Current();
    var saved = store.GrantDungeonLoot(before, "pickup:stage2:stale", [(3300, 2)], 100)!;
    Check(saved != null, "first credit succeeds");
    Check(store.GrantDungeonLoot(before, "pickup:stage2:stale", [(3300, 2)], 100) == null, "stale unreceipted row rejected");
    Check(Reload().FindCharacter(1)!.StateJson == saved.StateJson, "winner preserved");
});

Test("paid receipt replay returns the current role instead of an old wallet view", () =>
{
    var first = store.GrantDungeonLoot(Current(), "pickup:stage2:paid-old", [(3300, 1)], 111)!;
    Check(first != null, "first receipt paid");
    var later = store.GrantDungeonLoot(first, "pickup:stage2:paid-later", [(3300, 1)], 222)!;
    Check(later != null, "later independent receipt paid");
    long before = new MySqlNativeStorage(cfg).WorldRevision;
    var repeated = store.GrantDungeonLoot(first, "pickup:stage2:paid-old", [(3300, 1)], 111);
    Check(repeated != null && repeated.StateJson == later.StateJson,
        "old paid receipt cannot return a superseded wallet or inventory");
    Check(Reload().FindCharacter(1)!.StateJson == later.StateJson, "replay publishes no additional write");
    Check(new MySqlNativeStorage(cfg).WorldRevision == before, "replay does not advance the MySQL commit generation");
});

Test("paid receipt from a deleted role cannot return a ghost character", () =>
{
    var role = store.CreateCharacter("settlement100", "回执删除", 0, 1, 1)!;
    Check(role != null, "second synthetic role");
    var paid = store.GrantDungeonLoot(role, "pickup:stage2:deleted", [(3300, 1)])!;
    Check(paid != null, "second role receipt paid");
    Check(store.DeleteCharacter(paid.AccountId, paid.Id), "synthetic role deleted normally");
    Check(store.GrantDungeonLoot(paid, "pickup:stage2:deleted", [(3300, 1)]) == null,
        "deleted role receipt rejected");
    Check(Reload().FindCharacter(paid.Id) == null, "deleted role stays absent from durable roster");
});

Test("new process reloads reward and receipt together", () =>
{
    var row = Current();
    var info = new ProcessStartInfo(Environment.ProcessPath!)
    { RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false };
    if (Path.GetFileNameWithoutExtension(Environment.ProcessPath!).Equals("dotnet", StringComparison.OrdinalIgnoreCase))
        info.ArgumentList.Add(typeof(Program).Assembly.Location);
    foreach (string argument in new[] { "--reload", CharStore.GetGold(row).ToString(), "pickup:stage2:stale" })
        info.ArgumentList.Add(argument);
    using var child = Process.Start(info)!;
    string stdout = child.StandardOutput.ReadToEnd();
    string stderr = child.StandardError.ReadToEnd();
    if (!child.WaitForExit(20000)) throw new TimeoutException("Reload process did not complete.");
    Check(child.ExitCode == 0 && stdout.Contains("PASS independent process"), "independent process reads committed result");
    Check(stderr.Length == 0, "reload reports no error");
});

CharRow[] Party(string label, int count)
{
    var members = new List<CharRow>();
    for (int i = 0; i < count; i++)
    {
        string account = "entry100_" + label + "_" + i;
        if (!store.CreateAccount(account, "synthetic-only-password"))
            throw new InvalidOperationException("Synthetic party account creation failed.");
        var row = store.CreateCharacter(account, label + i, 0, 0, 1)!;
        members.Add(store.SetLevel(account, row.Id, 100)!);
    }
    return members.ToArray();
}
void Unchanged(CharRow[] before, string description)
{
    var loaded = Reload();
    foreach (var row in before)
    {
        Check(store.FindCharacter(row.Id)!.StateJson == row.StateJson, description + " memory " + row.Id);
        Check(loaded.FindCharacter(row.Id)!.StateJson == row.StateJson, description + " MySQL " + row.Id);
    }
}
int Field(CharRow row, string key) => State(row)[key]?.GetValue<int>() ?? 0;
foreach (int count in new[] { 2, 4 })
{
    Test($"native {count}-member entry and repeated refund retain exact charges", () =>
    {
        var members = Party("entry" + count, count);
        var entered = DateTimeOffset.UtcNow;
        long generation = new MySqlNativeStorage(cfg).WorldRevision;
        var paid = store.StartSpecialParty(members, 5, 0, entered);
        Check(paid is { Length: > 0 } && paid.Length == count, "whole native group admitted");
        Check(new MySqlNativeStorage(cfg).WorldRevision == generation + 1, "one world commit for the group");
        for (int i = 0; i < count; i++)
        {
            Check(Field(paid[i], "fatigue") == Field(members[i], "fatigue") - 30, "one native fatigue charge");
            Check(Field(paid[i], "fiend_daily") == 1 && Field(paid[i], "fiend_weekly") == 1, "native entry counters");
            Check(State(paid[i])["evildom_entry_id"]!.GetValue<long>() == entered.UtcTicks, "shared entry timestamp");
        }
        Check(store.StartSpecialParty(members, 5, 0, entered) == null, "old pre-entry rows cannot debit twice");
        Unchanged(paid, "replayed entry");
        var refunded = store.RefundSpecialParty(paid, 5, entered);
        Check(refunded != null && refunded.Length == count, "whole native group refund");
        for (int i = 0; i < count; i++)
        {
            Check(Field(refunded[i], "fiend_daily") == 0 && Field(refunded[i], "fiend_weekly") == 0, "entry counters refunded");
            Check(Field(refunded[i], "fatigue") == Field(paid[i], "fatigue"), "native spent fatigue preserved");
            Check(State(refunded[i])["evildom_entry_id"] == null, "entry identity consumed on refund");
        }
        Check(store.RefundSpecialParty(refunded, 5, entered) == null, "same refund cannot apply twice");
        Unchanged(refunded, "replayed refund");
    });
}

Test("four-member last-row MySQL failure rolls back every native debit", () =>
{
    var members = Party("fault4", 4);
    int last = members[^1].Id;
    long generation = new MySqlNativeStorage(cfg).WorldRevision;
    Fault($"CREATE TRIGGER entry_reject BEFORE UPDATE ON cn100_characters FOR EACH ROW BEGIN IF NEW.character_id={last} THEN SIGNAL SQLSTATE '45000' SET MESSAGE_TEXT='synthetic last-member failure'; END IF; END");
    try
    {
        Check(store.StartSpecialParty(members, 5, 0, DateTimeOffset.UtcNow) == null, "native group reports rejection");
    }
    finally { Fault("DROP TRIGGER entry_reject"); }
    Unchanged(members, "failed whole-party charge");
    Check(new MySqlNativeStorage(cfg).WorldRevision == generation, "failed group publishes no generation");
    var paid = store.StartSpecialParty(members, 5, 0, DateTimeOffset.UtcNow);
    Check(paid != null && paid.Length == 4, "same native group can retry after database recovery");
    foreach (var row in paid)
        Check(Field(row, "fiend_daily") == 1 && Field(row, "fiend_weekly") == 1, "retry pays entry once");
});

Test("one stale member rejects the group while keeping its newer assets", () =>
{
    var members = Party("stale4", 4);
    var changed = store.SetGold(members[2].AccountId, members[2].Id, 54321)!;
    Check(changed != null, "member receives a later native asset update");
    Check(store.StartSpecialParty(members, 5, 0, DateTimeOffset.UtcNow) == null, "stale party plan rejected");
    members[2] = changed;
    Unchanged(members, "stale member group rejection");
    Check(CharStore.GetGold(Reload().FindCharacter(changed.Id)!) == 54321, "newer member wallet preserved");
});

Test("invalid membership or solo mode never charges the native party", () =>
{
    var members = Party("invalid4", 4);
    var now = DateTimeOffset.UtcNow;
    Check(store.StartSpecialParty(members, 5, 2, now) == null, "solo mode rejects four members");
    Check(store.StartSpecialParty([members[0], members[0]], 5, 0, now) == null, "duplicate character rejected");
    var low = store.SetLevel(members[^1].AccountId, members[^1].Id, 1)!;
    members[^1] = low;
    Check(store.StartSpecialParty(members, 5, 0, now) == null, "one under-level member rejects all");
    Unchanged(members, "invalid native entry");
});

Test("four native roles can commit repeated pickup receipts without losing assets", () =>
{
    var members = Party("parallel4", 4);
    var times = new System.Collections.Concurrent.ConcurrentBag<double>();
    var work = members.Select(member => Task.Run(() =>
    {
        var row = member;
        for (int n = 0; n < 20; n++)
        {
            string key = $"pickup:parallel:{row.Id}:{n}";
            var timer = Stopwatch.StartNew();
            var paid = store.GrantDungeonLoot(row, key, [(3300, 1)], 10)
                ?? throw new InvalidOperationException("Independent native pickup was rejected.");
            var repeated = store.GrantDungeonLoot(paid, key, [(3300, 1)], 10)
                ?? throw new InvalidOperationException("Paid native pickup replay was rejected.");
            if (repeated.StateJson != paid.StateJson)
                throw new InvalidOperationException("Pickup replay changed the role state.");
            times.Add(timer.Elapsed.TotalMilliseconds);
            row = repeated;
        }
    })).ToArray();
    Task.WaitAll(work);
    var loaded = Reload();
    foreach (var member in members)
    {
        var after = loaded.FindCharacter(member.Id)!;
        Check(CharStore.GetGold(after) == CharStore.GetGold(member) + 200, "independent wallet amount");
        Check(Quantity(after, 3300) == Quantity(member, 3300) + 20, "independent material amount");
        Check(State(after)["dungeon_reward_receipts"]!.AsObject().Count == 20, "one receipt for each native pickup");
        Check(after.StateJson == store.FindCharacter(member.Id)!.StateJson, "durable and memory views agree");
    }
    var sorted = times.Order().ToArray();
    File.WriteAllText(Path.Combine(output, "four-role-pickup-timing.json"), JsonSerializer.Serialize(new
    { operations = sorted.Length, repeats = sorted.Length, failures = 0,
      p50Ms = sorted[sorted.Length / 2], p95Ms = sorted[(int)(sorted.Length * .95) - 1],
      scope = "four native callers share one process and small synthetic schema; includes waiting and replay, not client FPS or production capacity" }));
    Check(sorted.Length == 80, "all concurrent native pickup operations completed");
});

NativeMailboxCases.Run(cfg, log, Reload, Test, (condition, description) => Check(condition, description), Fault);
NativeBackupCases.Run(cfg, log, output, Reload, Test, (condition, description) => Check(condition, description), Fault);
NativeGmShortcutCases.Run(cfg, log, output, Reload, Test, (condition, description) => Check(condition, description), Fault);

Check(!File.Exists(Path.Combine(output, "state", "store.json")), "no local player save fallback");
File.WriteAllText(Path.Combine(output, "result.json"), JsonSerializer.Serialize(new
{ assertions, tests = results, database = options.Database, syntheticOnly = true,
  scope = "native loot, saved cards, two/four-role admission and mailbox recovery against real MySQL; no multiplayer client acceptance" },
  new JsonSerializerOptions { WriteIndented = true }));
Console.WriteLine($"PASS native settlement: {results.Count} groups, {assertions} assertions");
return 0;
