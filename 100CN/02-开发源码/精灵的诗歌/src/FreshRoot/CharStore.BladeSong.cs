using System;
using System.Collections.Generic;
using System.Data.Common;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;
using Npgsql;

namespace FreshRoot;

// 成长加速作战沿用原有账号级结构与键名，不改旧绑定。与旧刃影角色上的 blade_song 标记分离。
// Postgres 走 settings 表负 kind，file-fallback 走 FileDb.BladeSong 字典
// （key=账号）随 store.json 保存。kind 取 -2107（与活动编号候选 2107 对应，
// 不撞战令的 -2520；全树 settings kind 只有 -2520 一个在用，已核对）。
// 活动编号若实测不是 2107，kind 不跟着改——它只是存档键，改了会丢已有状态。
// 旧存档缺这个节时 GetBladeSong 返回默认值，不改现有存档内容、无迁移。
public sealed partial class CharStore
{
    public const int BladeSongSettingsKind = -2107;

    // noti2085 固定 100 行，任务进度/已领按 100 行存（PVF 任务 index 1..57，
    // 行号 = 任务 index，0 与 58..99 恒为 0；行号映射待实测，见
    // GameServer.BladeSong.cs 头注释）。
    public const int BladeSongMissionRows = 100;

    public sealed class BladeSongMissionRow
    {
        public int Id { get; set; }
        public int Progress { get; set; }
        public bool Claimed { get; set; }
    }

    // 徽记兑换记录。兑换表数值 PVF 原文没查到（见 BladeSongCatalog 缺口），
    // 这里只留记录结构，Key 由兑换表定版后填。
    public sealed class BladeSongBadgeExchange
    {
        public string Key { get; set; } = "";
        public long Count { get; set; }
        public long LastAt { get; set; }
    }

    public sealed class BladeSongState
    {
        public string AccountId { get; set; } = "";
        public long Revision { get; set; }
        // 首位参加角色保存在账号原字段中。其余角色按稳定 ID 独立记录。
        // RosterIndex 是指定时在角色列表中的下标（noti1588 用，
        // 下发时按 CharId 在当前名单里重算，下标只作记录）。
        public int CharId { get; set; }
        public int RosterIndex { get; set; } = -1;
        public int InitialLevel { get; set; }
        public long RegisteredAt { get; set; }
        // 034639 已直接开放加速的角色不再弹窗。仅新登记需要本人选择，不回退已有进度。
        public bool RequiresAccelerationChoice { get; set; }
        public bool AccelerationConfirmed { get; set; }
        public byte AccelerationPrompt { get; set; }
        public bool AccelerationGuideManual { get; set; }
        public bool HasAcceleration(int id) => id > 0 && id == CharId &&
            (!RequiresAccelerationChoice || AccelerationConfirmed);

        // 典藏启用时允许逐个报名。根记录唯一持有账号次数和并发版本。
        // Owner 只存在于一次读出的工作副本，永不写入 JSON。
        public Dictionary<int, BladeSongState>? AdditionalCharacters { get; set; }
        [System.Text.Json.Serialization.JsonIgnore]
        internal BladeSongState? Owner { get; private set; }
        internal string DeliveryScope => Owner == null ? AccountId : $"{AccountId}/{CharId}";

        internal BladeSongState ForCharacter(int id)
        {
            if (id <= 0 || id == CharId || AdditionalCharacters == null || !ModCatalog.CollectionEnabled ||
                !AdditionalCharacters.TryGetValue(id,out var member) || member?.CharId != id) return this;
            member.AccountId = AccountId;
            member.Owner = this;
            NormalizeBladeSong(member);
            return member;
        }

