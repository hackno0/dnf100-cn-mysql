#nullable enable
using System;
using System.IO;
using System.Linq;
using System.Collections.Generic;
using System.Text.Json.Nodes;
using System.Threading.Tasks;

namespace FreshRoot;

public sealed partial class CharStore
{
    // 10308807.stk: account inventory. The item description specifies both
    // weekly earning limits, Thursday 06:00 China, and a 4,000 holding cap.
    internal const uint SongId=10308807;
    internal const int AccountSongCap=4000, CharacterSongCap=650;
    private const string SongWeekKey="raid_song_week", SongEarnedKey="raid_song_earned";

    private static (int Account,int Character) ReadSongCounts(AdventureAccount account, JsonObject state, string week)
    {
        int a=account.SongWeek==week ? Math.Clamp(account.SongEarned,0,AccountSongCap) : 0;
        int c=state[SongWeekKey] is JsonValue date && date.TryGetValue<string>(out var stamp) && stamp==week &&
            state[SongEarnedKey] is JsonValue count && count.TryGetValue<int>(out int value)
            ? Math.Clamp(value,0,CharacterSongCap) : 0;
        return (a,c);
    }

    internal (int Account,int Character) SongCounts(CharRow? row,DateTimeOffset now)
    {
        if (row==null || PostgresUp) return default;
        lock (_gate) return ReadSongCounts(AdventureData(row.AccountId),
            JsonNode.Parse(row.StateJson)!.AsObject(),DungeonCountsWeek(now));
    }

    // Old backpack and vault items stay exactly where they were. They reduce
    // available space but tell us nothing about when the player obtained them.
    // Count only still-existing characters' reservations. Changing weeks must
    // not re-charge a card that was earned before the reset.
    private int SpaceForSongs(CharRow row,AdventureAccount account)
    {
        long occupied=account.Materials.Undying;
        foreach (var other in _file.Characters)
        {
            if (other.AccountId!=row.AccountId ||
                !other.StateJson.Contains("10308807",StringComparison.Ordinal)) continue;
            occupied+=GetInventory(other).Where(p=>p.ItemId==SongId).Sum(p=>p.Count);
            occupied+=GetPersonalCargo(other).Where(p=>p.ItemId==SongId).Sum(p=>p.Count);
            if (other.StateJson.Contains(RaidQueue,StringComparison.Ordinal) &&
                JsonNode.Parse(other.StateJson) is JsonObject root && root[RaidQueue] is JsonObject pending)
                foreach (var (key,_) in pending)
                    if (ReadRaidCard(root,key) is {ReservedSongs: >0} saved) occupied+=saved.ReservedSongs;
            if (occupied>=AccountSongCap) return 0;
        }
        if (_file.AccountCargoItems.TryGetValue(row.AccountId,out var vault) &&
            vault.Contains("10308807",StringComparison.Ordinal))
        {
            var proxy=AccountCargoVirtual(row,AccountCargoSnapshot(row.AccountId));
            occupied+=GetPersonalCargo(proxy).Where(p=>p.ItemId==SongId).Sum(p=>p.Count);
        }
        return (int)Math.Clamp(AccountSongCap-occupied,0,AccountSongCap);
    }

    private int SongAmount(CharRow row,JsonObject state,AdventureAccount account,string week,int amount)
    {
        var used=ReadSongCounts(account,state,week);
        int remaining=Math.Min(AccountSongCap-used.Account,CharacterSongCap-used.Character);
        return Math.Min(Math.Min(remaining,Math.Max(0,amount)),SpaceForSongs(row,account));
    }

    private static AdventureAccount BookSongs(AdventureAccount account,JsonObject state,string week,int count)
    {
        if (count==0) return account;
        var used=ReadSongCounts(account,state,week);
        state[SongWeekKey]=week;
        state[SongEarnedKey]=checked(used.Character+count);
        return account with { SongWeek=week,SongEarned=checked(used.Account+count) };
    }

    // Snapshot for the other raid result screens. The actual grant checks
    // again under the lock, including any other character's outstanding cards.
    internal (uint Item,uint Count)[] PreviewSongs(CharRow row,(uint Item,uint Count)[] items,DateTimeOffset now)
    {
        if (PostgresUp || !items.Any(x=>x.Item==SongId)) return items;
        lock (_gate)
        {
            int wanted=items.Where(x=>x.Item==SongId).Sum(x=>checked((int)x.Count));
            int count=SongAmount(row,JsonNode.Parse(row.StateJson)!.AsObject(),
                AdventureData(row.AccountId),DungeonCountsWeek(now),wanted);
            return LimitSongs(items,count);
        }
    }

    private static (uint Item,uint Count)[] LimitSongs((uint Item,uint Count)[] items,int allowed)
    {
        var result=new List<(uint,uint)>();
        foreach (var p in items)
        {
            if (p.Item!=SongId) result.Add(p);
            else if (allowed>0)
            {
                int count=Math.Min(checked((int)p.Count),allowed);
                result.Add((SongId,(uint)count));
                allowed-=count;
            }
        }
        return result.ToArray();
    }
}

public sealed partial class GameServer
{
    private async Task SendSongCountsAsync(Stream stream,GameSession s)
    {
        var used=_store.SongCounts(s.Selected,DateTimeOffset.UtcNow);
        static byte[] Limit(int count,int cap)
        {
            var list=new List<byte>();
            Wire.PutU16(list,1);
            Wire.PutU32(list,CharStore.SongId);
            Wire.PutU32(list,(uint)count);
            Wire.PutU32(list,(uint)cap);
            return list.ToArray();
        }
        await SendAsync(stream,s,0,1448,Limit(used.Account,CharStore.AccountSongCap),"raid-account-limit1448");
        await SendAsync(stream,s,0,1449,Limit(used.Character,CharStore.CharacterSongCap),"raid-char-limit1449");
    }

    private async Task SyncRaidSongsAsync(Stream stream,GameSession s)
    {
        if (!CurrentPlayer(s) || _store.PostgresUp) return;
        if (s.AdventureOwner==s.Selected!.Id)
            await UpdateAdventureProgressAsync(stream,s);
        else
            await SendAsync(stream,s,0,13,Packets.AradInventory(_store.AdventureMaterials(s.Selected.AccountId)),"raid-materials13");
        await SendSongCountsAsync(stream,s);
    }
}
