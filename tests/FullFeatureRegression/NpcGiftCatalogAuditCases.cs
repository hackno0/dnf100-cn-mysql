using System.Collections.Concurrent;
using System.Diagnostics;
using System.Reflection;
using System.Text.Json;
using System.Text.Json.Nodes;
using FreshRoot;
using MySqlConnector;

internal static class NpcGiftCatalogAuditCases
{
    internal static void Run(AppConfig cfg, CharStore store, FileLog log, string output, GameServer game,
        ConcurrentDictionary<int, GameSession> online, Action<string, Action> test, Action<bool, string> check,
        Func<GameSession, ushort, byte[], Task> dispatch,
        Func<GameSession, List<(byte Class, ushort Op, byte[] Body)>> frames)
    {
        string suffix = Guid.NewGuid().ToString("N")[..8], account = "giftcatalog" + suffix;
        store.CreateAccount(account, "synthetic-original-npc-gift-catalog");
        var row = store.CreateCharacter(account, "赠" + suffix, 0, 0, 0)!; row = store.SetLevel(account, row.Id, 100)!;
        var s = new GameSession { Authed = true, Account = account, Selected = row, Stream = new MemoryStream(),
            Phase = "Town", Town = 38, Area = 0, GamePort = 10019 }; online.TryAdd(row.Id, s);
        var leaders = (Dictionary<int, NpcFavorCN.Leader>)typeof(NpcFavorCN).GetField("Leaders", BindingFlags.NonPublic | BindingFlags.Static)!.GetValue(null)!;
        var aliases = (Dictionary<int, (int Owner, (uint Town, uint Area)[] Locations)>)typeof(NpcFavorCN).GetField("Shared", BindingFlags.NonPublic | BindingFlags.Static)!.GetValue(null)!;
        var gifts = (Dictionary<(int Npc, long Item), NpcFavorCN.Gift>)typeof(NpcFavorCN).GetField("Gifts", BindingFlags.NonPublic | BindingFlags.Static)!.GetValue(null)!;
        var commit = typeof(CharStore).GetMethod("CommitCharacterState", BindingFlags.NonPublic | BindingFlags.Instance,
            null, [typeof(CharRow), typeof(string)], null)!;
        var observations = new List<object>(); var aliasObservations = new List<object>();
        void Seed(Action<JsonObject> edit)
        {
            var root = JsonNode.Parse(s.Selected!.StateJson)!.AsObject(); edit(root);
            s.Selected = (CharRow)commit.Invoke(store, [s.Selected, root.ToJsonString()])!;
        }
        int Prepare(int owner, long item, (uint Town, uint Area)? location = null)
        {
            Seed(root => { root["inventory"] = new JsonArray(); root["npc_favor_cn"] = new JsonObject();
                foreach (string key in new[] { "inventory_locks", "equipment_craft", "change_ability", "unsealed", "sort_lock" }) root.Remove(key); });
            var gift = NpcFavorCN.Offer(owner, item)!;
            int count = item == 100340298 ? 1 : 2 * gift.Cost;
            var added = store.AddInventoryItem(account, row.Id, item, count);
            if (added.Row == null) throw new InvalidOperationException("Original controlled NPC gift does not fit its actual category: " + item);
            s.Selected = added.Row; var place = location ?? leaders[owner].Locations[0]; s.Town = place.Town; s.Area = place.Area;
            s.Phase = "Town"; return added.Slot;
        }
        void Send(byte[] body)
        {
            ((MemoryStream)s.Stream!).SetLength(0); dispatch(s, 806, body).GetAwaiter().GetResult();
        }
        static byte[] Gift(int npc, int slot, bool cube = false) => [cube ? (byte)0 : (byte)2,
            ..BitConverter.GetBytes(npc), cube ? (byte)36 : (byte)0, ..BitConverter.GetBytes((ushort)slot)];
        static byte[] Color(int npc, byte slot, byte color) => [1, ..BitConverter.GetBytes(npc), 1, slot, color];
        bool Ack() => frames(s).Last(f => f.Class == 1 && f.Op == 806).Body[0] == 1;
        long Held(long item) => CharStore.GetInventory(s.Selected!).Where(i => i.ItemId == item).Sum(i => i.Count);
        void Reject(byte[] body, string label)
        {
            var before = s.Selected!; Send(body);
            check(!Ack() && s.Selected!.StateJson == before.StateJson && new CharStore(cfg, log, output).FindCharacter(row.Id)!.StateJson == before.StateJson, label);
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
            if (!child.WaitForExit(20000) || child.ExitCode != 0) throw new InvalidOperationException("Owned NPC-gift fault setup failed");
        }
        try
        {
            test("all original NPC gift rules charge their exact original source and publish their declared score interval", () => {
                foreach (var (owner, rule) in leaders.Where(p => !NpcFavorCN.Banned(s.Selected!, p.Key)))
                foreach (long item in gifts.Keys.Where(k => k.Npc == -1 || k.Npc == owner).Select(k => k.Item).Distinct())
                {
                    var gift = NpcFavorCN.Offer(owner, item)!; int slot = Prepare(owner, item);
                    long before = Held(item); bool cube = CharStore.FixedCubeSlot(item) is >= 363 and <= 368;
                    Send(Gift(owner, slot, cube)); var relationship = CharStore.NpcRelationships(s.Selected!).Single(r => r.Npc == owner);
                    check(Ack() && Held(item) == before - gift.Cost && relationship.Sent == 1 &&
                        relationship.Points >= gift.Min && relationship.Points <= gift.Max,
                        $"original NPC gift {owner}/{item} consumes the real declared quantity and grants only its original point interval");
                    var body = frames(s).Last(f => f.Class == 1 && f.Op == 806).Body;
                    check(body.Length == 13 && body[1] == (cube ? 0 : 2) && BitConverter.ToInt32(body, 2) == owner &&
                        BitConverter.ToUInt16(body, 6) == relationship.Points && BitConverter.ToInt32(body, 8) == relationship.Points && body[12] == 1,
                        "the actual original gift confirmation names the owning NPC exact delta final score and daily use");
                    check(new CharStore(cfg, log, output).FindCharacter(row.Id)!.StateJson == s.Selected.StateJson,
                        "the entire original gift inventory relationship and challenge commit persist in MySQL");
                    observations.Add(new { owner, item, cost = gift.Cost, relationship.Points, cube });
                }
                File.WriteAllText(Path.Combine(output, "original-npc-gift-rules.json"), JsonSerializer.Serialize(observations, new JsonSerializerOptions { WriteIndented = true }));
            });
            test("all original town-phase aliases share their actual owner relationship and daily counter", () => {
                foreach (var (alias, info) in aliases.Where(p => !NpcFavorCN.Banned(s.Selected!, p.Value.Owner)))
                foreach (var place in info.Locations)
                {
                    int slot = Prepare(info.Owner, 10157249, place); Send(Gift(alias, slot));
                    check(Ack() && CharStore.NpcRelationships(s.Selected!) is [{ Points: 100, Sent: 1 } relation] && relation.Npc == info.Owner,
                        $"original NPC alias {alias}/{place.Town}/{place.Area} credits only owner {info.Owner}");
                    var original = s.Selected!; var root = JsonNode.Parse(original.StateJson)!.AsObject();
                    root["npc_favor_cn"]![info.Owner.ToString()]!["sent"] = 4;
                    s.Selected = (CharRow)commit.Invoke(store, [original, root.ToJsonString()])!; Send(Gift(alias, slot));
                    check(Ack() && CharStore.NpcRelationships(s.Selected!).Single().Sent == 5,
                        "the actual alias uses its owner's last allowed daily gift exactly once");
                    var ownerPlace = leaders[info.Owner].Locations[0]; s.Town = ownerPlace.Town; s.Area = ownerPlace.Area;
                    Reject(Gift(info.Owner, slot), "the owning NPC cannot take a sixth daily gift after its town-phase alias used the last charge");
                    aliasObservations.Add(new { alias, info.Owner, place.Town, place.Area });
                }
                File.WriteAllText(Path.Combine(output, "original-npc-gift-aliases.json"), JsonSerializer.Serialize(aliasObservations, new JsonSerializerOptions { WriteIndented = true }));
            });
            test("native intimacy palette changes each declared position without changing score or unrelated colors", () => {
                Prepare(1, 10157249); Send(Gift(1, CharStore.GetInventory(s.Selected!).Single(i => i.ItemId == 10157249).Slot));
                Seed(root => { root["npc_favor_cn"]!["1"]!["points"] = 30000; root["npc_favor_cn"]!["1"]!["colors"] = new JsonArray(1, 2, 3, 4); });
                for (byte slot = 0; slot < 4; slot++) for (byte color = 0; color < 48; color++)
                {
                    var before = CharStore.NpcRelationships(s.Selected!).Single(); var expected = before.Colors.ToArray(); expected[slot] = color;
                    Send(Color(1, slot, color)); var after = CharStore.NpcRelationships(s.Selected!).Single();
                    check(Ack() && after.Points == before.Points && after.Sent == before.Sent && after.Colors.SequenceEqual(expected),
                        "each actual native palette operation changes only its selected declared position and preserves the relationship");
                }
                Reject(Color(1, 0, 48), "an undeclared original palette color cannot partially alter appearance");
                Reject(Color(1, 4, 1), "a nonexistent original palette position cannot alter appearance");
                s.Town = 40; Reject(Color(1, 0, 0), "an unrelated town cannot rewrite the original NPC's intimacy appearance");
            });
            test("gift and palette SQL failures retry exact sources and same-character gift races commit once", () => {
                int slot = Prepare(1, 10157249); byte[] gift = Gift(1, slot);
                Fault("CREATE TRIGGER audit_npc_gift_reject BEFORE UPDATE ON cn100_world FOR EACH ROW SIGNAL SQLSTATE '45000' SET MESSAGE_TEXT='synthetic actual NPC gift failure';");
                try { Reject(gift, "last-ledger SQL failure retains the actual gift relationship and challenge state"); }
                finally { Fault("DROP TRIGGER IF EXISTS audit_npc_gift_reject;"); }
                Send(gift); check(Ack() && Held(10157249) == 1 && CharStore.NpcRelationships(s.Selected!).Single().Points == 100,
                    "the unchanged original gift retries once after durable storage recovery");
                Seed(root => root["npc_favor_cn"]!["1"]!["points"] = 30000);
                Fault("CREATE TRIGGER audit_npc_gift_reject BEFORE UPDATE ON cn100_world FOR EACH ROW SIGNAL SQLSTATE '45000' SET MESSAGE_TEXT='synthetic actual NPC palette failure';");
                try { Reject(Color(1, 0, 7), "failed original palette persistence retains every score count and color"); }
                finally { Fault("DROP TRIGGER IF EXISTS audit_npc_gift_reject;"); }
                Send(Color(1, 0, 7)); check(Ack() && CharStore.NpcRelationships(s.Selected!).Single().Colors[0] == 7,
                    "the same original intimacy palette form retries after SQL recovery");
                slot = Prepare(1, 10157249); var before = s.Selected!; ushort sourceSlot = (ushort)slot;
                var tasks = Enumerable.Range(0, 2).Select(n => Task.Run(() => store.GiveNpcGift(before, 38, 0, 1, 0, sourceSlot, out _, out _))).ToArray();
                Task.WaitAll(tasks); check(tasks.Count(t => t.Result != null) == 1, "two requests from one exact gift snapshot spend the real source once");
                s.Selected = store.FindCharacter(row.Id)!;
                check(Held(10157249) == 1 && CharStore.NpcRelationships(s.Selected!).Single() is { Points: 100, Sent: 1 } &&
                    new CharStore(cfg, log, output).FindCharacter(row.Id)!.StateJson == s.Selected.StateJson,
                    "the simultaneous original gift retains one durable real item debit and one relationship increment");
            });
        }
        finally { online.TryRemove(row.Id, out _); }
    }
}
