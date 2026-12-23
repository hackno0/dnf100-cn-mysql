#nullable enable
using System;
using System.Collections.Generic;
using System.Data;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using MySqlConnector;

namespace FreshRoot;

internal sealed partial class MySqlNativeStorage
{
    private sealed record BackupDocument(string Key, long Revision, string Json);
    private sealed record BackupImage(int Format, int Schema, DateTimeOffset CreatedUtc,
        long Revision, string Globals, Account[] Accounts, Character[] Characters, BackupDocument[] Documents);
    private const string BackupEntry = "mysql/native100.json";
    private const long MaxBackupBytes = 536870912;

    // One repeatable-read snapshot includes the shared head, every native row
    // and all documents. Pending native mailbox journals are preserved for recovery.
    private static BackupImage CaptureBackup(AppConfig cfg)
    {
        using var db = new MySqlConnection(Connection(cfg));
        db.Open();
        using var tx = db.BeginTransaction(IsolationLevel.RepeatableRead);
        RequireVersion(db, tx);
        long revision;
        string globals;
        using (var cmd = Command(db, tx, "SELECT revision,globals_json FROM cn100_world WHERE singleton=1"))
        using (var reader = cmd.ExecuteReader())
        {
            if (!reader.Read()) throw new InvalidDataException("MySQL 存档代次缺失，未生成备份。");
            revision = reader.GetInt64(0);
            globals = reader.GetString(1);
        }
        var accounts = new List<Account>();
        using (var cmd = Command(db, tx, "SELECT account_id,ordinal_value,snapshot_json FROM cn100_accounts ORDER BY ordinal_value,account_id"))
        using (var reader = cmd.ExecuteReader())
            while (reader.Read()) accounts.Add(new(reader.GetString(0), reader.GetInt32(1), reader.GetString(2)));
        var characters = new List<Character>();
        using (var cmd = Command(db, tx, "SELECT character_id,account_id,slot_value,character_name,ordinal_value,snapshot_json FROM cn100_characters ORDER BY ordinal_value,character_id"))
        using (var reader = cmd.ExecuteReader())
            while (reader.Read()) characters.Add(new(reader.GetInt32(0), reader.GetString(1), reader.GetInt32(2),
                reader.GetString(3), reader.GetInt32(4), reader.GetString(5)));
        var documents = new List<BackupDocument>();
        using (var cmd = Command(db, tx, "SELECT document_key,revision,payload FROM cn100_documents ORDER BY document_key"))
        using (var reader = cmd.ExecuteReader())
            while (reader.Read()) documents.Add(new(reader.GetString(0), reader.GetInt64(1), reader.GetString(2)));
        var image = new BackupImage(1, 1, DateTimeOffset.UtcNow, revision, globals,
            accounts.ToArray(), characters.ToArray(), documents.ToArray());
        ValidateBackup(image);
        tx.Commit();
        return image;
    }

    private static void ValidateBackup(BackupImage image)
    {
        if (image.Format != 1 || image.Schema != 1 || image.Revision < 0 || image.Revision == long.MaxValue ||
            image.Accounts == null || image.Characters == null || image.Documents == null)
            throw new InvalidDataException("不支持或不完整的 100 MySQL 备份。");
        var globals = JsonNode.Parse(image.Globals) as JsonObject
            ?? throw new InvalidDataException("备份的共享状态无效。");
        if (globals.ContainsKey("Accounts") || globals.ContainsKey("Characters"))
            throw new InvalidDataException("备份存在重复的账号或角色来源。");
        var accounts = new JsonArray();
        foreach (var account in image.Accounts)
        {
            if (account == null || account.Ordinal < 0 ||
                JsonSerializer.Deserialize<AccountRow>(account.Json)?.Id != account.Id)
                throw new InvalidDataException("备份账号索引与原生记录不一致。");
            accounts.Add(JsonNode.Parse(account.Json));
        }
        var characters = new JsonArray();
        foreach (var item in image.Characters)
        {
            var row = item == null ? null : JsonSerializer.Deserialize<CharRow>(item.Json);
            if (row == null || item == null || item.Ordinal < 0 || row.Id != item.Id ||
                row.AccountId != item.AccountId || row.Slot != item.Slot || row.Name != item.Name)
                throw new InvalidDataException("备份角色索引与原生记录不一致。");
            characters.Add(JsonNode.Parse(item.Json));
        }
        if (image.Accounts.Select(a => a.Ordinal).Distinct().Count() != image.Accounts.Length ||
            image.Characters.Select(c => c.Ordinal).Distinct().Count() != image.Characters.Length)
            throw new InvalidDataException("备份包含重复的原生排列编号。");
        globals["Accounts"] = accounts;
        globals["Characters"] = characters;
        _ = Split(Encoding.UTF8.GetBytes(globals.ToJsonString()));
        var names = new HashSet<string>(StringComparer.Ordinal);
        foreach (var document in image.Documents)
        {
            if (document == null || document.Revision < 1 || !names.Add(document.Key))
                throw new InvalidDataException("备份业务文档重复或代次无效。");
            ValidateKey(document.Key);
            using var json = JsonDocument.Parse(document.Json);
        }
    }

