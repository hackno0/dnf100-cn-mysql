using System.Diagnostics.CodeAnalysis;
using System.Reflection;
using System.Runtime.ExceptionServices;
using System.Text.Json;
using System.Text.Json.Nodes;
using FreshRoot;

internal static class NativeMailboxCases
{
    // Exercise the existing private journal/recovery methods as-is. The public
    // auction services remain closed; these tests do not enable their UI/protocol.
    private const BindingFlags Instance = BindingFlags.Instance | BindingFlags.NonPublic;
    private const BindingFlags Static = BindingFlags.Static | BindingFlags.NonPublic;
    private static readonly Type MarketType = typeof(GameServer).GetNestedType("AuctionState", BindingFlags.NonPublic)!;
    private static readonly Type ChangeType = typeof(GameServer).GetNestedType("AuctionChange", BindingFlags.NonPublic)!;

    private static object? Call(GameServer? game, string method, params object?[] arguments)
    {
        try { return typeof(GameServer).GetMethod(method, game == null ? Static : Instance)!.Invoke(game, arguments); }
        catch (TargetInvocationException ex) when (ex.InnerException != null)
        { ExceptionDispatchInfo.Capture(ex.InnerException).Throw(); throw; }
    }

    private static object Load(GameServer game)
    {
        var task = (Task)Call(game, "EnsureAuctionStateAsync")!;
        task.GetAwaiter().GetResult();
        return task.GetType().GetProperty("Result")!.GetValue(task)!;
    }
    private static JsonObject View(object market) => JsonSerializer.SerializeToNode(market, MarketType)!.AsObject();
    private static JsonObject Durable(CharStore store) => JsonNode.Parse(store.ReadNativeDocument("auction-mailbox")!)!.AsObject();
    private static object Change(object market, CharRow owner, int count = 1)
    {
        var view = View(market);
        ulong id = view["NextId"]!.GetValue<ulong>();
        long now = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        var next = new JsonObject
        {
            ["Key"] = Guid.NewGuid().ToString(),
            ["Added"] = new JsonObject
            {
                ["NextId"] = id + 1,
                ["BotGoldPool"] = view["BotGoldPool"]!.DeepClone(),
                ["Mails"] = JsonSerializer.SerializeToNode(new[] { new
                {
                    Id = id, ToCharId = owner.Id, ToAccount = owner.AccountId,
                    Sender = "synthetic native test", Title = "native journal test", Body = "synthetic-only",
                    CreatedAt = now, ExpiresAt = now + 86400, Gold = 321, Cera = 0,
                    Items = new[] { new { ItemId = 3300, Count = count, Claimed = false } }
                } })
            }
        };
        return JsonSerializer.Deserialize(next.ToJsonString(), ChangeType)!;
    }
    private static bool Commit(GameServer game, object market, object change, CharStore.AuctionEdit edit) =>
        (bool)Call(game, "CommitAuctionChange", market, change, new[] { edit })!;

