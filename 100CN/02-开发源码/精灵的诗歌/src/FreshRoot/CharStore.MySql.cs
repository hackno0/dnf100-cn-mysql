#nullable enable
using System;
using System.Collections.Concurrent;
using System.IO;
using System.Linq;
using System.Text.Json;

namespace FreshRoot;

public sealed partial class CharStore
{
    public object[] ListAccountSummaries()
    {
        lock (_gate) return _file.Accounts.OrderBy(a => a.Id, StringComparer.Ordinal)
            .Select(a => (object)new { accountId = a.Id, created = a.Created,
                characters = _file.Characters.Count(c => c.AccountId == a.Id) }).ToArray();
    }
    private readonly MySqlNativeStorage mysql;
    private readonly ConcurrentDictionary<string, object> nativeDocumentGates = new(StringComparer.Ordinal);

    internal object NativeDocumentGate(string key) => nativeDocumentGates.GetOrAdd(key, static _ => new object());

    internal byte[]? ReadNativeDocument(string key) => mysql.ReadDocument(key);
    internal void SaveNativeDocument(string key, byte[] value) => mysql.SaveDocument(key, value);

    private FileDb ReadMySqlWorld() => JsonSerializer.Deserialize<FileDb>(mysql.CommittedSnapshot)
        ?? throw new InvalidDataException("MySQL 100 存档为空。");

    // Existing 100 callers keep their staged state and native gameplay rules.
    // Roll back the in-memory view as well when durable storage rejects a write.
    private void CommitMySqlWorld(FileDb? next,bool importing=false)
    {
        try
        {
            // Legacy callers can update _file in place. Compare against the last
            // durable world, so shared-wallet changes are staged exactly once.
            var baseline = ReadMySqlWorld();
            PrepareAccountCera(baseline);
            var candidate = next ?? _file;
            if(importing)
                PrepareAccountCera(candidate);
            else
            {
                PrepareMissingAccountCera(candidate,baseline);
                StageAccountCera(candidate,baseline);
            }
            mysql.Save(JsonSerializer.SerializeToUtf8Bytes(candidate));
            if (next != null) _file = next;
        }
        catch
        {
            _file = ReadMySqlWorld();
            PrepareAccountCera(_file);
            throw;
        }
    }

    public static void InitializeMySql(AppConfig cfg) => MySqlNativeStorage.Initialize(cfg);

    internal void ImportNativeSave(byte[] source)
    {
        lock (_gate)
        {
            if (mysql.WorldRevision != 0 || _file.Accounts.Count != 0 || _file.Characters.Count != 0)
                throw new InvalidOperationException("仅允许向全新 100 数据库导入一次原生存档。");
            var next = JsonSerializer.Deserialize<FileDb>(source) ?? throw new InvalidDataException("原生存档为空。");
            if (next.Accounts == null || next.Characters == null) throw new InvalidDataException("原生存档不完整。");
            // Imported balances are a complete snapshot, not new wallet deltas.
            CommitMySqlWorld(next,importing:true);
        }
    }
}
