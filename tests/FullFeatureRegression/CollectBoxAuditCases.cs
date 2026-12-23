using System.Collections.Concurrent;
using System.Diagnostics;
using System.Reflection;
using System.Text.Json;
using System.Text.Json.Nodes;
using FreshRoot;
using MySqlConnector;

internal static class CollectBoxAuditCases
{
    internal static void Run(AppConfig cfg, CharStore store, FileLog log, string output, GameServer game,
        ConcurrentDictionary<int, GameSession> online, Action<string, Action> test, Action<bool, string> check,
        Func<GameSession, ushort, byte[], Task> dispatch,
        Func<GameSession, List<(byte Class, ushort Op, byte[] Body)>> frames)
    {
        string suffix = Guid.NewGuid().ToString("N")[..8], account = "collect" + suffix;
        store.CreateAccount(account, "synthetic-original-collection");
        store.CreateAccount(account + "x", "synthetic-unrelated-collection");
        var owned = new List<GameSession>();
        GameSession Role(string owner, string name)
        {
            int position = store.ListCharacters(owner).Count;
            var row = store.CreateCharacter(owner, name + suffix, 0, position, 0)
                ?? throw new InvalidOperationException("Could not create the owned collection character at a free original position");
            var s = new GameSession { Authed = true, Account = owner, Selected = row, Stream = new MemoryStream(),
                Phase = "Town", Town = 38, Area = 1, GamePort = 10019 };
            online.TryAdd(row.Id, s); owned.Add(s); return s;
        }
        var a = Role(account, "箱甲"); var b = Role(account, "箱乙"); var foreign = Role(account + "x", "外箱");
        var layout = (CollectBoxCN.Slot[][])typeof(CollectBoxCN).GetField("Layout", BindingFlags.NonPublic | BindingFlags.Static)!.GetValue(null)!;
        var commit = typeof(CharStore).GetMethod("CommitCharacterState", BindingFlags.NonPublic | BindingFlags.Instance,
            null, [typeof(CharRow), typeof(string)], null)!;
        var observations = new List<object>();
        void Seed(GameSession s, Action<JsonObject> edit)
        {
            var root = JsonNode.Parse(s.Selected!.StateJson)!.AsObject(); edit(root);
            s.Selected = (CharRow)commit.Invoke(store, [s.Selected, root.ToJsonString()])!;
        }
        int Add(GameSession s, int item, int count = 2)
        {
            var grant = store.AddInventoryItem(s.Account!, s.Selected!.Id, item, count);
            if(grant.Row==null)throw new InvalidOperationException("The controlled collection source does not fit its original category: "+item);
            s.Selected = grant.Row;
            return grant.Slot;
        }
        long Held(GameSession s, int item) => CharStore.GetInventory(s.Selected!).Where(i => i.ItemId == item).Sum(i => i.Count);
        CharStore.BoxView View(GameSession s) => store.CollectBoxes(s.Selected!)!;
        void Send(GameSession s, ushort op, byte[] body)
        {
            ((MemoryStream)s.Stream!).SetLength(0); dispatch(s, op, body).GetAwaiter().GetResult();
        }
        bool Ack(GameSession s, ushort op) => frames(s).Last(f => f.Class == 1 && f.Op == op).Body[0] == 1;
        static byte[] Put(byte group, int slot, int item) => [group, 0, ..BitConverter.GetBytes((ushort)slot), ..BitConverter.GetBytes(item)];
        static byte[] Take(byte group, int item) => [group, ..BitConverter.GetBytes(item)];
        void Selected(GameSession s, byte group)
        {
            Send(s, 1015, [group]);
            check(Ack(s, 1015) && View(s).Selected == group && frames(s).Single(f => f.Class == 1 && f.Op == 1015).Body.SequenceEqual(new byte[] { 1, group }),
                "the original collection selection saves this character's selected theme and releases its native busy state");
        }
        void Projection(GameSession s, byte group)
        {
            var packet = frames(s).Last(f => f.Class == 0 && f.Op == 1018).Body;
            var expected = layout[group].Where(p => p.Item > 0 && View(s).Items.Contains(p.Item)).Select(p => p.Item).ToArray();
            check(packet.Length == 8 + expected.Length * 4 && packet[0] == group && packet[1] == 1 &&
                BitConverter.ToUInt32(packet, 2) == 0 && packet[6] == 1 && packet[7] == expected.Length &&
                expected.Select((item, n) => BitConverter.ToInt32(packet, 8 + n * 4) == item).All(v => v),
                "the current maintained collection mode publishes only occupied original cells in their original order and its declared duration policy");
        }
        void Durable(GameSession s)
        {
            var reopened = new CharStore(cfg, log, output); var row = reopened.FindCharacter(s.Selected!.Id)!;
            check(row.StateJson == s.Selected.StateJson && reopened.CollectBoxes(row)!.Selected == View(s).Selected &&
                reopened.CollectBoxes(row)!.Items.SetEquals(View(s).Items),
                "actual collection contents selection account sharing and item inventory persist in MySQL");
        }
        void Reject(GameSession s, ushort op, byte[] body, string label)
        {
            var before = s.Selected!; var contents = View(s).Items.Order().ToArray(); Send(s, op, body);
            var reopened = new CharStore(cfg, log, output);
            check(!Ack(s, op) && s.Selected!.StateJson == before.StateJson &&
                reopened.FindCharacter(before.Id)!.StateJson == before.StateJson &&
                reopened.CollectBoxes(reopened.FindCharacter(before.Id)!)!.Items.Order().SequenceEqual(contents), label);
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
            if (!child.WaitForExit(20000) || child.ExitCode != 0) throw new InvalidOperationException("Owned collection fault setup failed");
        }
        try
        {
            test("every occupied original collection cell moves one real item in and out with correct personal or account scope", () => {
                for (byte group = 1; group <= CollectBoxCN.Last; group++)
                {
                    // Each group has already returned and conserved all of
                    // its source copies before the next catalog fixture.
                    Seed(a,root=>root["inventory"]=new JsonArray());
                    Selected(a, group); Projection(a, group);
                    int[] items = layout[group].Where(p => p.Item > 0).Select(p => p.Item).ToArray();
                    foreach (int item in items)
                    {
                        int slot = Add(a, item); long held = Held(a, item); Send(a, 1016, Put(group, slot, item));
                        check(Ack(a, 1016) && Held(a, item) == held - 1 && View(a).Items.Contains(item),
                            $"original collection {group}/{item} consumes exactly one actual source and fills its own original grid");
                        Projection(a, group); Reject(a, 1016, Put(group, slot, item), "a duplicate original collection insertion retains the second physical item");
                    }
                    Selected(b, group); Projection(b, group); Selected(foreign, group); Projection(foreign, group);
                    check(items.All(item => View(b).Items.Contains(item) == CollectBoxCN.Shared(group)) &&
                        items.All(item => !View(foreign).Items.Contains(item)),
                        "only the original account-shared themes appear on another same-account character and never on an unrelated account");
                    Durable(a); Durable(b);
                    foreach (int item in items)
                    {
                        long held = Held(a, item); Send(a, 1017, Take(group, item));
                        check(Ack(a, 1017) && Held(a, item) == held + 1 && !View(a).Items.Contains(item),
                            $"original collection {group}/{item} returns exactly one actually stored item");
                        Projection(a, group); Reject(a, 1017, Take(group, item), "the empty original collection cell cannot return its item twice");
                    }
                    check(items.All(item => !View(b).Items.Contains(item)) && items.All(item => Held(a, item) == 2),
                        "all original physical source copies remain conserved after removal and account-shared cells empty for the sibling");
                    observations.Add(new { group, occupied = items.Length, shared = CollectBoxCN.Shared(group) });
                }
                File.WriteAllText(Path.Combine(output, "original-collection-cells.json"), JsonSerializer.Serialize(observations, new JsonSerializerOptions { WriteIndented = true }));
            });
            test("locked wrong-category and mismatched collection inputs preserve both source and selected book", () => {
                const byte group = 12; int item = layout[group].First(p => p.Item > 0).Item; Selected(a, group); int slot = Add(a, item);
                Seed(a, root => root["inventory_locks"] = new JsonObject { [slot.ToString()] = true });
                Reject(a, 1016, Put(group, slot, item), "a locked actual collection source cannot enter the book"); Seed(a, root => root.Remove("inventory_locks"));
                Reject(a, 1016, Put(11, slot, item), "an item cannot enter a different original collection theme");
                Reject(a, 1016, Put(group, slot, 0), "an original empty grid cell cannot become an actual collection item");
                Reject(a, 1016, Put(group, slot, item)[..7], "a truncated original collection request retains its actual source");
                Reject(a, 1018, Put(group, slot, item), "the currently maintained duration policy cannot spend a collection item on an extension");
                Seed(a, root => root["inventory"]!.AsArray().Single(i => i![0]!.GetValue<int>() == slot)![0] = 30);
                Reject(a, 1016, Put(group, 30, item), "a collection source in the equipment category cannot pay an insertion");
                Seed(a, root => root["inventory"]!.AsArray().Single(i => i![0]!.GetValue<int>() == 30)![0] = slot);
                a.Phase = "Dungeon"; Reject(a, 1016, Put(group, slot, item), "a dungeon context cannot rewrite the town collection"); a.Phase = "Town";
            });
            test("a full destination category leaves the original collection item inside its cell", () => {
                const byte group = 3; int item = layout[group].First(p => p.Item > 0).Item; Selected(a, group);
                int slot = Add(a, item); Send(a, 1016, Put(group, slot, item)); check(Ack(a, 1016), "the actual original card is stored before the full-bag return check");
                var original = a.Selected!; var range = CharStore.BagRange(original, item);
                Seed(a, root => {
                    var bag = CharStore.GetInventory(original).Where(i => i.Slot < range.Start || i.Slot > range.End).Select(i => new long[] { i.Slot, i.ItemId, i.Count }).ToList();
                    bag.AddRange(Enumerable.Range(range.Start, range.End - range.Start + 1).Select(n => new long[] { n, 3300, int.MaxValue }));
                    root["inventory"] = JsonSerializer.SerializeToNode(bag);
                });
                Reject(a, 1017, Take(group, item), "a full actual destination category cannot erase the collection card or return a partial item");
                a.Selected = (CharRow)commit.Invoke(store, [a.Selected, original.StateJson])!;
                Send(a, 1017, Take(group, item)); check(Ack(a, 1017) && !View(a).Items.Contains(item), "the same actual collection return succeeds when destination space is restored");
            });
            test("shared collection insertion and removal are atomic across SQL recovery and sibling concurrency", () => {
                const byte group = 12; int item = layout[group].First(p => p.Item > 0).Item; Selected(a, group); Selected(b, group);
                int slot = Add(a, item); byte[] put = Put(group, slot, item);
                Fault("CREATE TRIGGER audit_collect_reject BEFORE UPDATE ON cn100_world FOR EACH ROW SIGNAL SQLSTATE '45000' SET MESSAGE_TEXT='synthetic shared collection failure';");
                try { Reject(a, 1016, put, "last-ledger SQL failure preserves both actual inventory and the account collection cell"); }
                finally { Fault("DROP TRIGGER IF EXISTS audit_collect_reject;"); }
                Send(a, 1016, put); check(Ack(a, 1016) && View(b).Items.Contains(item), "the unchanged actual source retries once into the shared original collection");
                Fault("CREATE TRIGGER audit_collect_reject BEFORE UPDATE ON cn100_world FOR EACH ROW SIGNAL SQLSTATE '45000' SET MESSAGE_TEXT='synthetic shared collection return failure';");
                try { Reject(a, 1017, Take(group, item), "failed actual shared-cell return retains the cell and the original item count"); }
                finally { Fault("DROP TRIGGER IF EXISTS audit_collect_reject;"); }
                Send(a, 1017, Take(group, item)); check(Ack(a, 1017) && !View(b).Items.Contains(item), "the same shared return retries once after SQL recovery");
                int otherSlot = Add(b, item); var one = a.Selected!; var two = b.Selected!; long beforeTotal = Held(a, item) + Held(b, item);
                var first = Task.Run(() => store.ChangeCollectBox(one, 1016, group, slot, item, out _));
                var second = Task.Run(() => store.ChangeCollectBox(two, 1016, group, otherSlot, item, out _)); Task.WaitAll(first, second);
                check(new[] { first.Result, second.Result }.Count(v => v != null) == 1,
                    "two actual sibling sources can fill a shared original collection cell only once");
                a.Selected = store.FindCharacter(one.Id)!; b.Selected = store.FindCharacter(two.Id)!;
                check(Held(a, item) + Held(b, item) == beforeTotal - 1 && View(a).Items.Contains(item) && View(b).Items.Contains(item),
                    "the simultaneous shared insertion consumes exactly one original source across both characters");
                Durable(a); Durable(b);
            });
        }
        finally { foreach (var s in owned) online.TryRemove(s.Selected!.Id, out _); }
    }
}