    internal static void Run(AppConfig cfg, FileLog log, Func<CharStore> reload,
        Action<string, Action> test, Action<bool, string> check, Action<string> fault)
    {
        var store = reload();
        var game = new GameServer(cfg, store, log);
        var market = Load(game);
        void Check([DoesNotReturnIf(false)] bool condition, string message) => check(condition, message);
        void Reopen()
        {
            store = reload();
            game = new GameServer(cfg, store, log);
            market = Load(game);
        }
        CharRow Row() => store.FindCharacter(1)!;
        int Letters() => View(market)["Mails"]!.AsArray().Count;
        Check((bool)Call(game, "SaveAuctionState", market)!, "initial synthetic shared-mailbox document");

        test("journal prepare failure cannot debit a native wallet", () =>
        {
            var before = Row();
            string mailbox = Durable(store).ToJsonString();
            var change = Change(market, before);
            var edit = CharStore.AuctionWallet(before, -123, 0)!;
            fault("CREATE TRIGGER journal_prepare_reject BEFORE UPDATE ON cn100_documents FOR EACH ROW SIGNAL SQLSTATE '45000' SET MESSAGE_TEXT='synthetic prepare failure'");
            try { Check(!Commit(game, market, change, edit), "prepare rejected"); }
            finally { fault("DROP TRIGGER journal_prepare_reject"); }
            Check(reload().FindCharacter(1)!.StateJson == before.StateJson, "no wallet debit before durable prepare");
            Check(Durable(store).ToJsonString() == mailbox, "existing mailbox retained");
            Check(View(market)["Pending"] == null, "temporary in-memory journal cleared");
        });

        test("failed native debit leaves no delivered letter or partial journal", () =>
        {
            var before = Row();
            int count = Letters();
            var change = Change(market, before);
            fault("CREATE TRIGGER journal_wallet_reject BEFORE UPDATE ON cn100_characters FOR EACH ROW SIGNAL SQLSTATE '45000' SET MESSAGE_TEXT='synthetic wallet failure'");
            try { Check(!Commit(game, market, change, CharStore.AuctionWallet(before, -123, 0)!), "wallet rejected"); }
            finally { fault("DROP TRIGGER journal_wallet_reject"); }
            Reopen();
            Check(Row().StateJson == before.StateJson, "failed wallet rolled back");
            Check(Letters() == count, "unpaid letter absent");
            Check(Durable(store)["Pending"] == null, "unpaid journal cleared");
        });

        test("crash after prepare discards an unpaid native journal", () =>
        {
            var before = Row();
            int count = Letters();
            var pending = View(market);
            pending["Pending"] = JsonSerializer.SerializeToNode(Change(market, before), ChangeType);
            var prepared = JsonSerializer.Deserialize(pending.ToJsonString(), MarketType)!;
            Check((bool)Call(game, "SaveAuctionState", prepared)!, "prepared journal persisted");
            Reopen();
            Check(Row().StateJson == before.StateJson, "unpaid journal never changes assets");
            Check(Letters() == count, "unpaid journal never publishes a letter");
            Check(Durable(store)["Pending"] == null, "recovery removes unpaid journal");
        });

        test("paid native journal recovers once when final mailbox flush fails", () =>
        {
            var before = Row();
            int count = Letters();
            var change = Change(market, before, 2);
            fault("CREATE TRIGGER journal_cleanup_reject BEFORE UPDATE ON cn100_documents FOR EACH ROW BEGIN IF OLD.document_key='auction-mailbox' AND JSON_EXTRACT(OLD.payload,'$.Pending') IS NOT NULL AND JSON_EXTRACT(NEW.payload,'$.Pending') IS NULL THEN SIGNAL SQLSTATE '45000' SET MESSAGE_TEXT='synthetic final mailbox failure'; END IF; END");
            try
            {
                Check(Commit(game, market, change, CharStore.AuctionWallet(before, -123, 0)!), "durable wallet commit accepted");
                Check(Durable(store)["Pending"] != null, "recovery journal remains durable");
                Check(CharStore.GetGold(reload().FindCharacter(1)!) == CharStore.GetGold(before) - 123, "wallet debited once");
            }
            finally { fault("DROP TRIGGER journal_cleanup_reject"); }
            Reopen();
            Check(Letters() == count + 1, "matching journal publishes exactly one letter");
            Check(Durable(store)["Pending"] == null, "recovered mailbox persisted");
            string state = Row().StateJson;
            Reopen();
            Check(Letters() == count + 1 && Row().StateJson == state, "second recovery pays no assets or extra letter");
        });

        test("stale mail headers reconcile with the committed native attachment receipts", () =>
        {
            var letter = View(market)["Mails"]!.AsArray()[^1]!.AsObject();
            ulong id = letter["Id"]!.GetValue<ulong>();
            long created = letter["CreatedAt"]!.GetValue<long>();
            long expires = letter["ExpiresAt"]!.GetValue<long>();
            long now = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
            var before = Row();
            long quantity = CharStore.GetInventory(before).Where(x => x.ItemId == 3300).Sum(x => x.Count);
            var paid = store.ReceiveMail(before, id, created, expires, now,
                [(0, 3300L, 2L, (byte[]?)null)], 321, 0, out _);
            Check(paid != null, "native mail assets and receipt committed");
            Check(CharStore.GetGold(paid) == CharStore.GetGold(before) + 321, "mail wallet amount correct");
            Check(CharStore.GetInventory(paid).Where(x => x.ItemId == 3300).Sum(x => x.Count) == quantity + 2,
                "mail material amount correct");
            Check(Durable(store)["Mails"]!.AsArray()[^1]!["Claimed"]!.GetValue<bool>() == false,
                "simulate crash before mailbox headers are marked");
            Reopen();
            Check((int)Call(null, "AlignInbox", market, Row(), now)! == 1, "stale header reconciled from committed receipts");
            Check(View(market)["Mails"]!.AsArray()[^1]!["Claimed"]!.GetValue<bool>(), "header advanced to claimed");
            Check((bool)Call(game, "SaveAuctionState", market)!, "reconciled header saved");
            Check(store.ReceiveMail(Row(), id, created, expires, now,
                [(0, 3300L, 2L, (byte[]?)null)], 321, 0, out _) == null, "mail attachment and wallet cannot pay twice");
            Check(reload().FindCharacter(1)!.StateJson == paid.StateJson, "repeat leaves all assets unchanged");
        });

        test("native mail storage failure preserves every attachment for retry", () =>
        {
            var before = Row();
            long now = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
            fault("CREATE TRIGGER mail_wallet_reject BEFORE UPDATE ON cn100_characters FOR EACH ROW SIGNAL SQLSTATE '45000' SET MESSAGE_TEXT='synthetic mail failure'");
            try
            {
                Check(store.ReceiveMail(before, 987654, now, now + 86400, now,
                    [(0, 3300L, 3L, (byte[]?)null)], 123, 0, out _) == null, "failed mail reports no success");
            }
            finally { fault("DROP TRIGGER mail_wallet_reject"); }
            Check(Row().StateJson == before.StateJson && reload().FindCharacter(1)!.StateJson == before.StateJson,
                "mail items, wallet and receipts rolled back together");
            var paid = store.ReceiveMail(Row(), 987654, now, now + 86400, now,
                [(0, 3300L, 3L, (byte[]?)null)], 123, 0, out _);
            Check(paid != null && CharStore.GetGold(paid) == CharStore.GetGold(before) + 123,
                "original mail can retry after storage recovery");
            Check(store.ReceiveMail(paid, 987654, now, now + 86400, now,
                [(0, 3300L, 3L, (byte[]?)null)], 123, 0, out _) == null, "successful retry cannot repeat");
        });
    }
}
