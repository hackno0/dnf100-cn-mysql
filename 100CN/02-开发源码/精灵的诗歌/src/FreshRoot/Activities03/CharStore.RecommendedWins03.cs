#nullable enable
using System;
using System.Collections.Generic;
using System.Linq;

namespace FreshRoot;

public sealed partial class CharStore
{
    // Only the result of the original clear is recorded. Reconciliation does
    // not need a live character, inventory or a reconstructed dungeon session.
    internal sealed record RecommendedWin03(int Character,long Entry,uint Dungeon,int Day,
        bool Jar,bool Panda,bool Flower,bool Stamp,bool Sky,DateTimeOffset? StampStart,long Sequence=0,
        bool Tree=false,bool Journey=false,bool Weekly=false)
    {
        // Consumed by the local character commit itself. Never repeat a pass
        // objective when recovering the independent Festival entry later.
        [System.Text.Json.Serialization.JsonIgnore]
        internal byte? PassRank { get; init; }
    }

    // An acknowledgement only lets the NEXT ordinary write discard delivered
    // entries. Losing this cache on restart is safe: Festival owns the cursor.
    private readonly Dictionary<string,long> _recommendedAck03=new();

    internal static bool SeparateClearCounter03(uint dungeon) =>
        IsOculusDungeon(dungeon) || IsFiendWarDungeon(dungeon);

    private AdventureAccount PlanRecommendedWin03(GameSession s,CharRow row,AdventureAccount data,
        RecommendedWin03 win)
    {
        if(!win.Jar && !win.Panda && !win.Flower && !win.Stamp && !win.Sky &&
            !win.Tree && !win.Journey && !win.Weekly)return data;
        if(PostgresUp || !s.SettlementStarted || row.AccountId!=s.Account || row.Id!=win.Character ||
            s.DungeonId!=win.Dungeon || s.DungeonEnteredAt==default || s.DungeonEnteredAt.UtcTicks!=win.Entry)
            return data;
        var prior=data.RecommendedWins ?? [];
        if(prior.Any(p=>p.Character==win.Character && p.Entry==win.Entry))return data;
        long ack=_recommendedAck03.GetValueOrDefault(row.AccountId);
        long sequence=checked(Math.Max(prior.LastOrDefault()?.Sequence ?? 0,ack)+1);
        return data with {RecommendedWins=[..prior.Where(p=>p.Sequence>ack),win with {Sequence=sequence}]};
    }

    internal RecommendedWin03[] RecommendedReceipts03(string account)
    {
        lock(_gate)
        {
            var saved=_file.AdventureAccounts.GetValueOrDefault(account)?.RecommendedWins;
            if(saved is not {Length:>0})return [];
            long ack=_recommendedAck03.GetValueOrDefault(account);
            return saved.Where(p=>p.Sequence>ack).ToArray();
        }
    }

    internal void AcknowledgeRecommended03(string account,long sequence)
    {
        lock(_gate)
        {
            if(sequence>_recommendedAck03.GetValueOrDefault(account))_recommendedAck03[account]=sequence;
        }
    }
}
