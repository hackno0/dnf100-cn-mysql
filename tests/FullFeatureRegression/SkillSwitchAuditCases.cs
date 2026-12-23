using System.Collections.Concurrent;
using System.Diagnostics;
using System.Reflection;
using System.Runtime.ExceptionServices;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using FreshRoot;
using MySqlConnector;

internal static class SkillSwitchAuditCases
{
    internal static void Run(AppConfig cfg, CharStore store, FileLog log, string output, GameServer game,
        ConcurrentDictionary<int, GameSession> online, Action<string, Action> test, Action<bool, string> check,
        Func<GameSession, ushort, byte[], Task> dispatch,
        Func<GameSession, List<(byte Class, ushort Op, byte[] Body)>> frames)
    {
        var commit = typeof(CharStore).GetMethod("CommitCharacterState", BindingFlags.NonPublic | BindingFlags.Instance,
            null, [typeof(CharRow), typeof(string)], null)!;
        var serialized = typeof(GameServer).GetMethod("DispatchAsync", BindingFlags.NonPublic | BindingFlags.Instance)!;
        var publish = typeof(GameServer).GetMethod("SendSwitchInventoryAsync", BindingFlags.NonPublic | BindingFlags.Instance)!;
        GameSession s = null!; var owned = new List<int>(); var observations = new List<object>();
        string table = File.ReadAllText("100CN/02-开发源码/精灵的诗歌/src/FreshRoot/SkillSwitchCN.Pvf.cs");
        var supported = Regex.Matches(table, @"\((\d+),(\d+)\) => skill is ([\d or]+),")
            .SelectMany(m => Regex.Matches(m.Groups[3].Value, @"\d+").Select(n =>
                (Job: int.Parse(m.Groups[1].Value), Branch: int.Parse(m.Groups[2].Value), Skill: ushort.Parse(n.Value)))).ToArray();
        void Seed(Action<JsonObject> edit)
        {
            var root = JsonNode.Parse(s.Selected!.StateJson)!.AsObject(); edit(root);
            s.Selected = (CharRow)commit.Invoke(store, [s.Selected, root.ToJsonString()])!;
        }
        void Fixture(int job = 0, int branch = 1)
        {
            if (s != null) online.TryRemove(s.Selected!.Id, out _);
            string suffix = Guid.NewGuid().ToString("N")[..8], account = "switch" + suffix;
            store.CreateAccount(account, "synthetic-original-buff-registration");
            var row = store.CreateCharacter(account, "换" + suffix, job, 0, 0)!;
            row = store.SetLevel(account, row.Id, 100)!;
            s = new GameSession { Authed = true, Account = account, Selected = row, Roster = store.ListCharacters(account),
                Stream = new MemoryStream(), Phase = "Town", Town = 38, Area = 1, GamePort = 10019 };
            online.TryAdd(row.Id, s); owned.Add(row.Id);
            Seed(root => { root["grow_type"] = branch; root["skills"] = JsonSerializer.SerializeToNode(SkillBranches.Initial((byte)branch, 100, job)); root["sp_spent"] = 0; });
        }
        void Send(ushort op, byte[] body)
        {
            ((MemoryStream)s.Stream!).SetLength(0);
            try { ((Task)serialized.Invoke(game, [s.Stream, s, "synthetic-switch-audit", op, body])!).GetAwaiter().GetResult(); }
            catch (TargetInvocationException e) when (e.InnerException != null) { ExceptionDispatchInfo.Capture(e.InnerException).Throw(); }
        }
        bool Ack(ushort op) => frames(s).Last(f => f.Class == 1 && f.Op == op).Body[0] == 1;
        void Learn(ushort id, int required = 1)
        {
            if (CharStore.GetSkills(s.Selected!).GetValueOrDefault(id).Level >= required) return;
            var def = SkillBranches.Get(s.Selected!.Job, id, CharStore.GetGrowType(s.Selected))
                ?? throw new InvalidOperationException("Original supported buff skill has no native definition: " + id);
            for (int n = 0; n + 1 < def.Prereq.Length; n += 2) Learn((ushort)def.Prereq[n], def.Prereq[n + 1]);
            for (int step = 0; step < 100 && CharStore.GetSkills(s.Selected!).GetValueOrDefault(id).Level < required; step++)
            {
                int before = CharStore.GetSkills(s.Selected!).GetValueOrDefault(id).Level;
                Send(29, [0, 1, ..BitConverter.GetBytes(id), 0, 1, 0]);
                check(Ack(29) && CharStore.GetSkills(s.Selected!).GetValueOrDefault(id).Level == before + 1,
                    "the actual supported buff or prerequisite is learned through its original paid native rank");
            }
        }
        static byte[] Register(ushort skill, byte target = 38, byte list = 49, ushort slot = ushort.MaxValue) =>
            [..BitConverter.GetBytes(skill), target, list, ..BitConverter.GetBytes(slot)];
        static byte[] Move(byte fromList, int from, uint item, byte toList, int to, uint other = uint.MaxValue) =>
            [fromList, ..BitConverter.GetBytes((ushort)from), ..BitConverter.GetBytes(item), ..BitConverter.GetBytes(1u),
                toList, ..BitConverter.GetBytes((ushort)to), ..BitConverter.GetBytes(other), ..BitConverter.GetBytes(0u), ..BitConverter.GetBytes(0u), 0, 0];
        int Add(long item)
        {
            var result = store.AddInventoryItem(s.Account!, s.Selected!.Id, item, 1); s.Selected = result.Row!; return result.Slot;
        }
        void Select(ushort skill)
        {
            Learn(skill); Send(1421, Register(skill));
            check(Ack(1421) && store.ActiveSwitch(s.Selected!).Skill == skill, "native buff selection saves the original learned own-profession skill");
        }
        void Position(byte target, byte list, ushort slot, long item)
        {
            check(store.ActiveSwitch(s.Selected!).Parts.Any(p => p.Target == target && p.List == list && p.Slot == slot && p.Item == item),
                "the active original buff reference follows the actual selected item position");
            byte[] expected = [1, 1, target, list, ..BitConverter.GetBytes(slot)];
            check(frames(s).Any(f => f.Class == 0 && f.Op == 1360 && f.Body.SequenceEqual(expected)),
                "the complete native dispatcher publishes the exact one-part buff position delta");
        }
        void Reject(byte[] body, string label)
        {
            var before = s.Selected!; Send(1421, body);
            check(!Ack(1421) && s.Selected!.StateJson == before.StateJson &&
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
            if (!child.WaitForExit(20000) || child.ExitCode != 0) throw new InvalidOperationException("Owned buff-registration fault setup failed");
        }
        try
        {
            test("every original supported profession and buff skill selects learned ranks and registers its own actual weapon", () => {
                check(supported.Select(p => (p.Job, p.Branch)).Distinct().Count() == 63, "all63 original buff-support profession profiles are selected");
                foreach (var p in supported)
                {
                    Fixture(p.Job, p.Branch); Select(p.Skill); var weapon = CharStore.GetEquipment(s.Selected!).Single(e => e.EquipSlot == 11);
                    byte actor = (byte)CharStore.ActorSlotForEquipSlot(11);
                    Send(1421, Register(p.Skill, actor, 3, actor));
                    check(Ack(1421) && store.ActiveSwitch(s.Selected!).Parts is [{ List: 3 } part] && part.Item == weapon.ItemId,
                        $"original buff profile {p.Job}/{p.Branch}/{p.Skill} registers only its actual worn weapon");
                    check(new CharStore(cfg, log, output).FindCharacter(s.Selected!.Id)!.StateJson == s.Selected.StateJson,
                        "the complete original own-profession buff registration persists after MySQL reopen");
                    Send(1421, Register(0)); check(Ack(1421) && store.ActiveSwitch(s.Selected!).Skill == 0 &&
                        store.ActiveSwitch(s.Selected!).Parts.Length == 1, "the original toggle clears skill selection without destroying its registered item");
                    observations.Add(new { p.Job, p.Branch, p.Skill, weapon.ItemId });
                }
                File.WriteAllText(Path.Combine(output, "original-buff-profiles.json"), JsonSerializer.Serialize(observations, new JsonSerializerOptions { WriteIndented = true }));
            });
            test("a registered actual weapon follows bag moves wear and return with native deltas", () => {
                Fixture(); Select(38); uint weapon = CharStore.GetEquipment(s.Selected!).Single(e => e.EquipSlot == 11).ItemId;
                int bag = Add(weapon);
                Seed(root => root["equipment_craft"] = new JsonObject {
                    [bag.ToString()] = JsonSerializer.SerializeToNode(new CharStore.CraftState(weapon, Quality: 111)),
                    [(65536 + 11).ToString()] = JsonSerializer.SerializeToNode(new CharStore.CraftState(weapon, Quality: 222)) });
                Send(1421, Register(38, 12, 0, (ushort)bag)); check(Ack(1421), "a real second physical weapon can register from its actual bag slot");
                Send(19, Move(0, bag, weapon, 0, 30)); check(Ack(19), "the registered actual weapon moves through the original native bag command"); Position(12, 0, 30, weapon);
                Send(19, Move(0, 30, weapon, 3, 12, weapon)); check(Ack(19), "the registered actual weapon can replace an identical-template worn copy"); Position(12, 3, 12, weapon);
                check(CharStore.GetCraftState(s.Selected!)[65536 + 11].Quality == 111 && CharStore.GetCraftState(s.Selected!)[30].Quality == 222,
                    "buff references follow the physically selected same-template copy while each original quality stays independent");
                Send(19, Move(3, 12, weapon, 0, 30, weapon)); check(Ack(19), "the actual registered worn copy can return to its original bag position"); Position(12, 0, 30, weapon);
            });
            test("native sorting preserves the registered physical copy among identical weapon templates", () => {
                Fixture(); Select(38);
                Seed(root => {
                    root["inventory"] = new JsonArray(new JsonArray(9, 100160672, 1), new JsonArray(13, 101011020, 1), new JsonArray(15, 101011020, 1));
                    root["equipment_craft"] = new JsonObject {
                        ["9"] = JsonSerializer.SerializeToNode(new CharStore.CraftState(100160672, Quality: 333)),
                        ["13"] = JsonSerializer.SerializeToNode(new CharStore.CraftState(101011020, Quality: 111)),
                        ["15"] = JsonSerializer.SerializeToNode(new CharStore.CraftState(101011020, Quality: 222)) };
                });
                Send(1421, Register(38, 12, 0, 15)); check(Ack(1421), "the second physical same-template copy registers before native sorting");
                Send(20, [6, 0, 0, 0, 16, 0, 24, 1, 32, 0]); check(Ack(20), "the actual original native equipment sort succeeds");
                int destination = CharStore.GetCraftState(s.Selected!).Single(p => p.Value.Quality == 222).Key;
                check(destination != 15 && CharStore.GetInventory(s.Selected!).Any(i => i.Slot == destination && i.ItemId == 101011020),
                    "native sorting moved the originally registered physical copy and its own quality together");
                Position(12, 0, (ushort)destination, 101011020);
                var before = s.Selected!;
                Send(20, [6, 0, 0, 0, 16, 0, 24, 1, 32, 0]);
                check(Ack(20) && s.Selected!.StateJson == before.StateJson &&
                    new CharStore(cfg, log, output).FindCharacter(before.Id)!.StateJson == before.StateJson,
                    "a repeated stable native sort preserves the same saved physical buff reference without new changes");
            });
            test("native sorting stores registration equipment and metadata together across SQL failure and recovery", () => {
                Fixture(); Select(38);
                Seed(root => {
                    root["inventory"] = new JsonArray(new JsonArray(9, 100160672, 1), new JsonArray(13, 101011020, 1));
                    root["equipment_craft"] = new JsonObject {
                        ["9"] = JsonSerializer.SerializeToNode(new CharStore.CraftState(100160672, Quality: 333)),
                        ["13"] = JsonSerializer.SerializeToNode(new CharStore.CraftState(101011020, Quality: 111)) };
                });
                Send(1421, Register(38, 12, 0, 13)); check(Ack(1421), "the weapon registers before an overlapping native sort");
                Send(1421, Register(38, 15, 0, 9)); check(Ack(1421), "the real shoulder registers at a position the sorted weapon will occupy");
                var before = s.Selected!; byte[] sort = [6, 0, 0, 0, 16, 0, 24, 1, 32, 0];
                Fault("CREATE TRIGGER audit_buff_sort_reject BEFORE UPDATE ON cn100_world FOR EACH ROW SIGNAL SQLSTATE '45000' SET MESSAGE_TEXT='synthetic buff-sort failure';");
                try {
                    Send(20, sort); check(!Ack(20) && s.Selected!.StateJson == before.StateJson &&
                        new CharStore(cfg, log, output).FindCharacter(before.Id)!.StateJson == before.StateJson,
                        "last-ledger SQL failure preserves both unsorted instances and both original buff references");
                }
                finally { Fault("DROP TRIGGER IF EXISTS audit_buff_sort_reject;"); }
                Send(20, sort);
                var parts = store.ActiveSwitch(s.Selected!).Parts;
                check(Ack(20) && parts.Any(p => p.Target == 12 && p.List == 0 && p.Slot == 9 && p.Item == 101011020) &&
                    parts.Any(p => p.Target == 15 && p.List == 0 && p.Slot == 10 && p.Item == 100160672),
                    "the recovered overlapping sort maps both original references once without swapping either identity twice");
                check(frames(s).Any(f => f.Op == 1360 && f.Body.SequenceEqual(new byte[] { 2, 1, 12, 0, 9, 0, 1, 15, 0, 10, 0 })) &&
                    new CharStore(cfg, log, output).FindCharacter(before.Id)!.StateJson == s.Selected.StateJson,
                    "both actual sorted buff positions publish in one exact native delta and persist with the same equipment");
            });
            test("resetting and relearning an original buff disables and restores its existing physical registration", () => {
                Fixture(); Select(38); int bag = Add(101011021);
                Send(1421, Register(38, 12, 0, (ushort)bag)); check(Ack(1421), "the actual learned buff registers its own physical weapon before reset");
                var recorded = SkillSwitchCN.Read(s.Selected!)!;
                Send(483, [0, 0]);
                check(Ack(483) && store.ActiveSwitch(s.Selected!).Skill == 0 && SkillSwitchCN.Read(s.Selected!)!.Skill == 38 &&
                    SkillSwitchCN.Read(s.Selected!)!.Parts.SequenceEqual(recorded.Parts) &&
                    frames(s).Any(f => f.Op == 1361 && BitConverter.ToUInt16(f.Body, 0) == 0),
                    "the original native skill reset disables the selected buff and preserves its recorded physical items");
                Learn(38);
                check(store.ActiveSwitch(s.Selected!).Skill == 38 && store.ActiveSwitch(s.Selected!).Parts.SequenceEqual(recorded.Parts) &&
                    frames(s).Any(f => f.Op == 1361 && BitConverter.ToUInt16(f.Body, 0) == 38),
                    "actually relearning the original buff restores its saved skill and physical registration with a native full refresh");
            });
            test("original avatar and serial-bearing pet registrations follow their independent native inventories", () => {
                Fixture(); Select(38);
                var lazy = typeof(AvatarCraftCatalog).GetField("Data", BindingFlags.NonPublic | BindingFlags.Static)!.GetValue(null)!;
                var catalog = lazy.GetType().GetProperty("Value")!.GetValue(lazy)!;
                var entries = (Dictionary<long, AvatarCraftCatalog.Entry>)catalog.GetType().GetProperty("Entries")!.GetValue(catalog)!;
                long avatar = entries.First(p => p.Value.Part == 0 && AvatarCraftCatalog.Find(0, p.Key) != null && AvatarOptionRules.CanWear(s.Selected!, p.Key, 0)).Key;
                var forms = (Dictionary<uint, PetProgress.Form>)typeof(PetProgress).GetField("Forms", BindingFlags.NonPublic | BindingFlags.Static)!.GetValue(null)!;
                uint pet = forms.First(p => !p.Value.Egg && p.Value.Start > 0 && !ModCatalog.Data.Pets.ContainsKey(p.Key)).Key;
                long now = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
                Seed(root => { root["avatar_inventory"] = new JsonArray(new JsonArray(0, avatar, 3, now, 1, 0));
                    root["pet_inventory"] = JsonSerializer.SerializeToNode(new[] { PetProgress.New(0, pet, 10001) }); });
                Send(1421, Register(38, 0, 1, 0)); check(Ack(1421), "one original own-job hat registers with its actual period and identity");
                Send(1421, Register(38, 26, 7, 0)); check(Ack(1421), "one original matured pet registers with its actual independent serial");
                Send(19, Move(1, 0, (uint)avatar, 1, 2)); check(Ack(19), "the actual registered outfit moves through its native avatar bag"); Position(0, 1, 2, avatar);
                Send(19, Move(7, 0, pet, 7, 2)); check(Ack(19), "the actual registered pet moves through its native creature bag"); Position(26, 7, 2, pet);
                Send(19, Move(7, 2, pet, 3, 26)); check(Ack(19), "the actual registered pet can be worn through its original native slot"); Position(26, 3, 26, pet);
                check(store.ActiveSwitch(s.Selected!).Parts.Single(p => p.Target == 26).Mark == 10001,
                    "the pet buff registration retains its original serial while its real location changes");
                ((MemoryStream)s.Stream!).SetLength(0); ((Task)publish.Invoke(game, [s.Stream, s, "audit-buff-original-projection"])!).GetAwaiter().GetResult();
                check(frames(s).Single(f => f.Op == 1361).Body is { Length: 13 } body && BitConverter.ToUInt16(body, 0) == 38 && body[2] == 2,
                    "the native saved buff view contains the original skill and both independent avatar and pet references");
            });
            test("consuming a registered equipment instance retires its reference and publishes the native removal", () => {
                Fixture(); Select(38); int bag = Add(101011021);
                Send(1421, Register(38, 12, 0, (ushort)bag)); check(Ack(1421), "the actual disassembly source first registers through the original buff window");
                s.Town = 40; s.Area = 1;
                Send(26, [0, 255, 255, ..BitConverter.GetBytes(11u), 1, ..BitConverter.GetBytes((ushort)bag)]);
                check(Ack(26) && !CharStore.GetInventory(s.Selected!).Any(i => i.Slot == bag && i.ItemId == 101011021) &&
                    store.ActiveSwitch(s.Selected!).Parts.Length == 0, "native disassembly removes both the actual source instance and its active buff reference");
                check(frames(s).Any(f => f.Op == 1360 && f.Body.SequenceEqual(new byte[] { 1, 0, 12, 49, 255, 255 })),
                    "the complete native dispatcher publishes removal of the consumed original buff source");
                check(SkillSwitchCN.Read(s.Selected!)!.Parts.Length == 0,
                    "the consumed physical equipment retires its durable buff reference rather than only hiding it");
                int replacement = Add(101011021);
                check(replacement == bag && store.ActiveSwitch(s.Selected!).Parts.Length == 0,
                    "a newly received same-template weapon at the former slot cannot inherit a destroyed physical copy's buff registration");
            });
            test("storing and selling an actual registered equipment instance cannot register a later same-template copy", () => {
                Fixture(); Select(38); int bag = Add(101011021);
                Send(1421, Register(38, 12, 0, (ushort)bag)); check(Ack(1421), "the actual warehouse source first registers in its original buff slot");
                var before = s.Selected!; byte[] deposit = Move(0, bag, 101011021, 2, 0);
                Fault("CREATE TRIGGER audit_buff_cargo_reject BEFORE UPDATE ON cn100_world FOR EACH ROW SIGNAL SQLSTATE '45000' SET MESSAGE_TEXT='synthetic registered cargo failure';");
                try { Send(19, deposit); check(!Ack(19) && s.Selected!.StateJson == before.StateJson &&
                    new CharStore(cfg, log, output).FindCharacter(before.Id)!.StateJson == before.StateJson,
                    "failed original cargo persistence retains both the real equipped-source location and its saved buff reference"); }
                finally { Fault("DROP TRIGGER IF EXISTS audit_buff_cargo_reject;"); }
                Send(19, deposit);
                check(Ack(19) && CharStore.GetPersonalCargo(s.Selected!).Any(i => i.Slot == 0 && i.ItemId == 101011021) &&
                    SkillSwitchCN.Read(s.Selected!)!.Parts.Length == 0 && frames(s).Any(f => f.Op == 1360 &&
                        f.Body.SequenceEqual(new byte[] { 1, 0, 12, 49, 255, 255 })),
                    "original personal-cargo deposit retires the actual bag registration and publishes its exact native removal");
                int replacement = Add(101011021);
                check(replacement == bag && store.ActiveSwitch(s.Selected!).Parts.Length == 0,
                    "a new same-template copy cannot take the stored physical source's previous buff registration");
                Send(19, Move(2, 0, 101011021, 0, 30));
                check(Ack(19) && store.ActiveSwitch(s.Selected!).Parts.Length == 0 &&
                    CharStore.GetInventory(s.Selected!).Count(i => i.ItemId == 101011021) == 2,
                    "withdrawing the actual stored source preserves both copies and does not silently register either one");
                Send(1421, Register(38, 12, 0, (ushort)replacement)); check(Ack(1421), "the replacement can explicitly register through its original native buff dialog");
                s.Town = 40; s.Area = 2;
                using var memory = new MemoryStream(); using var writer = new BinaryWriter(memory);
                writer.Write(new byte[8]); writer.Write((byte)1); writer.Write((byte)0); writer.Write((ushort)replacement);
                writer.Write(1u); writer.Write((uint)(replacement + 1) * 2); Send(22, memory.ToArray());
                check(Ack(22) && SkillSwitchCN.Read(s.Selected!)!.Parts.Length == 0,
                    "the original NPC sale retires the sold physical source's saved buff reference");
                int later = Add(101011021);
                check(later == replacement && store.ActiveSwitch(s.Selected!).Parts.Length == 0 &&
                    new CharStore(cfg, log, output).FindCharacter(before.Id)!.StateJson == s.Selected.StateJson,
                    "another newly received copy cannot revive the sold source's reference after MySQL reopen");
            });
            test("unsupported buff forms and failed storage keep original registration and learn no skill", () => {
                Fixture(); Learn(38); Reject(Register(ushort.MaxValue), "an undeclared skill cannot become a buff registration");
                Reject(Register(38, 12, 0, 9), "a missing actual bag item cannot create a buff reference");
                s.Phase = "Dungeon"; Reject(Register(38), "a dungeon session cannot rewrite town buff registration"); s.Phase = "Town";
                Fault("CREATE TRIGGER audit_buff_reject BEFORE UPDATE ON cn100_world FOR EACH ROW SIGNAL SQLSTATE '45000' SET MESSAGE_TEXT='synthetic buff registration failure';");
                try { Reject(Register(38), "last-ledger SQL failure retains the entire original skill and item state"); }
                finally { Fault("DROP TRIGGER IF EXISTS audit_buff_reject;"); }
                Send(1421, Register(38)); check(Ack(1421) && store.ActiveSwitch(s.Selected!).Skill == 38, "the unchanged original buff form retries after storage recovery");
                Send(1421, Register(0)); var before = s.Selected!;
                var tasks = Enumerable.Range(0, 2).Select(n => Task.Run(() => store.SetSwitch(before, 38, 38, 49, ushort.MaxValue, out _))).ToArray();
                Task.WaitAll(tasks); check(tasks.Count(t => t.Result != null) == 1, "one actual pre-selection snapshot accepts one concurrent saved buff selection");
                s.Selected = store.FindCharacter(before.Id)!;
                check(store.ActiveSwitch(s.Selected).Skill == 38 && new CharStore(cfg, log, output).FindCharacter(before.Id)!.StateJson == s.Selected.StateJson,
                    "the simultaneous selection preserves the exact durable original skill registration");
            });
        }
        finally { foreach (int id in owned) online.TryRemove(id, out _); }
    }
}
