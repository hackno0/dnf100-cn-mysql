using System.IO.Compression;
using System.Text.Json;
using System.Text.Json.Nodes;
using FreshRoot;
using MySqlConnector;

internal static class NativeBackupCases
{
    internal static void Run(AppConfig cfg, FileLog log, string output, Func<CharStore> reload,
        Action<string, Action> test, Action<bool, string> check, Action<string> admin)
    {
        var source = new MySqlNativeStorage(cfg);
        var options = new MySqlConnectionStringBuilder(MySqlNativeStorage.Connection(cfg));
        if(!System.Text.RegularExpressions.Regex.IsMatch(options.UserID,@"^cn100_(settlement|settle_\d{14})$"))
            throw new InvalidOperationException("Unexpected synthetic backup fixture user");
        string target = options.Database.Replace("dnf100_settlement_", "dnf100_backup_restore_");
        var targetOptions = new MySqlConnectionStringBuilder(options.ConnectionString) { Database = target };
        var targetConfig = new AppConfig { MySql = new AppConfig.MySqlConfig { ConnectionStringEnvironment = "CN100_BACKUP_TEST_TARGET" } };
        Environment.SetEnvironmentVariable("CN100_BACKUP_TEST_TARGET", targetOptions.ConnectionString);
        admin($"CREATE DATABASE `{target}` CHARACTER SET utf8mb4");
        admin($"GRANT ALL PRIVILEGES ON `{target}`.* TO '{options.UserID}'@'%'");
        MySqlNativeStorage.Initialize(targetConfig);
        var emptyWriter = new MySqlNativeStorage(targetConfig);
        string backup = Path.Combine(output, "native-mysql-backup.zip");
        test("native MySQL backup includes all player rows and shared documents", () =>
        {
            MySqlNativeStorage.CreateBackup(cfg, backup);
            var info = JsonSerializer.SerializeToElement(MySqlNativeStorage.InspectBackup(backup));
            check(info.GetProperty("characters").GetInt32() == reload().Counts().Characters, "backup role count");
            check(info.GetProperty("revision").GetInt64() == source.WorldRevision, "backup commit generation");
            check(info.GetProperty("documents").GetInt32() > 0, "shared mailbox and receipt documents included");
            using var archive = ZipFile.OpenRead(backup);
            check(archive.Entries.Count == 1 && archive.GetEntry("mysql/native100.json") != null,
                "archive contains native state without server connection configuration");
            bool rejected = false;
            try { MySqlNativeStorage.CreateBackup(cfg, backup); } catch (IOException) { rejected = true; }
            check(rejected, "existing backup never overwritten");
            check(!Directory.EnumerateFiles(output, "*.tmp").Any(), "failed publication leaves no temporary archive");
        });

        test("native MySQL backup restores to a fresh schema with identical assets", () =>
        {
            string profile = Path.Combine(output, "synthetic-profile.dat");
            File.WriteAllText(profile, "synthetic local identity fixture");
            string paired = Path.Combine(output, "native-mysql-paired-backup.zip");
            MySqlNativeStorage.CreateBackup(cfg, paired, profile);
            using (var archive = ZipFile.OpenRead(paired))
            {
                using var identity = new StreamReader(archive.GetEntry("state/solo-profile.dat")!.Open());
                check(identity.ReadToEnd() == "synthetic local identity fixture", "optional native identity file preserved");
            }
            MySqlNativeStorage.RestoreBackup(targetConfig, backup);
            var loaded = new MySqlNativeStorage(targetConfig);
            check(JsonNode.DeepEquals(JsonNode.Parse(source.CommittedSnapshot), JsonNode.Parse(loaded.CommittedSnapshot)),
                "all native accounts characters and shared state restored");
            check(loaded.WorldRevision == source.WorldRevision + 1, "restore advances committed generation");
            foreach (var key in DocumentKeys(options.ConnectionString))
                check(source.ReadDocument(key)!.SequenceEqual(loaded.ReadDocument(key)!), "business document restored: " + key);
            bool rejected = false;
            try { emptyWriter.Save(emptyWriter.CommittedSnapshot); } catch (InvalidOperationException) { rejected = true; }
            check(rejected, "pre-restore writer cannot replace restored assets");
            var rows = new CharStore(targetConfig, log, Path.Combine(output, "restored-world"));
            check(rows.FindCharacter(1)!.StateJson == reload().FindCharacter(1)!.StateJson,
                "real native store opens restored reward and wallet state");
        });

        test("restore refuses an existing world and retains its complete assets", () =>
        {
            var before = new MySqlNativeStorage(targetConfig);
            bool rejected = false;
            try { MySqlNativeStorage.RestoreBackup(targetConfig, backup); } catch (InvalidOperationException) { rejected = true; }
            check(rejected, "nonempty target refused");
            var after = new MySqlNativeStorage(targetConfig);
            check(after.WorldRevision == before.WorldRevision && after.CommittedSnapshot.SequenceEqual(before.CommittedSnapshot),
                "rejected restore changes no player state");
        });

        test("malformed backup is rejected before any restore mutation", () =>
        {
            string malformed = Path.Combine(output, "malformed-native-backup.zip");
            using (var file = ZipFile.Open(malformed, ZipArchiveMode.Create))
            using (var writer = new StreamWriter(file.CreateEntry("mysql/native100.json").Open()))
                writer.Write("{\"Format\":99,\"Schema\":1}");
            bool rejected = false;
            try { MySqlNativeStorage.RestoreBackup(targetConfig, malformed); }
            catch (Exception e) when (e is InvalidDataException or JsonException) { rejected = true; }
            check(rejected, "malformed image refused");
            check(new MySqlNativeStorage(cfg).WorldRevision == source.WorldRevision, "source database untouched");
        });

        test("restore write failure leaves a fresh target empty and can be retried", () =>
        {
            string failingTarget = target + "_fault";
            admin($"CREATE DATABASE `{failingTarget}` CHARACTER SET utf8mb4");
            admin($"GRANT ALL PRIVILEGES ON `{failingTarget}`.* TO '{options.UserID}'@'%'");
            var failingOptions = new MySqlConnectionStringBuilder(targetOptions.ConnectionString) { Database = failingTarget };
            var failingConfig = new AppConfig { MySql = new AppConfig.MySqlConfig
                { ConnectionStringEnvironment = "CN100_BACKUP_TEST_FAULT_TARGET" } };
            Environment.SetEnvironmentVariable("CN100_BACKUP_TEST_FAULT_TARGET", failingOptions.ConnectionString);
            MySqlNativeStorage.Initialize(failingConfig);
            admin($"CREATE TRIGGER `{failingTarget}`.restore_reject BEFORE INSERT ON `{failingTarget}`.cn100_characters FOR EACH ROW SIGNAL SQLSTATE '45000' SET MESSAGE_TEXT='synthetic restore failure'");
            bool rejected = false;
            try { MySqlNativeStorage.RestoreBackup(failingConfig, backup); }
            catch (MySqlException) { rejected = true; }
            finally { admin($"DROP TRIGGER `{failingTarget}`.restore_reject"); }
            check(rejected, "restore failure returned");
            var empty = new MySqlNativeStorage(failingConfig);
            var world = JsonNode.Parse(empty.CommittedSnapshot)!;
            check(empty.WorldRevision == 0 && world["Accounts"]!.AsArray().Count == 0 &&
                world["Characters"]!.AsArray().Count == 0 && empty.ReadDocument("auction-mailbox") == null,
                "accounts characters documents and head all roll back");
            MySqlNativeStorage.RestoreBackup(failingConfig, backup);
            check(JsonNode.DeepEquals(JsonNode.Parse(new MySqlNativeStorage(failingConfig).CommittedSnapshot),
                JsonNode.Parse(source.CommittedSnapshot)), "same backup restores completely after recovery");
            Environment.SetEnvironmentVariable("CN100_BACKUP_TEST_FAULT_TARGET", null);
        });
        Environment.SetEnvironmentVariable("CN100_BACKUP_TEST_TARGET", null);
    }

    private static List<string> DocumentKeys(string connection)
    {
        using var db = new MySqlConnection(connection); db.Open();
        using var cmd = new MySqlCommand("SELECT document_key FROM cn100_documents ORDER BY document_key", db);
        using var rows = cmd.ExecuteReader();
        var result = new List<string>();
        while (rows.Read()) result.Add(rows.GetString(0));
        return result;
    }
}