        internal BladeSongState RegisterCharacter(CharRow target, int index)
        {
            if (CharId != 0 && !ModCatalog.CollectionEnabled)
                throw new InvalidOperationException("当前账号已有活动角色");
            var member = this;
            if (CharId != 0)
            {
                member = new BladeSongState { AccountId = AccountId, Owner = this };
                (AdditionalCharacters ??= new()).Add(target.Id, member);
            }
            member.CharId = target.Id;
            member.RosterIndex = index;
            member.InitialLevel = target.Level;
            member.RegisteredAt = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
            member.RequiresAccelerationChoice = true;
            member.AccelerationConfirmed = false;
            member.AccelerationPrompt = 0;
            member.InfoFirstPending = true;
            member.GrowthWelcomePending = !member.FirstRewardSent;
            NormalizeBladeSong(member);
            return member;
        }
        // 首奖是否已发（noti1588 字节 0）。仅新指定时写入待发位，避免给不明历史档重复补发。
        public bool FirstRewardSent { get; set; }
        public bool GrowthWelcomePending { get; set; }
        // 引导面板偏好（noti1589 字节 10，cmd681 [2107,2,0/1] 设置）。
        public bool GuidePreference { get; set; }
        // 刚指定角色后首次进城下发 noti1589 时字节 4 要填 0，其余填 1
        //（protocol-evidence.md §2）。指定时置 true，首次进城发完清掉。
        public bool InfoFirstPending { get; set; }
        // 已领等级礼盒的最高档（noti1589 字节 1..2），邮件和回执保存成功后才推进。
        public int ClaimedLevelReward { get; set; }
        public List<BladeSongMissionRow> Missions { get; set; } = new();
        // 只有任务表标注 reset type 的行根据这些键重置。旧档首读保留原进度。
        public string MissionDay { get; set; } = "";
        public string MissionWeek { get; set; } = "";
        // 账号共享入场次数。与指定角色的任务进度、通关次数分别处理。
        public string GrowthEntryDay { get; set; } = "";
        public Dictionary<uint, int> GrowthEntries { get; set; } = new();
        // 修炼等级/经验。修炼表数值原文没查到（成长通行证是 2111 线，
        // 无字节证据），这里只留字段，当前不增减。
        public int TrainLevel { get; set; }
        public long TrainExp { get; set; }
        public List<BladeSongBadgeExchange> BadgeExchanges { get; set; } = new();

        public BladeSongMissionRow Mission(int id)
        {
            if (Missions?.Count != BladeSongMissionRows || Missions[id]?.Id != id)
                NormalizeBladeSong(this);
            return Missions[id];
        }
    }

    // 把 Missions 补齐/校正为 100 行（行号=任务 index），其余字段夹到
    // 合法范围。旧存档缺字段、行数不对都走这里，不抛异常丢状态。
    public static void NormalizeBladeSong(BladeSongState state)
    {
        state.Missions ??= new List<BladeSongMissionRow>();
        var byId = new Dictionary<int, BladeSongMissionRow>();
        foreach (var row in state.Missions)
        {
            if (row == null || row.Id < 0 || row.Id >= BladeSongMissionRows) continue;
            row.Progress = Math.Max(0, row.Progress);
            if (!byId.TryGetValue(row.Id, out var old)) byId[row.Id] = row;
            else
            {
                old.Progress = Math.Max(old.Progress, row.Progress);
                old.Claimed |= row.Claimed;
            }
        }
        state.Missions = Enumerable.Range(0, BladeSongMissionRows)
            .Select(id => byId.TryGetValue(id, out var row) ? row : new BladeSongMissionRow { Id = id })
            .ToList();
        state.BadgeExchanges ??= new List<BladeSongBadgeExchange>();
        state.CharId = Math.Max(0, state.CharId);
        state.InitialLevel = Math.Clamp(state.InitialLevel, 0, 100);
        state.ClaimedLevelReward = Math.Clamp(state.ClaimedLevelReward, 0, 100);
        state.TrainLevel = Math.Max(0, state.TrainLevel);
        state.TrainExp = Math.Max(0, state.TrainExp);
        if (state.CharId == 0) state.RosterIndex = -1;
    }

    private static BladeSongState CopyBladeSong(BladeSongState value)
        => JsonSerializer.Deserialize<BladeSongState>(JsonSerializer.Serialize(value))!;

