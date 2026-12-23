#nullable enable
using System;
using System.Collections.Generic;
using System.Data;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using MySqlConnector;

namespace FreshRoot;

// Preserve 100CN's native state model. The head, accounts and characters commit
// together; a failed or stale write never falls back to a local save.
internal sealed partial class MySqlNativeStorage
{
    private sealed record Account(string Id, int Ordinal, string Json);
    private sealed record Character(int Id, string AccountId, int Slot, string Name, int Ordinal, string Json);
    private sealed record Snapshot(string Globals, Dictionary<string, Account> Accounts, Dictionary<int, Character> Characters);
    private readonly string connectionString;
    private readonly Dictionary<string, long> documentVersions = new(StringComparer.Ordinal);
    private readonly object gate = new();
    private Snapshot baseline;
    private long revision;
    internal byte[] CommittedSnapshot { get; private set; }
    internal long WorldRevision => revision;

    internal static string Connection(AppConfig cfg)
    {
        string key = cfg.MySql?.ConnectionStringEnvironment ?? "CN100_MYSQL_CONNECTION";
        string? value = Environment.GetEnvironmentVariable(key);
        if (string.IsNullOrWhiteSpace(value))
            throw new InvalidOperationException($"缺少 MySQL 环境变量 {key}，未读取或创建本地玩家存档。");
        var options = new MySqlConnectionStringBuilder(value);
        if (string.IsNullOrWhiteSpace(options.Database) || string.IsNullOrWhiteSpace(options.UserID))
            throw new InvalidOperationException("MySQL 连接必须指定数据库和专用账号。");
        bool local = options.Server is "127.0.0.1" or "localhost" or "::1";
        if (!local && options.SslMode != MySqlSslMode.VerifyFull)
            throw new InvalidOperationException("远程 MySQL 连接必须使用 SSL Mode=VerifyFull 并配置可信证书。");
        return options.ConnectionString;
    }

    internal static void Initialize(AppConfig cfg)
    {
        using var db = new MySqlConnection(Connection(cfg));
        db.Open();
        string[] schema =
        [
            """
            CREATE TABLE IF NOT EXISTS cn100_schema (
              singleton TINYINT NOT NULL PRIMARY KEY, version INT NOT NULL,
              CHECK (singleton=1)) ENGINE=InnoDB
            """,
            """
            CREATE TABLE IF NOT EXISTS cn100_world (
              singleton TINYINT NOT NULL PRIMARY KEY, revision BIGINT NOT NULL,
              globals_json LONGTEXT CHARACTER SET utf8mb4 COLLATE utf8mb4_bin NOT NULL,
              CHECK (singleton=1), CHECK (JSON_VALID(globals_json))) ENGINE=InnoDB
            """,
            """
            CREATE TABLE IF NOT EXISTS cn100_accounts (
              account_id VARCHAR(128) CHARACTER SET utf8mb4 COLLATE utf8mb4_bin NOT NULL PRIMARY KEY,
              ordinal_value INT NOT NULL,
              snapshot_json LONGTEXT CHARACTER SET utf8mb4 COLLATE utf8mb4_bin NOT NULL,
              CHECK (JSON_VALID(snapshot_json))) ENGINE=InnoDB
            """,
            """
            CREATE TABLE IF NOT EXISTS cn100_characters (
              character_id INT NOT NULL PRIMARY KEY,
              account_id VARCHAR(128) CHARACTER SET utf8mb4 COLLATE utf8mb4_bin NOT NULL,
              slot_value INT NOT NULL,
              character_name VARCHAR(128) CHARACTER SET utf8mb4 COLLATE utf8mb4_bin NOT NULL,
              ordinal_value INT NOT NULL,
              snapshot_json LONGTEXT CHARACTER SET utf8mb4 COLLATE utf8mb4_bin NOT NULL,
              UNIQUE KEY account_slot (account_id,slot_value),
              CONSTRAINT cn100_character_owner FOREIGN KEY (account_id) REFERENCES cn100_accounts(account_id),
              CHECK (character_id BETWEEN 1 AND 65535), CHECK (JSON_VALID(snapshot_json))) ENGINE=InnoDB
            """,
            """
            CREATE TABLE IF NOT EXISTS cn100_documents (
              document_key VARCHAR(128) CHARACTER SET ascii COLLATE ascii_bin NOT NULL PRIMARY KEY,
              revision BIGINT NOT NULL,
              payload LONGTEXT CHARACTER SET utf8mb4 COLLATE utf8mb4_bin NOT NULL,
              CHECK (JSON_VALID(payload))) ENGINE=InnoDB
            """
        ];
        foreach (string sql in schema) Execute(db, null, sql);
        using var tx = db.BeginTransaction();
        Execute(db, tx, "INSERT IGNORE INTO cn100_schema VALUES (1,1)");
        RequireVersion(db, tx);
        Execute(db, tx, "INSERT IGNORE INTO cn100_world VALUES (1,0,'{}')");
        tx.Commit();
    }

