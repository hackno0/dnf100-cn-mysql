using System.Collections.Concurrent;
using System.Diagnostics;
using System.Reflection;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using FreshRoot;
using MySqlConnector;

internal static class InheritanceAuditCases
{
    internal static void Run(AppConfig cfg, CharStore store, FileLog log, string output, GameServer game,
        ConcurrentDictionary<int, GameSession> online, Action<string, Action> test, Action<bool, string> check,
        Func<GameSession, ushort, byte[], Task> dispatch,
        Func<GameSession, List<(byte Class, ushort Op, byte[] Body)>> frames)
    {
        string suffix = Guid.NewGuid().ToString("N")[..8], account = "inherit" + suffix;
        store.CreateAccount(account, "synthetic-original-inheritance");
        var row = store.CreateCharacter(account, "承" + suffix, 0, 0, 0)!;
        row = store.SetLevel(account, row.Id, 100)!;
        var s = new GameSession { Authed = true, Account = account, Selected = row, Stream = new MemoryStream(),
            Phase = "Town", Town = 40, Area = 3, X = 599, Y = 124, GamePort = 10019 };
        online.TryAdd(row.Id, s);
        var commit = typeof(CharStore).GetMethod("CommitCharacterState", BindingFlags.NonPublic | BindingFlags.Instance,
            null, [typeof(CharRow), typeof(string)], null)!;
        var groups = (Dictionary<long, int>)typeof(EquipmentInheritance).GetField("Groups", BindingFlags.NonPublic | BindingFlags.Static)!.GetValue(null)!;
        var families = groups.Where(p => p.Value > 0).GroupBy(p => p.Value).OrderBy(g => g.Key).ToArray();
        string source = File.ReadAllText("100CN/02-开发源码/精灵的诗歌/src/FreshRoot/EquipmentInheritance.Pvf.cs");
        source = source[source.IndexOf("internal static bool Device", StringComparison.Ordinal)..];
        source = source[..source.IndexOf("internal static bool TextureTool", StringComparison.Ordinal)];
        var devices = Regex.Matches(source, @"\b\d{6,}\b").Select(m => long.Parse(m.Value)).Distinct().ToArray();
        var activity = store.ActivitySwitches; var previous = activity.Read();
        activity.Update(previous.Revision, true, [new(2520, "原继承券活动审查", true)]);
        var observations = new List<object>();

        void Seed(Action<JsonObject> edit)
        {
            var root = JsonNode.Parse(s.Selected!.StateJson)!.AsObject(); edit(root);
            s.Selected = (CharRow)commit.Invoke(store, [s.Selected, root.ToJsonString()])!;
        }
        int Add(long item, int count = 1)
        {
            var result = store.AddInventoryItem(account, row.Id, item, count); s.Selected = result.Row!;
            return result.Slot;
        }
        CharStore.CraftState Craft(int slot) => CharStore.GetCraftState(s.Selected!)[slot];
        long Held(long item) => CharStore.GetInventory(s.Selected!).Where(i => i.ItemId == item).Sum(i => i.Count);
        int? Extra(int slot) => JsonNode.Parse(s.Selected!.StateJson)!["equipment_craft"]?[slot.ToString()]?["audit_extension"]?.GetValue<int>();
        (int From, int To, int Other, int Ore, int Device) Prepare(long input, long target, long device = 0)
        {
            Seed(root => {
                root["inventory"] = new JsonArray(); root["equipment_craft"] = new JsonObject();
                root["completed_quests"] = new JsonArray(3156);
                foreach (string key in new[] { "inventory_locks", "equipment_lock", "sort_lock", "unsealed", "change_ability", "durability" }) root.Remove(key);
            });
            int from = Add(input), to = Add(target), other = Add(100160672), ore = Add(EquipmentInheritance.Ore, 1000);
            int payment = device == 0 ? -1 : Add(device, 2);
            Seed(root => {
                var craft = root["equipment_craft"]!.AsObject();
                craft[from.ToString()] = JsonSerializer.SerializeToNode(new CharStore.CraftState(input, Type: 3,
                    Value: 9, Upgrade: 12, Quality: 543210, EnchantCard: 3624, EnchantStage: 1,
                    Forge: EquipmentMetadata.WornSlot(input) == 11 ? (byte)7 : (byte)0,
                    Reinforce11: 2, Reinforce12: 4, BoundByWear: true));
                craft[from.ToString()]!["audit_extension"] = 19;
                craft[to.ToString()] = JsonSerializer.SerializeToNode(new CharStore.CraftState(target, Quality: 123456));
                craft[to.ToString()]!["audit_extension"] = 23;
                craft[other.ToString()] = JsonSerializer.SerializeToNode(new CharStore.CraftState(100160672, Quality: 789));
                craft[other.ToString()]!["audit_extension"] = 29;
                root["durability"] = new JsonObject { [from.ToString()] = 1, [to.ToString()] = 2 };
            });
            s.Phase = "Town"; s.Town = 40; s.Area = 3; s.X = 599; s.Y = 124;
            return (from, to, other, ore, payment);
        }
        static byte[] Body(int from, long input, int to, long target, int request = -1) =>
            [..BitConverter.GetBytes((ushort)from), ..BitConverter.GetBytes((uint)input),
                ..BitConverter.GetBytes((ushort)to), ..BitConverter.GetBytes((uint)target), ..BitConverter.GetBytes(request)];
        void Send(byte[] body)
        {
            ((MemoryStream)s.Stream!).SetLength(0); dispatch(s, 1722, body).GetAwaiter().GetResult();
        }
        bool Ack() => frames(s).Last(f => f.Class == 1 && f.Op == 1722).Body[0] == 1;
        void Reject(byte[] body, string label)
        {
            var before = s.Selected!; Send(body);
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
            using var child = Process.Start(start)!; child.StandardInput.WriteLine(sql); child.StandardInput.Close();
            child.StandardOutput.ReadToEnd(); child.StandardError.ReadToEnd();
            if (!child.WaitForExit(20000) || child.ExitCode != 0) throw new InvalidOperationException("Owned inheritance fault setup failed");
        }
        void VerifyTransfer((int From, int To, int Other, int Ore, int Device) bag, CharRow before, long input, long target)
        {
            var original = CharStore.GetCraftState(before)[bag.From]; var result = Craft(bag.To);
            check(Ack() && result.Type == original.Type && result.Value == original.Value && result.Upgrade == original.Upgrade &&
                result.Forge == original.Forge && result.EnchantCard == original.EnchantCard && result.EnchantStage == original.EnchantStage &&
                result.Reinforce11 == original.Reinforce11 && result.Reinforce12 == original.Reinforce12 && result.Inherited &&
                result.Quality == 123456 && !result.BoundByWear && Craft(bag.From) is { Type: 0, Upgrade: 0, Forge: 0, EnchantCard: 0, Reinforce11: 0, Reinforce12: 0, Quality: 543210, BoundByWear: true },
                $"native inheritance {input}/{target} transfers only its named craft fields and retains each copy's original quality and binding");
            check(Extra(bag.From) == 19 && Extra(bag.To) == 23 && Extra(bag.Other) == 29 &&
                CharStore.GetDurability(s.Selected!).GetValueOrDefault(bag.From) == 1 && CharStore.GetDurability(s.Selected!).GetValueOrDefault(bag.To) == 2 &&
                CharStore.GetInventory(s.Selected!).Any(i => i.Slot == bag.From && i.ItemId == input) &&
                CharStore.GetInventory(s.Selected!).Any(i => i.Slot == bag.To && i.ItemId == target),
                "inheritance retains both actual copies their distinct metadata and exact original durability");
            check(new CharStore(cfg, log, output).FindCharacter(row.Id)!.StateJson == s.Selected.StateJson,
                "the complete actual inheritance and payment persist after MySQL reopen");
        }
        try
        {
            test("every original inheritance family supports the native Norton dialog and preserves two distinct copies", () => {
                check(families.Length > 20, "the actual original table contains many distinct weapon and non-weapon inheritance families");
                foreach (var family in families)
                {
                    long target = family.First().Key;
                    foreach (long input in new[] { family.Skip(1).FirstOrDefault().Key is > 0 and var second ? second : target,
                        groups.FirstOrDefault(p => p.Value == -family.Key).Key }.Where(i => i > 0).Distinct())
                    {
                        var bag = Prepare(input, target); var before = s.Selected!;
                        Send(Body(bag.From, input, bag.To, target)); VerifyTransfer(bag, before, input, target);
                        check(Held(EquipmentInheritance.Ore) == 950, "the native Norton dialog consumes exactly50 original ore");
                        Reject(Body(bag.From, input, bag.To, target), "the cleared original donor cannot pay the same inheritance twice");
                        observations.Add(new { family = family.Key, input, target });
                    }
                }
                File.WriteAllText(Path.Combine(output, "original-inheritance-families.json"),
                    JsonSerializer.Serialize(observations, new JsonSerializerOptions { WriteIndented = true }));
            });
            test("all original one-use devices support their native item and source-position selectors", () => {
                check(devices.Length == 27, "all27 original inheritance device ids are tested");
                const long gear = 101011021;
                foreach (long device in devices) foreach (bool bySlot in new[] { false, true })
                {
                    var bag = Prepare(gear, gear, device); var before = s.Selected!;
                    s.Town = 38; s.Area = 1;
                    Send(Body(bag.From, gear, bag.To, gear, bySlot ? bag.Device : (int)device));
                    VerifyTransfer(bag, before, gear, gear);
                    check(Held(device) == 1 && Held(EquipmentInheritance.Ore) == 1000,
                        $"original portable selector {device}/{bySlot} consumes one real device and preserves every ore");
                }
            });
            test("inheritance rejects original location source lock duplicate and activity failures without payment", () => {
                const long gear = 101011021, device = 490710297;
                var bag = Prepare(gear, gear); byte[] body = Body(bag.From, gear, bag.To, gear);
                s.Town = 38; Reject(body, "an unrelated town cannot supply the native Norton service"); s.Town = 40;
                Seed(root => root["inventory_locks"] = new JsonObject { [bag.Ore.ToString()] = true });
                Reject(body, "locked actual ore cannot pay the Norton inheritance");
                bag = Prepare(gear, gear, device); body = Body(bag.From, gear, bag.To, gear, (int)device);
                Seed(root => root["inventory_locks"] = new JsonObject { [bag.Device.ToString()] = true });
                Reject(body, "a locked real device cannot pay inheritance");
                bag = Prepare(gear, gear, device); body = Body(bag.From, gear, bag.To, gear, (int)device);
                int sourceSlot = bag.Device;
                Seed(root => root["inventory"]!.AsArray().Single(i => i![0]!.GetValue<int>() == sourceSlot)![0] = 30);
                Reject(body, "a device in the equipment category cannot pay inheritance");
                bag = Prepare(gear, gear, device); body = Body(bag.From, gear, bag.To, gear, (int)device); sourceSlot = bag.Device;
                Seed(root => root["inventory"]!.AsArray().Add(new JsonArray(sourceSlot, device, 1)));
                Reject(body, "duplicate actual device positions are rejected before inheritance");
                bag = Prepare(gear, gear, device); body = Body(bag.From, gear, bag.To, gear, (int)device);
                activity.Update(activity.Read().Revision, false, [new(2520, "原继承券活动审查", true)]);
                Reject(body, "the original event device is retained while its activity is disabled");
                activity.Update(activity.Read().Revision, true, [new(2520, "原继承券活动审查", true)]);
            });
            test("inheritance storage failure retries its original form and simultaneous sources commit exactly once", () => {
                const long gear = 101011021; var bag = Prepare(gear, gear); var before = s.Selected!;
                byte[] body = Body(bag.From, gear, bag.To, gear);
                Fault("CREATE TRIGGER audit_inherit_reject BEFORE UPDATE ON cn100_world FOR EACH ROW SIGNAL SQLSTATE '45000' SET MESSAGE_TEXT='synthetic inheritance failure';");
                try { Reject(body, "last-ledger SQL failure keeps both instances and all original inheritance costs"); }
                finally { Fault("DROP TRIGGER IF EXISTS audit_inherit_reject;"); }
                Send(body); VerifyTransfer(bag, before, gear, gear);
                check(Held(EquipmentInheritance.Ore) == 950, "the original unchanged form retries once after storage recovery");
                bag = Prepare(gear, gear); before = s.Selected!; int from = bag.From, to = bag.To;
                var tasks = Enumerable.Range(0, 2).Select(n => Task.Run(() => store.InheritEquipment(before, from,
                    (uint)gear, to, (uint)gear, -1, 0, out _))).ToArray();
                Task.WaitAll(tasks);
                check(tasks.Count(t => t.Result != null) == 1, "one actual source snapshot accepts exactly one simultaneous inheritance");
                s.Selected = store.FindCharacter(row.Id)!;
                check(Held(EquipmentInheritance.Ore) == 950 && Craft(to).Upgrade == 12 && Craft(from).Upgrade == 0 &&
                    Extra(from) == 19 && Extra(to) == 23 && new CharStore(cfg, log, output).FindCharacter(row.Id)!.StateJson == s.Selected.StateJson,
                    "the simultaneous request records one actual payment and one durable transferred instance");
            });
        }
        finally { online.TryRemove(row.Id, out _); activity.Update(activity.Read().Revision, previous.MasterEnabled, previous.Events); }
    }
}
