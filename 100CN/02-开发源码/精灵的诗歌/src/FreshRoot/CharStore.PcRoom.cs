#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;
using Npgsql;

namespace FreshRoot;

public sealed partial class CharStore
{
    // Keep the account login receipt and the per-character rental receipts in
    // the same transaction. A legacy Box=true has no character ID. Honour it
    // through the old day to avoid a second payout on migration.
    internal sealed record PcClaimDay(string Day,bool Login=false,bool Box=false,int[]? RentalCharacters=null)
    {
        public bool Rented(int character) => Box || (RentalCharacters?.Contains(character) ?? false);
    }
    internal sealed record PcGrant(CharRow Row,PcClaimDay Receipt,int Slot,long Item,long Count);
    private const string PcBagDay="pc_room_inventory_day", PcCargoDay="pc_room_cargo_day";

    internal static bool PcDailyItem(long item) =>
        item is 490007905 or 490007906 or >=490007908 and <=490007911 or >=490018656 and <=490018660;

    private static bool OldPcDay(string? stamp) => stamp is {Length:8} &&
        DateTime.TryParseExact(stamp,"yyyyMMdd",System.Globalization.CultureInfo.InvariantCulture,
            System.Globalization.DateTimeStyles.None,out _) &&
        string.CompareOrdinal(stamp,FatigueDay(DateTimeOffset.UtcNow))<0;

    private static bool OldPcBag(JsonElement root) =>
        root.TryGetProperty(PcBagDay,out var day) && day.ValueKind==JsonValueKind.String && OldPcDay(day.GetString());
    private static bool OldPcCargo(JsonObject root) =>
        root[PcCargoDay] is JsonValue value && value.TryGetValue<string>(out var date) && OldPcDay(date);

    private static void SetPcDay(JsonObject root,string key,bool present)
    {
        if (present) root[key]=FatigueDay(DateTimeOffset.UtcNow);
        else root.Remove(key);
    }

    private static void CopyPcCargoDay(JsonObject target,JsonObject source)
    {
        if (source[PcCargoDay] is JsonValue date) target[PcCargoDay]=date.DeepClone();
        else target.Remove(PcCargoDay);
    }

    private static PcClaimDay CurrentPcDay(PcClaimDay? saved,string day) =>
        saved==null || string.CompareOrdinal(saved.Day,day)<0 ? new(day) : saved;

    private static PcClaimDay ReadPcDay(NpgsqlConnection c,NpgsqlTransaction? tx,string account,string day)
    {
        using var read=new NpgsqlCommand("SELECT body FROM settings WHERE account_id=@a AND kind=10004",c,tx);
        read.Parameters.AddWithValue("a",account);
        var result=read.ExecuteScalar();
        if (result==null) return new(day);
        if (result is not byte[] bytes || JsonSerializer.Deserialize<PcClaimDay>(bytes) is not { Day.Length:8 } receipt)
            throw new InvalidDataException("Malformed PC room receipt.");
        return CurrentPcDay(receipt,day);
    }

    internal PcClaimDay PcDay(string account,DateTimeOffset now)
    {
        string today=FatigueDay(now);
        if (!PostgresUp)
        {
            lock (_gate) return CurrentPcDay(_file.PcRoomClaims.GetValueOrDefault(account),today);
        }
        try
        {
            using var c=new NpgsqlConnection(_cfg.ConnectionString);
            c.Open();
            return ReadPcDay(c,null,account,today);
        }
        catch (Exception ex)
        {
            _log.Write("PC room receipt unavailable: "+ex.Message);
            return new(today,true,true);
        }
    }

    internal PcGrant? ClaimPcReward(CharRow expected,ushort op,DateTimeOffset now,SoloPerks perks)
    {
        if (op is not (1542 or 1629) || !perks.HasRewardGrade || (op==1629 && !perks.Epic)) return null;
        string account=expected.AccountId, today=FatigueDay(now);
        bool login=op==1542;
        long item=login ? perks.LoginItem : 490018656;
        var inventory=GetInventory(expected);
        if (!PlaceInBag(expected,inventory,item,1,out var part)) return null;
        var planned=expected with {StateJson=WithInventory(expected.StateJson,inventory)};
        if (!GetInventory(planned).OrderBy(p=>p.Slot).SequenceEqual(inventory.OrderBy(p=>p.Slot))) return null;

        PcGrant? Prepare(PcClaimDay current)
        {
            if (current.Day!=today || (login ? current.Login : current.Rented(expected.Id))) return null;
            var receipt=login ? current with { Login=true }
                : current with { RentalCharacters=[..current.RentalCharacters ?? [],expected.Id] };
            return new(planned,receipt,part.Slot,item,part.Count);
        }
        if (!PostgresUp)
        {
            lock (_gate)
            {
                int index=_file.Characters.FindIndex(c=>c.Id==expected.Id && c.AccountId==account &&
                    c.StateJson==expected.StateJson);
                if (index<0 || Prepare(CurrentPcDay(_file.PcRoomClaims.GetValueOrDefault(account),today)) is not { } grant)
                    return null;
                var next=_file.StageRoster();
                next.Characters[index]=planned;
                next.PcRoomClaims=new(_file.PcRoomClaims) { [account]=grant.Receipt };
                try { SaveFile(next); return grant; }
                catch (Exception) { return null; }
            }
        }
        try
        {
            using var c=new NpgsqlConnection(_cfg.ConnectionString);
            c.Open();
            using var tx=c.BeginTransaction();
            using var guard=new NpgsqlCommand("SELECT id FROM accounts WHERE id=@a FOR UPDATE",c,tx);
            guard.Parameters.AddWithValue("a",account);
            if (guard.ExecuteScalar()==null || Prepare(ReadPcDay(c,tx,account,today)) is not { } grant) return null;
            using var write=new NpgsqlCommand("UPDATE characters SET state_json=@n,revision=revision+1 WHERE id=@id AND account_id=@a AND state_json=@old",c,tx);
            write.Parameters.AddWithValue("n",planned.StateJson);
            write.Parameters.AddWithValue("old",expected.StateJson);
            write.Parameters.AddWithValue("id",expected.Id);
            write.Parameters.AddWithValue("a",account);
            if (write.ExecuteNonQuery()!=1) return null;
            using var save=new NpgsqlCommand("INSERT INTO settings(account_id,kind,body) VALUES(@a,10004,@b) ON CONFLICT(account_id,kind) DO UPDATE SET body=excluded.body",c,tx);
            save.Parameters.AddWithValue("a",account);
            save.Parameters.AddWithValue("b",JsonSerializer.SerializeToUtf8Bytes(grant.Receipt));
            save.ExecuteNonQuery();
            tx.Commit();
            return grant;
        }
        catch (Exception ex)
        {
            _log.Write("PC room claim rejected: "+ex.Message);
            return null;
        }
    }
}