    // 删除入口有按 ID 和按名字两条。两条都应在旧刃影限制前检查本版账号绑定。
    // 活动设置在发布快照前已保存到同一 StateDir，直接读取可兼顾无在线会话的删除。
    private bool GrowthRegistrationBlocksDelete(string accountId, int charId)
    {
        if (charId <= 0 || string.IsNullOrEmpty(accountId)) return false;
        try
        {
            if (!BladeSongCatalog.IsOpen(new ActivityControl(StateDir).Read()) ||
                GetBladeSong(accountId, charId).CharId != charId) return false;
            _log.Write($"DIAG growth-delete-blocked char={charId}");
            return true;
        }
        catch (Exception e)
        {
            // 读取活动状态失败不能触发外层数据库回退后继续删除。
            _log.Write($"DIAG growth-delete-status-unavailable char={charId} reason={e.Message}");
            return true;
        }
    }

    public BladeSongState GetBladeSong(string account)
    {
        account ??= "";
        BladeSongState state;
        if (PostgresUp)
        {
            using var c = new NpgsqlConnection(_cfg.ConnectionString);
            ((DbConnection)c).Open();
            using var cmd = new NpgsqlCommand(
                "SELECT body FROM settings WHERE account_id=@a AND kind=" + BladeSongSettingsKind, c);
            cmd.Parameters.AddWithValue("a", account);
            var bytes = ((DbCommand)cmd).ExecuteScalar() as byte[];
            state = bytes == null
                ? new BladeSongState { AccountId = account }
                : JsonSerializer.Deserialize<BladeSongState>(bytes)!;
        }
        else
        {
            lock (_gate)
                state = _file.BladeSong.TryGetValue(account, out var found)
                    ? CopyBladeSong(found)
                    : new BladeSongState { AccountId = account };
        }
        state.AccountId = account;
        NormalizeBladeSong(state);
        return state;
    }

    internal BladeSongState GetBladeSong(string account, int charId) => GetBladeSong(account).ForCharacter(charId);

    public bool SaveBladeSong(BladeSongState state) => CommitBladeSong(state, null, null);

