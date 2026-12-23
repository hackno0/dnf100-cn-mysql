#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Threading.Tasks;

namespace FreshRoot;

internal static partial class NeoDimensionCN
{
    // 本版预览页只提供可出物品。59 份原怪物表均无活动数值，集中保留单机适配概率。
    // 普通怪 1/8 出一片，领主出一片和一件本关遗物。特殊遗物每件权重为普通遗物一半。
    internal const int PieceRoll=8;
    internal static byte[] Available(Run run) => Rewards[RewardPage[run.Source.Dungeon][run.Stage-1]];
    internal static Relic RandomRelic(Run run)
    {
        var pool=Available(run);
        static int Weight(byte code) => Items[code-1].Group.Length==0 ? 2 : 1;
        int pick=RandomNumberGenerator.GetInt32(pool.Sum(Weight));
        foreach (byte code in pool)
            if ((pick-=Weight(code))<0) return Items[code-1];
        throw new InvalidDataException("次元遗物奖励页为空");
    }
}

public sealed partial class GameServer
{
    private static DungeonGroundDrop[] NeoLoot(GameSession s,uint actor)
    {
        if (s.Neo is not {} run || !run.Ready(s) || s.SettlementStarted ||
            s.KilledByMap.TryGetValue(s.MapId,out var killed) && killed.Contains(actor)) return [];
        int original=run.Monster(s,actor);
        if (original==0) return [];
        bool boss=original<0 && s.MapId==run.Source.Boss;
        var loot=new List<DungeonGroundDrop>(2);
        void Add(long item)
        {
            uint key;
            do key=(uint)RandomNumberGenerator.GetInt32(10000,int.MaxValue);
            while (s.GroundDrops.ContainsKey(key));
            var drop=new DungeonGroundDrop(key,checked((ushort)(3200+s.GroundDrops.Count)),item,1,s.MapId);
            s.GroundDrops.Add(key,drop);
            loot.Add(drop);
        }
        if (boss || RandomNumberGenerator.GetInt32(NeoDimensionCN.PieceRoll)==0) Add(NeoDimensionCN.Fragment);
        if (boss) Add(NeoDimensionCN.RandomRelic(run).Ticket);
        return loot.ToArray();
    }

    private async Task<bool> AddNeoDropAsync(GameSession s,NeoDimensionCN.Run run,CharRow row,DungeonGroundDrop drop)
    {
        var state=await EnsureAuctionStateAsync();
        await _auctionLock.WaitAsync();
        try
        {
            if (!NeoUnlocked(s) || row!=s.Selected || !run.Ready(s) || drop.Map!=s.MapId || drop.Picked ||
                drop.Count!=1 || drop.Raw!=null || !s.GroundDrops.TryGetValue(drop.Key,out var match) || match!=drop)
                return false;
            var old=ReadFestival(state,row.AccountId);
            if (old.Neo is not {} book || !book.Entries.TryGetValue(row.Id,out var record) || record.Token!=run.Token)
                return false;
            if (record.Collected.Contains(drop.Key)) return true;
            CharStore.AuctionEdit? edit=null;
            if (drop.Item==NeoDimensionCN.Fragment)
            {
                edit=_store.FestivalCredit(row,NeoDimensionCN.Fragment,1);
                if (edit==null) return false;
            }
            else
            {
                if (!NeoDimensionCN.Tickets.TryGetValue(drop.Item,out var relic) ||
                    !NeoDimensionCN.Available(run).Contains(relic.Code) || book.Store(relic.Code) is not {} plus) return false;
                book=plus;
            }
            var got=new HashSet<uint>(record.Collected){drop.Key};
            var change=BeginAuctionChange(state);
            change.Added.Festivals[row.AccountId]=old with { Neo=book.Put(row.Id,record with {Collected=got}) };
            return edit==null ? CommitAuctionChange(state,change) : CommitAuctionChange(state,change,edit);
        }
        finally { _auctionLock.Release(); }
    }

    private async Task PickNeoAsync(Stream stream,GameSession s,byte[] body)
    {
        if (body.Length<4 || !CurrentPlayer(s) || s.Selected is not {} row || s.Neo is not {} run ||
            !run.Ready(s) || !s.GroundDrops.TryGetValue(BitConverter.ToUInt32(body,0),out var drop) ||
            drop.Map!=s.MapId)
        {
            await SendAsync(stream,s,1,43,Packets.Fail(22),"neo-unknown43");
            return;
        }
        if (!drop.Picked)
        {
            if (!await AddNeoDropAsync(s,run,row,drop))
            {
                await SendAsync(stream,s,1,43,Packets.Fail(22),"neo-pick-retry43");
                if (s.Selected?.Id==row.Id)
                    await ActivityFeedbackAsync(stream,s,"拾取未保存，物品仍在地面。请检查遗物容量和活动状态。");
                return;
            }
            s.GroundDrops[drop.Key]=drop=drop with {Picked=true,Slot=0};
            if (drop.Item==NeoDimensionCN.Fragment) await UpdateAdventureProgressAsync(stream,s);
            else
            {
                await PublishNeoAsync(stream,s);
                await ActivityFeedbackAsync(stream,s,$"魂·异界 · {FestivalName(drop.Item)} ×1 已存入账号遗物栏，按 M 查看。");
            }
        }
        await SendAsync(stream,s,1,43,new byte[]{1},"neo-item43");
        await SendAsync(stream,s,0,39,Packets.GroundPicked(drop,(ushort)row.Id,0),"neo-picked39");
    }
}
