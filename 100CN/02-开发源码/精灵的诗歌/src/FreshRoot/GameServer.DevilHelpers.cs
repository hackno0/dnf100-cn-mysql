#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using System.Text.Json;
using System.Threading.Tasks;
using Npgsql;

namespace FreshRoot;

public sealed partial class CharStore
{
    private DevilService? ReadDevilService(string account)
    {
        if (!PostgresUp)
        {
            lock (_gate) return _file.DevilServices.GetValueOrDefault(account);
        }
        try
        {
            using var c=new NpgsqlConnection(_cfg.ConnectionString);
            c.Open();
            using var read=new NpgsqlCommand("SELECT body FROM settings WHERE account_id=@a AND kind=10005",c);
            read.Parameters.AddWithValue("a",account);
            return read.ExecuteScalar() is byte[] data ? JsonSerializer.Deserialize<DevilService>(data) : null;
        }
        catch (Exception ex) when (ex is NpgsqlException or JsonException or InvalidOperationException or TimeoutException)
        {
            _log.Write("DIAG quest-helper contract read deferred");
            return null;
        }
    }

    internal bool QuestHelperActive(CharRow row,DateTimeOffset at) =>
        ReadDevilService(row.AccountId)?.QuestHelperUntil > at.ToUnixTimeSeconds();
}

public sealed partial class GameServer
{
    // etc/chn_characpremium.etc [quest_helper] and etc.chn.str 84–85.
    // Keep the daily receipt in the same durable document as all four gifts,
    // independent of the letter's subsequent collection or deletion.
    private async Task DeliverDevilHelpersAsync(GameSession s)
    {
        if (s.Selected is not {} row || !CurrentPlayer(s) ||
            !_store.QuestHelperActive(row,DateTimeOffset.UtcNow)) return;
        AuctionState st;
        try { st=await EnsureAuctionStateAsync(); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException or JsonException)
        {
            _log.Write("DIAG quest-helper mailbox deferred");
            return;
        }
        await _auctionLock.WaitAsync();
        try
        {
            if (s.Selected?.Id!=row.Id || s.Account!=row.AccountId || !CurrentPlayer(s)) return;
            var at=DateTimeOffset.UtcNow;
            string day=CharStore.FatigueDay(at);
            var receipts=st.DevilHelperDeliveries;
            if (receipts==null) return;
            string? previous=receipts.GetValueOrDefault(row.AccountId);
            if (string.CompareOrdinal(previous,day)>=0 || !_store.QuestHelperActive(row,at)) return;
            int letters=st.Mails.Count;
            ulong next=st.NextId;
            bool saved=false;
            try
            {
                AppendAuctionMail(st,row.Id,row.AccountId,"魔王之契约","任务助手",
                    "感谢您使用魔王之契约， 这是提供给您的任务助手， 请查收。 祝您通关顺利！",
                    0,0,[(2681922L,1L),(2681923L,1L),(2681924L,1L),(2681925L,1L)],deferSave:true);
                receipts[row.AccountId]=day;
                saved=SaveAuctionState(st);
                if (!saved) return;
            }
            finally
            {
                if (!saved)
                {
                    if (previous==null) receipts.Remove(row.AccountId);
                    else receipts[row.AccountId]=previous;
                    if (st.Mails.Count>letters) st.Mails.RemoveAt(letters);
                    st.NextId=next;
                }
            }
        }
        finally { _auctionLock.Release(); }
        await AlarmMailboxAsync(row.Id);
    }
}