    // 入场时，账号次数与当前角色的卡放在同一事务内。其他活动操作仅写账号。
    private bool CommitBladeSong(BladeSongState state, CharRow expected, CharRow paid, int boundId = 0)
    {
        if (state == null || string.IsNullOrEmpty(state.AccountId)) return false;
        if (state.Owner is { } owner)
        {
            if (state.AccountId != owner.AccountId || !ReferenceEquals(owner.ForCharacter(state.CharId),state))
                return false;
            state = owner;
        }
        if (expected != null && (paid == null || expected.Id != paid.Id ||
            expected.AccountId != state.AccountId || paid.AccountId != state.AccountId ||
            expected.StateJson == paid.StateJson || boundId <= 0 || state.ForCharacter(boundId).CharId != boundId)) return false;
        NormalizeBladeSong(state);
        var saved = CopyBladeSong(state);
        saved.Revision = checked(saved.Revision + 1);
        if (PostgresUp)
        {
            try
            {
                using var c = new NpgsqlConnection(_cfg.ConnectionString);
                ((DbConnection)c).Open();
                using var tx = ((DbConnection)c).BeginTransaction();
                using (var guard = new NpgsqlCommand("SELECT id FROM accounts WHERE id=@a FOR UPDATE", c))
                {
                    ((DbCommand)guard).Transaction = tx;
                    guard.Parameters.AddWithValue("a", state.AccountId);
                    if (((DbCommand)guard).ExecuteScalar() == null) { tx.Rollback(); return false; }
                }
                byte[] existing = null;
                using (var read = new NpgsqlCommand(
                    "SELECT body FROM settings WHERE account_id=@a AND kind=" + BladeSongSettingsKind, c))
                {
                    ((DbCommand)read).Transaction = tx;
                    read.Parameters.AddWithValue("a", state.AccountId);
                    existing = ((DbCommand)read).ExecuteScalar() as byte[];
                }
                if ((existing == null ? 0 : JsonSerializer.Deserialize<BladeSongState>(existing)!.Revision) != state.Revision)
                { tx.Rollback(); return false; }
                if (expected != null)
                {
                    using var bound = new NpgsqlCommand(
                        "SELECT state_json FROM characters WHERE account_id=@a AND id=@id FOR SHARE", c);
                    ((DbCommand)bound).Transaction = tx;
                    bound.Parameters.AddWithValue("a", state.AccountId);
                    bound.Parameters.AddWithValue("id", boundId);
                    if (((DbCommand)bound).ExecuteScalar() is not string json || ParseState(json).Level < 100)
                    { tx.Rollback(); return false; }
                    using var update = new NpgsqlCommand(
                        "UPDATE characters SET state_json=@n,revision=revision+1 WHERE id=@id AND account_id=@a AND state_json=@old", c);
                    ((DbCommand)update).Transaction = tx;
                    update.Parameters.AddWithValue("n", paid.StateJson);
                    update.Parameters.AddWithValue("id", expected.Id);
                    update.Parameters.AddWithValue("a", state.AccountId);
                    update.Parameters.AddWithValue("old", expected.StateJson);
                    if (((DbCommand)update).ExecuteNonQuery() != 1) { tx.Rollback(); return false; }
                }
                using (var write = new NpgsqlCommand(
                    "INSERT INTO settings(account_id,kind,body) VALUES(@a," + BladeSongSettingsKind +
                    ",@b) ON CONFLICT(account_id,kind) DO UPDATE SET body=excluded.body", c))
                {
                    ((DbCommand)write).Transaction = tx;
                    write.Parameters.AddWithValue("a", state.AccountId);
                    write.Parameters.AddWithValue("b", JsonSerializer.SerializeToUtf8Bytes(saved));
                    ((DbCommand)write).ExecuteNonQuery();
                }
                tx.Commit();
                state.Revision = saved.Revision;
                return true;
            }
            catch (Exception e)
            {
                _log.Write("DIAG blade-song database commit rejected: " + e.Message);
                return false;
            }
        }
        lock (_gate)
        {
            _file.BladeSong.TryGetValue(state.AccountId, out var before);
            if ((before?.Revision ?? 0) != state.Revision) return false;
            int index = -1;
            if (expected != null)
            {
                index = _file.Characters.FindIndex(c => c == expected);
                if (index < 0 || !_file.Characters.Any(c => c.AccountId == state.AccountId &&
                    c.Id == boundId && c.Level >= 100)) return false;
            }
            try
            {
                if (index >= 0) _file.Characters[index] = paid;
                _file.BladeSong[state.AccountId] = saved;
                SaveFile();
                state.Revision = saved.Revision;
                return true;
            }
            catch (Exception e)
            {
                if (index >= 0) _file.Characters[index] = expected;
                if (before == null) _file.BladeSong.Remove(state.AccountId);
                else _file.BladeSong[state.AccountId] = before;
                _log.Write("DIAG blade-song commit rolled back: " + e.Message);
                return false;
            }
        }
    }

    // 给参加角色写 StateJson["blade_song"] 标记（限制/兑换线
    // BladeSongRestrictions 的状态契约：标记存在 = 活动角色）。
    // 账号级状态在本文件，角色级标记跟角色走；已存在不覆盖（保留
    // converted/shop/receipts 等并行线字段）。返回 null = CAS 冲突。
    public CharRow MarkBladeSongChar(CharRow row)
    {
        if (row == null) return null;
        JsonObject root;
        try { root = JsonNode.Parse(row.StateJson)?.AsObject() ?? new JsonObject(); }
        catch { return null; }
        if (root["blade_song"] is JsonObject) return row;
        root["blade_song"] = new JsonObject
        {
            ["v"] = 1,
            ["created"] = DateTimeOffset.UtcNow.ToUnixTimeSeconds(),
            ["train_level"] = 0,
            ["train_exp"] = 0,
            ["badges"] = 0,
            ["cleared_stages"] = new JsonArray(),
            ["claimed"] = new JsonArray(),
        };
        var saved = CommitCharacterState(row, root.ToJsonString());
        _log.Write($"DIAG blade-song mark-char char={row.Id} account={row.AccountId} ok={saved != null}");
        return saved;
    }
}