    internal MySqlNativeStorage(AppConfig cfg)
    {
        connectionString = Connection(cfg);
        using var db = Open();
        using var tx = db.BeginTransaction(IsolationLevel.RepeatableRead);
        RequireVersion(db, tx);
        string globals;
        using (var cmd = Command(db, tx, "SELECT revision,globals_json FROM cn100_world WHERE singleton=1"))
        using (var rows = cmd.ExecuteReader())
        {
            if (!rows.Read()) throw new InvalidDataException("MySQL 尚未初始化，请先执行 initialize-db。");
            revision = rows.GetInt64(0);
            globals = rows.GetString(1);
        }
        var data = JsonNode.Parse(globals) as JsonObject ?? throw new InvalidDataException("100 共享状态损坏。");
        if (data.ContainsKey("Accounts") || data.ContainsKey("Characters"))
            throw new InvalidDataException("100 共享状态包含重复账号或角色来源。");
        var accounts = new JsonArray();
        using (var cmd = Command(db, tx, "SELECT account_id,snapshot_json FROM cn100_accounts ORDER BY ordinal_value,account_id"))
        using (var rows = cmd.ExecuteReader())
            while (rows.Read())
            {
                string json = rows.GetString(1);
                var account = JsonSerializer.Deserialize<AccountRow>(json);
                if (account == null || account.Id != rows.GetString(0))
                    throw new InvalidDataException("100 账号索引与原生记录不一致。");
                accounts.Add(JsonNode.Parse(json));
            }
        var characters = new JsonArray();
        using (var cmd = Command(db, tx, "SELECT character_id,account_id,slot_value,character_name,snapshot_json FROM cn100_characters ORDER BY ordinal_value,character_id"))
        using (var rows = cmd.ExecuteReader())
            while (rows.Read())
            {
                string json = rows.GetString(4);
                var character = JsonSerializer.Deserialize<CharRow>(json);
                if (character == null || character.Id != rows.GetInt32(0) || character.AccountId != rows.GetString(1) ||
                    character.Slot != rows.GetInt32(2) || character.Name != rows.GetString(3))
                    throw new InvalidDataException("100 角色索引与原生记录不一致。");
                characters.Add(JsonNode.Parse(json));
            }
        data["Accounts"] = accounts;
        data["Characters"] = characters;
        CommittedSnapshot = Encoding.UTF8.GetBytes(data.ToJsonString());
        baseline = Split(CommittedSnapshot);
        tx.Commit();
    }