    internal static void CreateBackup(AppConfig cfg, string destination, string? soloProfile = null)
    {
        var image = CaptureBackup(cfg);
        string path = Path.GetFullPath(destination);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        string temp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            using (var output = new FileStream(temp, FileMode.CreateNew, FileAccess.ReadWrite, FileShare.None))
            {
                using (var archive = new ZipArchive(output, ZipArchiveMode.Create, leaveOpen: true))
                {
                    using (var entry = archive.CreateEntry(BackupEntry, CompressionLevel.Fastest).Open())
                        JsonSerializer.Serialize(entry, image);
                    if (soloProfile != null && File.Exists(soloProfile))
                        archive.CreateEntryFromFile(soloProfile, "state/solo-profile.dat", CompressionLevel.Fastest);
                }
                output.Flush(flushToDisk: true);
            }
            using (var archive = ZipFile.OpenRead(temp))
                if (archive.GetEntry(BackupEntry)!.Length > MaxBackupBytes)
                    throw new InvalidDataException("备份超过当前原生恢复的 512 MiB 上限，请使用 MySQL 标准备份工具。");
            File.Move(temp, path, overwrite: false);
        }
        finally { if (File.Exists(temp)) File.Delete(temp); }
    }

    private static BackupImage ReadBackup(string source)
    {
        using var archive = ZipFile.OpenRead(source);
        var entries = archive.Entries.Where(e => e.FullName == BackupEntry).ToArray();
        if (entries.Length != 1 || entries[0].Length is < 2 or > MaxBackupBytes)
            throw new InvalidDataException("备份缺少唯一的 MySQL 数据记录，或超过当前 512 MiB 恢复上限。");
        using var content = entries[0].Open();
        var image = JsonSerializer.Deserialize<BackupImage>(content)
            ?? throw new InvalidDataException("MySQL 备份为空。");
        ValidateBackup(image);
        return image;
    }

    internal static object InspectBackup(string source)
    {
        var image = ReadBackup(source);
        return new { backend = "mysql", format = image.Format, schema = image.Schema,
            capturedUtc = image.CreatedUtc, revision = image.Revision, accounts = image.Accounts.Length,
            characters = image.Characters.Length, documents = image.Documents.Length };
    }

    // Restore is deliberately limited to a freshly initialized empty schema.
    // Never clear, overwrite or merge a database containing player progress.
    internal static void RestoreBackup(AppConfig cfg, string source)
    {
        var image = ReadBackup(source);
        using var db = new MySqlConnection(Connection(cfg));
        db.Open();
        using var tx = db.BeginTransaction(IsolationLevel.Serializable);
        RequireVersion(db, tx);
        using (var cmd = Command(db, tx, "SELECT revision,globals_json FROM cn100_world WHERE singleton=1 FOR UPDATE"))
        using (var reader = cmd.ExecuteReader())
            if (!reader.Read() || reader.GetInt64(0) != 0 ||
                JsonNode.Parse(reader.GetString(1)) is not JsonObject { Count: 0 })
                throw new InvalidOperationException("恢复只允许全新空 MySQL 库，已保留当前存档。");
        foreach (string table in new[] { "cn100_accounts", "cn100_characters", "cn100_documents" })
        {
            using var count = Command(db, tx, "SELECT COUNT(*) FROM " + table);
            if (Convert.ToInt64(count.ExecuteScalar()) != 0)
                throw new InvalidOperationException("目标库已有账号、角色或业务文档，未执行恢复。");
        }
        foreach (var row in image.Accounts)
            Execute(db, tx, "INSERT INTO cn100_accounts VALUES (@id,@n,@json)",
                ("@id", row.Id), ("@n", row.Ordinal), ("@json", row.Json));
        foreach (var row in image.Characters)
            Execute(db, tx, "INSERT INTO cn100_characters VALUES (@id,@account,@slot,@name,@n,@json)",
                ("@id", row.Id), ("@account", row.AccountId), ("@slot", row.Slot),
                ("@name", row.Name), ("@n", row.Ordinal), ("@json", row.Json));
        foreach (var row in image.Documents)
            Execute(db, tx, "INSERT INTO cn100_documents VALUES (@key,@revision,@json)",
                ("@key", row.Key), ("@revision", row.Revision), ("@json", row.Json));
        Execute(db, tx, "UPDATE cn100_world SET revision=@revision,globals_json=@json WHERE singleton=1",
            ("@revision", checked(image.Revision + 1)), ("@json", image.Globals));
        tx.Commit();
    }
}
