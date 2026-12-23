using System.Collections.Concurrent;
using System.Diagnostics;
using System.Reflection;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using FreshRoot;
using MySqlConnector;

internal static class CarvingAuditCases
{
    internal static void Run(AppConfig cfg, CharStore store, FileLog log, string output, GameServer game,
        ConcurrentDictionary<int, GameSession> online, Action<string, Action> test, Action<bool, string> check,
        Func<GameSession, ushort, byte[], Task> dispatch,
        Func<GameSession, List<(byte Class, ushort Op, byte[] Body)>> frames)
    {
        string suffix = Guid.NewGuid().ToString("N")[..8], account = "carve" + suffix;
        store.CreateAccount(account, "synthetic-original-carving");
        var row = store.CreateCharacter(account, "铭" + suffix, 0, 0, 0)!;
        row = store.SetLevel(account, row.Id, 100)!;
        var s = new GameSession { Authed = true, Account = account, Selected = row,
            Stream = new MemoryStream(), Phase = "Town", GamePort = 10019 };
        online.TryAdd(row.Id, s);
        var commit = typeof(CharStore).GetMethod("CommitCharacterState", BindingFlags.NonPublic | BindingFlags.Instance,
            null, [typeof(CharRow), typeof(string)], null)!;
        string table = File.ReadAllText("100CN/02-开发源码/精灵的诗歌/src/FreshRoot/CarvingCN.Pvf.cs");
        var pairs = Regex.Matches(table, @"(?m)^\s*(\d+) => \((\d+)u,(\d+),(\d+)\),")
            .Select(m => (Input: uint.Parse(m.Groups[1].Value), Output: uint.Parse(m.Groups[2].Value),
                Ore: int.Parse(m.Groups[3].Value), Crystals: int.Parse(m.Groups[4].Value))).ToArray();
        var observations = new List<object>();

        void Seed(Action<JsonObject> edit)
        {
            var root = JsonNode.Parse(s.Selected!.StateJson)!.AsObject();
            edit(root);
            s.Selected = (CharRow)commit.Invoke(store, [s.Selected, root.ToJsonString()])!;
        }
        int Add(long item, int count = 1)
        {
            var added = store.AddInventoryItem(account, row.Id, item, count);
            s.Selected = added.Row!;
            return added.Slot;
        }
        long Held(long item) => CharStore.GetInventory(s.Selected!).Where(i => i.ItemId == item).Sum(i => i.Count);
        CharStore.CraftState Craft(int slot) => CharStore.GetCraftState(s.Selected!)[slot];
        JsonNode? Extra(int slot) => JsonNode.Parse(s.Selected!.StateJson)!["equipment_craft"]?[slot.ToString()]?["audit_extension"];
        (int Source, int Target, int Other, int Ore) Prepare(uint input, uint target = 0, byte forge = 0)
        {
            Seed(root => {
                root["inventory"] = new JsonArray();
                root["equipment_craft"] = new JsonObject();
                root["completed_quests"] = new JsonArray(3156, 12124);
                foreach (string key in new[] { "inventory_locks", "sort_lock", "equipment_lock", "change_ability", "unsealed", "durability" })
                    root.Remove(key);
            });
            int source = Add(input), receiver = target == 0 ? source : Add(target);
            int other = Add(100160672), ore = Add(10312876, 1000);
            Add(10313058, 10000);
            Add(10313617, 1000);
            Seed(root => {
                var craft = root["equipment_craft"]!.AsObject();
                craft[source.ToString()] = JsonSerializer.SerializeToNode(new CharStore.CraftState(input,
                    Type: 3, Value: 9, Upgrade: 12, Quality: 543210, EnchantCard: 3624, EnchantStage: 1,
                    Forge: forge, BoundByWear: true));
                craft[source.ToString()]!["audit_extension"] = new JsonObject { ["source"] = 19 };
                if (target != 0)
                {
                    craft[receiver.ToString()] = JsonSerializer.SerializeToNode(new CharStore.CraftState(target,
                        Quality: 123456, BoundByWear: true));
                    craft[receiver.ToString()]!["audit_extension"] = new JsonObject { ["receiver"] = 23 };
                }
                craft[other.ToString()] = JsonSerializer.SerializeToNode(new CharStore.CraftState(100160672, Quality: 789));
                craft[other.ToString()]!["audit_extension"] = new JsonObject { ["unrelated"] = 29 };
                root["durability"] = new JsonObject { [source.ToString()] = 1, [receiver.ToString()] = 1 };
            });
            s.Phase = "Town";
            s.Town = target == 0 ? 80u : 40u;
            s.Area = target == 0 ? 0u : 3u;
            s.X = target == 0 ? 1063 : 599;
            s.Y = target == 0 ? 155 : 124;
            return (source, receiver, other, ore);
        }
        static byte[] Body(bool upgrade, int source, uint input, int receiver, uint output,
            bool keepLevel = true, bool keepForge = true) => [upgrade ? (byte)1 : (byte)0,
                ..BitConverter.GetBytes((ushort)source), ..BitConverter.GetBytes(input),
                ..BitConverter.GetBytes((ushort)receiver), ..BitConverter.GetBytes(output),
                keepLevel ? (byte)1 : (byte)0, keepForge ? (byte)1 : (byte)0, 1];
        void Send(byte[] body)
        {
            ((MemoryStream)s.Stream!).SetLength(0);
            dispatch(s, 1721, body).GetAwaiter().GetResult();
        }
        bool Ack() => frames(s).Last(f => f.Class == 1 && f.Op == 1721).Body[0] == 1;
        void Reject(byte[] body, string label)
        {
            var before = s.Selected!;
            Send(body);
            check(!Ack() && s.Selected!.StateJson == before.StateJson &&
                new CharStore(cfg, log, output).FindCharacter(row.Id)!.StateJson == before.StateJson, label);
        }
        void Fault(string sql)
        {
            string database = new MySqlConnectionStringBuilder(MySqlNativeStorage.Connection(cfg)).Database;
            var start = new ProcessStartInfo("docker") { UseShellExecute = false, CreateNoWindow = true,
                RedirectStandardInput = true, RedirectStandardOutput = true, RedirectStandardError = true };
            foreach (string arg in new[] { "exec", "-i", "dnf100-stage1-mysql", "sh", "-c",
                "MYSQL_PWD=\"$MYSQL_ROOT_PASSWORD\" exec mysql -uroot " + database }) start.ArgumentList.Add(arg);
            using var child = Process.Start(start)!;
            child.StandardInput.WriteLine(sql);
            child.StandardInput.Close();
            child.StandardOutput.ReadToEnd();
            child.StandardError.ReadToEnd();
            if (!child.WaitForExit(20000) || child.ExitCode != 0)
                throw new InvalidOperationException("Owned carving fault setup failed");
        }
        try
        {
            test("native equipment upgrade retains the selected and unrelated raw instance metadata", () => {
                var p = pairs[0];
                var bag = Prepare(p.Input);
                var expected = Craft(bag.Source) with { Item = p.Output };
                var unrelated = Craft(bag.Other);
                Send(Body(true, bag.Source, p.Input, ushort.MaxValue, p.Output));
                check(Ack() && Craft(bag.Source) == expected && Craft(bag.Other) == unrelated,
                    "Dorothy converts only the selected physical item while preserving the original known craft fields");
                check(Extra(bag.Source)?["source"]?.GetValue<int>() == 19 &&
                    Extra(bag.Other)?["unrelated"]?.GetValue<int>() == 29,
                    "upgrade retains both the selected item's extra instance fields and every unrelated item's fields");
            });
            test("every original Dorothy upgrade pays its own cost and persists the actual converted instance", () => {
                check(pairs.Length == 215, "the original upgrade table contains 215 explicit conversion recipes");
                foreach (var p in pairs)
                {
                    var bag = Prepare(p.Input);
                    var expected = Craft(bag.Source) with { Item = p.Output };
                    int stones = EquipmentMetadata.Level(p.Input) == 100 ? 0 : 14;
                    Send(Body(true, bag.Source, p.Input, ushort.MaxValue, p.Output));
                    check(Ack() && Craft(bag.Source) == expected && CharStore.GetInventory(s.Selected!).Any(i =>
                        i.Slot == bag.Source && i.ItemId == p.Output && i.Count == 1),
                        $"original upgrade {p.Input}/{p.Output} preserves the complete converted instance");
                    check(Held(10312876) == 1000 - p.Ore && Held(10313058) == 10000 - p.Crystals &&
                        Held(10313617) == 1000 - stones && Extra(bag.Source)?["source"]?.GetValue<int>() == 19 &&
                        Extra(bag.Other)?["unrelated"]?.GetValue<int>() == 29,
                        $"original upgrade {p.Input}/{p.Output} pays its exact ore crystals and selected preservation price");
                    check(new CharStore(cfg, log, output).FindCharacter(row.Id)!.StateJson == s.Selected.StateJson,
                        $"original upgrade {p.Input}/{p.Output} persists its exact entire state in MySQL");
                    Reject(Body(true, bag.Source, p.Input, ushort.MaxValue, p.Output),
                        $"original upgrade {p.Input}/{p.Output} cannot debit twice from a stale form");
                    observations.Add(new { p.Input, p.Output, p.Ore, p.Crystals, stones });
                }
                File.WriteAllText(Path.Combine(output, "original-carving-upgrades.json"),
                    JsonSerializer.Serialize(observations, new JsonSerializerOptions { WriteIndented = true }));
            });
            test("original weapon engraving honors both preservation choices and retains each separate instance", () => {
                var ranges = (uint[])typeof(CarvingCN).GetField("Ranges", BindingFlags.NonPublic | BindingFlags.Static)!.GetValue(null)!;
                var weapons = new List<uint>();
                for (int n = 0; n < ranges.Length; n += 3)
                    if (ranges[n + 2] == 32)
                        for (uint item = ranges[n]; item <= ranges[n + 1]; item++) weapons.Add(item);
                uint input = weapons.First(i => EquipmentMetadata.Level(i) == 95 && RemodelCN.Group(i) == 0);
                uint outputItem = weapons.First(i => EquipmentMetadata.Level(i) == 100 && RemodelCN.Group(i) == 0 && CarvingCN.Pair(input, i));
                foreach (bool keepLevel in new[] { false, true }) foreach (bool keepForge in new[] { false, true })
                {
                    var bag = Prepare(input, outputItem, 7);
                    var source = Craft(bag.Source);
                    var receiver = Craft(bag.Target);
                    var cost = CharStore.CarveCost(source, false, keepLevel, keepForge);
                    Send(Body(false, bag.Source, input, bag.Target, outputItem, keepLevel, keepForge));
                    var after = Craft(bag.Target);
                    check(Ack() && after.Type == source.Type && after.Value == source.Value &&
                        after.Upgrade == cost.Level && after.Forge == cost.Forge && after.EnchantCard == source.EnchantCard &&
                        after.EnchantStage == source.EnchantStage && after.Quality == receiver.Quality && after.Inherited &&
                        Craft(bag.Source) is { Type: 0, Upgrade: 0, Forge: 0, EnchantCard: 0, Quality: 543210 },
                        $"original weapon engraving honors preservation {keepLevel}/{keepForge} and keeps both native qualities");
                    check(Held(10312876) == 950 && Held(10313058) == 10000 && Held(10313617) == 1000 - cost.Stones &&
                        Extra(bag.Source)?["source"]?.GetValue<int>() == 19 && Extra(bag.Target)?["receiver"]?.GetValue<int>() == 23 &&
                        Extra(bag.Other)?["unrelated"]?.GetValue<int>() == 29,
                        "engraving pays only the original selected surcharge and retains all three actual instance records");
                    Reject(Body(false, bag.Source, input, bag.Target, outputItem, keepLevel, keepForge),
                        "the now empty original engraving donor cannot pay a second time");
                }
            });
            test("native carving rejects wrong locations locked costs and mismatched outputs without changes", () => {
                var p = pairs[0]; var bag = Prepare(p.Input);
                byte[] body = Body(true, bag.Source, p.Input, ushort.MaxValue, p.Output);
                s.Town = 38; Reject(body, "another town cannot act as Dorothy's actual upgrade altar"); s.Town = 80;
                Seed(root => root["inventory_locks"] = new JsonObject { [bag.Ore.ToString()] = true });
                Reject(body, "locked actual ore cannot pay an upgrade"); Seed(root => root.Remove("inventory_locks"));
                Reject(Body(true, bag.Source, p.Input, ushort.MaxValue, p.Output + 1), "the client cannot select a different upgrade result");
                body[15] = 0; Reject(body, "the unsupported emblem policy cannot debit an upgrade");
            });
            test("carving SQL failure is retryable and concurrent conversions commit exactly once", () => {
                var p = pairs[0]; var bag = Prepare(p.Input);
                byte[] body = Body(true, bag.Source, p.Input, ushort.MaxValue, p.Output);
                Fault("CREATE TRIGGER audit_carving_reject BEFORE UPDATE ON cn100_world FOR EACH ROW SIGNAL SQLSTATE '45000' SET MESSAGE_TEXT='synthetic carving failure';");
                try { Reject(body, "last-ledger SQL failure keeps original gear and all source costs"); }
                finally { Fault("DROP TRIGGER IF EXISTS audit_carving_reject;"); }
                Send(body); check(Ack() && Held(10312876) == 1000 - p.Ore, "the unchanged original upgrade retries after SQL recovery");
                bag = Prepare(p.Input); var before = s.Selected!; int source = bag.Source;
                var tasks = Enumerable.Range(0, 2).Select(n => Task.Run(() =>
                    store.CarveEquipment(before, true, (ushort)source, p.Input, ushort.MaxValue, p.Output, true, true, out _))).ToArray();
                Task.WaitAll(tasks);
                check(tasks.Count(t => t.Result != null) == 1, "one original instance accepts only one simultaneous conversion");
                s.Selected = store.FindCharacter(row.Id)!;
                check(Held(10312876) == 1000 - p.Ore && Held(10313058) == 10000 - p.Crystals &&
                    Extra(source)?["source"]?.GetValue<int>() == 19 && new CharStore(cfg, log, output).FindCharacter(row.Id)!.StateJson == s.Selected.StateJson,
                    "the concurrent conversion stores one exact cost and the complete durable original instance");
            });
        }
        finally { online.TryRemove(row.Id, out _); }
    }
}