    internal void Save(byte[] json)
    {
        Snapshot next = Split(json);
        lock (gate)
        {
            using var db = Open();
            using var tx = db.BeginTransaction();
            using (var guard = Command(db, tx, "SELECT revision FROM cn100_world WHERE singleton=1 FOR UPDATE"))
            {
                object? current = guard.ExecuteScalar();
                if (current == null || current is DBNull || Convert.ToInt64(current) != revision)
                    throw new InvalidOperationException("MySQL 存档已由另一服务修改，拒绝覆盖，请停止旧服务后重新加载。");
            }
            // Only identity/slot moves need removal. Ordinary item and wallet
            // writes update their existing row, preserving the same transaction.
            foreach (var old in baseline.Characters.Values)
                if (!next.Characters.TryGetValue(old.Id, out var item) || old.AccountId != item.AccountId || old.Slot != item.Slot)
                    Execute(db, tx, "DELETE FROM cn100_characters WHERE character_id=@id", ("@id", old.Id));
            foreach (var item in next.Accounts.Values)
                if (!baseline.Accounts.TryGetValue(item.Id, out var old) || old != item)
                    Execute(db, tx, """
                        INSERT INTO cn100_accounts (account_id,ordinal_value,snapshot_json) VALUES (@id,@n,@json)
                        AS incoming ON DUPLICATE KEY UPDATE ordinal_value=incoming.ordinal_value,snapshot_json=incoming.snapshot_json
                        """, ("@id", item.Id), ("@n", item.Ordinal), ("@json", item.Json));
            foreach (var item in next.Characters.Values)
                if (!baseline.Characters.TryGetValue(item.Id, out var old) || old != item)
                {
                    if (old != null && old.AccountId == item.AccountId && old.Slot == item.Slot)
                        Execute(db, tx, "UPDATE cn100_characters SET character_name=@name,ordinal_value=@n,snapshot_json=@json WHERE character_id=@id",
                            ("@id", item.Id), ("@name", item.Name), ("@n", item.Ordinal), ("@json", item.Json));
                    else
                        Execute(db, tx, "INSERT INTO cn100_characters VALUES (@id,@a,@slot,@name,@n,@json)",
                            ("@id", item.Id), ("@a", item.AccountId), ("@slot", item.Slot),
                            ("@name", item.Name), ("@n", item.Ordinal), ("@json", item.Json));
                }
            foreach (string old in baseline.Accounts.Keys)
                if (!next.Accounts.ContainsKey(old))
                    Execute(db, tx, "DELETE FROM cn100_accounts WHERE account_id=@id", ("@id", old));
            long savedRevision = checked(revision + 1);
            if (baseline.Globals == next.Globals)
                Execute(db, tx, "UPDATE cn100_world SET revision=@r WHERE singleton=1", ("@r", savedRevision));
            else
                Execute(db, tx, "UPDATE cn100_world SET revision=@r,globals_json=@json WHERE singleton=1",
                    ("@r", savedRevision), ("@json", next.Globals));
            tx.Commit();
            revision = savedRevision;
            baseline = next;
            CommittedSnapshot = (byte[])json.Clone();
        }
    }

    internal byte[]? ReadDocument(string key)
    {
        ValidateKey(key);
        lock (gate)
        {
            using var db = Open();
            using var cmd = Command(db, null, "SELECT revision,payload FROM cn100_documents WHERE document_key=@key", ("@key", key));
            using var rows = cmd.ExecuteReader();
            if (!rows.Read()) { documentVersions[key] = 0; return null; }
            documentVersions[key] = rows.GetInt64(0);
            string json = rows.GetString(1);
            using var parsed = JsonDocument.Parse(json);
            return Encoding.UTF8.GetBytes(json);
        }
    }

    internal void SaveDocument(string key, byte[] json)
    {
        ValidateKey(key);
        using var parsed = JsonDocument.Parse(json);
        lock (gate)
        {
            if (!documentVersions.TryGetValue(key, out long expected))
                throw new InvalidOperationException("持久化前必须先读取同一份 100 业务状态。");
            using var db = Open();
            using var tx = db.BeginTransaction();
            string text = Encoding.UTF8.GetString(json);
            if (expected == 0)
                Execute(db, tx, "INSERT INTO cn100_documents VALUES (@key,1,@json)", ("@key", key), ("@json", text));
            else if (Execute(db, tx, "UPDATE cn100_documents SET revision=revision+1,payload=@json WHERE document_key=@key AND revision=@r",
                ("@key", key), ("@r", expected), ("@json", text)) != 1)
                throw new InvalidOperationException("100 业务状态已更新，拒绝旧回执覆盖。");
            tx.Commit();
            documentVersions[key] = checked(expected + 1);
        }
    }

    private static Snapshot Split(byte[] bytes)
    {
        var data = JsonNode.Parse(bytes) as JsonObject ?? throw new InvalidDataException("100 存档无效。");
        var accounts = data["Accounts"] as JsonArray ?? throw new InvalidDataException("100 账号列表缺失。");
        var characters = data["Characters"] as JsonArray ?? throw new InvalidDataException("100 角色列表缺失。");
        var accountRows = new Dictionary<string, Account>(StringComparer.Ordinal);
        var characterRows = new Dictionary<int, Character>();
        int ordinal = 0;
        foreach (var node in accounts)
        {
            AccountRow row = node?.Deserialize<AccountRow>() ?? throw new InvalidDataException("100 账号记录损坏。");
            if (string.IsNullOrWhiteSpace(row.Id) || row.Id.Length > 128)
                throw new InvalidDataException("100 账号标识无效。");
            accountRows.Add(row.Id, new(row.Id, ordinal++, node!.ToJsonString()));
        }
        ordinal = 0;
        var slots = new HashSet<(string, int)>();
        foreach (var node in characters)
        {
            CharRow row = node?.Deserialize<CharRow>() ?? throw new InvalidDataException("100 角色记录损坏。");
            if (row.Id is < 1 or > 65535 || !accountRows.ContainsKey(row.AccountId) || !slots.Add((row.AccountId, row.Slot)))
                throw new InvalidDataException("100 角色归属、编号或栏位重复。");
            using var state = JsonDocument.Parse(row.StateJson);
            characterRows.Add(row.Id, new(row.Id, row.AccountId, row.Slot, row.Name, ordinal++, node!.ToJsonString()));
        }
        data.Remove("Accounts");
        data.Remove("Characters");
        if (characterRows.Count > 0 && (data["NextCharId"] is not JsonValue counter ||
            !counter.TryGetValue<int>(out int nextId) || nextId <= characterRows.Keys.Max()))
            throw new InvalidDataException("100 下一个角色编号与现有角色冲突。");
        return new(data.ToJsonString(), accountRows, characterRows);
    }

    private MySqlConnection Open()
    {
        var db = new MySqlConnection(connectionString);
        try { db.Open(); return db; } catch { db.Dispose(); throw; }
    }

    private static void RequireVersion(MySqlConnection db, MySqlTransaction? tx)
    {
        using var cmd = Command(db, tx, "SELECT version FROM cn100_schema WHERE singleton=1");
        if (cmd.ExecuteScalar() is not int version || version != 1)
            throw new InvalidDataException("不支持的 100 MySQL 表结构版本。");
    }

    private static void ValidateKey(string key)
    {
        if (key.Length is < 1 or > 128 || key.Any(c => c is not (>= 'a' and <= 'z' or >= '0' and <= '9' or '-' or '_' or '.')))
            throw new ArgumentException("无效的 100 业务状态名称。");
    }

    private static MySqlCommand Command(MySqlConnection db, MySqlTransaction? tx, string sql, params (string Key, object Value)[] values)
    {
        var cmd = new MySqlCommand(sql, db, tx);
        foreach (var value in values) cmd.Parameters.AddWithValue(value.Key, value.Value);
        return cmd;
    }

    private static int Execute(MySqlConnection db, MySqlTransaction? tx, string sql, params (string Key, object Value)[] values)
    {
        using var cmd = Command(db, tx, sql, values);
        return cmd.ExecuteNonQuery();
    }
}
