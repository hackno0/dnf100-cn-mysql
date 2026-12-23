#nullable enable
using System;
using System.IO;
using System.Linq;
using System.Collections.Generic;
using System.Threading.Tasks;

namespace FreshRoot;

public sealed partial class CharStore
{
    // C21 只接收商品和数量。价格、货币和点券到账数都取自本次合包。
    // 消耗跨堆时跳过锁定格。只有商品可完整放入或钱包可完整到账才提交一次。
    private NpcBuyResult? ExchangeModItem(CharRow row,LevelShops.Offer offer,uint quantity,long cost)
    {
        if (PostgresUp || cost is <=0 or >int.MaxValue || ModCatalog.Coin(offer.Material)==null)
            return null;
        int gold=GetGold(row), cera=GetCera(row);
        long added=(long)quantity*offer.Cera;
        if (added<0 || added>int.MaxValue-cera) return null;
        var inv=GetInventory(row);
        var old=inv.Where(i=>i.ItemId==offer.Material).ToArray();
        if (old.Length==0 || old.Any(i=>i.Count<=0 || !AllowedBagPosition(row,i.ItemId,i.Slot)) ||
            inv.Select(i=>i.Slot).Distinct().Count()!=inv.Count ||
            !ConsumeQuestItems(row,inv,[(int)offer.Material,(int)cost],ref gold)) return null;

        int slot;
        long item,count;
        if (added==0)
        {
            if (!ModCatalog.Data.Gifts.ContainsKey(offer.Item) ||
                !PlaceInBag(row,inv,offer.Item,quantity,out var gift) ||
                gift.Count>offer.Limit || LockedInBag(row,gift.Slot)) return null;
            slot=gift.Slot; item=offer.Item; count=gift.Count;
        }
        else
        {
            // A21 必带一个物品行。直接兑换只回写变动的材料格，不创建一张可再次使用的券。
            slot=old.First(i=>!inv.Contains(i)).Slot;
            count=inv.FirstOrDefault(i=>i.Slot==slot).Count;
            item=count>0 ? offer.Material : uint.MaxValue;
        }
        if (old.Sum(i=>i.Count)-inv.Where(i=>i.ItemId==offer.Material).Sum(i=>i.Count)!=cost ||
            WriteReceivedItems(row,row.StateJson,inv) is not {} next) return null;
        if (added>0) next=WithCera(next,cera+(int)added);
        var check=row with {StateJson=next};
        if (GetGold(check)!=GetGold(row) || GetCera(check)!=cera+added ||
            CommitCharacterState(row,next) is not {} saved) return null;
        return new(saved,slot,item,count);
    }
}

public sealed partial class GameServer
{
    // 只在相应副本确认首次击败后调用。原有战利品独立结算，不受装备、金币和活动倍率影响。
    private IEnumerable<long> RollModCoins(GameSession s)
    {
        if (ModCatalog.Data.Coins is not {} coins || _store.PostgresUp || !CurrentPlayer(s) ||
            s.Phase!="Dungeon" || s.DungeonId==0 || s.MapId==0 || s.DungeonEnteredAt==default) yield break;
        foreach (var (item,coin) in coins)
            if (coin.DropPerTenThousand>0 && Random.Shared.Next(10000)<coin.DropPerTenThousand)
                yield return item;
    }

    private List<DungeonGroundDrop> AddModDrops(GameSession s,List<DungeonGroundDrop> drops)
    {
        foreach (long item in RollModCoins(s))
        {
            int scene=10000+s.GroundDrops.Count;
            while (scene<ushort.MaxValue && s.GroundDrops.Values.Any(v=>v.Scene==scene)) scene++;
            if (scene>=ushort.MaxValue) break;
            uint key;
            do key=(uint)Random.Shared.Next(1000000,int.MaxValue);
            while (s.GroundDrops.ContainsKey(key));
            var drop=new DungeonGroundDrop(key,(ushort)scene,item,1,s.MapId)
            {
                CoinSource=(s.Selected!.Id,s.DungeonEnteredAt.UtcTicks,s.DungeonId,s.Room)
            };
            s.GroundDrops.Add(key,drop);
            drops.Add(drop);
        }
        return drops;
    }

    private byte[] EnemyGround(GameSession s,bool defeated,ushort actor,ushort owner,IEnumerable<DungeonGroundDrop> drops)
    {
        if (!defeated || ModCatalog.Data.Coins==null) return Packets.GroundDeath(actor,owner,drops);
        return Packets.GroundDeath(actor,owner,AddModDrops(s,drops as List<DungeonGroundDrop> ?? drops.ToList()));
    }

    // N38 的地面实例只允许本次进入、本人、当前房间使用，C43 和一键拾取共用。
    // 不把兑换币交给只认识玉荣、红玉石、次元遗物或专属活动材料的处理器。
    private async Task<bool> PickModCoinAsync(Stream stream,GameSession s,byte[] body)
    {
        if (body.Length<4 || !s.GroundDrops.TryGetValue(BitConverter.ToUInt32(body),out var drop) ||
            drop.CoinSource is not {} from) return false;
        if (!CurrentPlayer(s) || s.Selected is not {} before || s.PlayerDead || s.Phase!="Dungeon" ||
            from!=(before.Id,s.DungeonEnteredAt.UtcTicks,s.DungeonId,s.Room) || drop.Map!=s.MapId ||
            drop.Raw!=null || drop.Count!=1 || ModCatalog.Coin(drop.Item)==null ||
            (s.MiangRun!=null && !s.MiangRun.Active(s)) ||
            (NeoDimensionCN.Dungeon(s.DungeonId) && s.Neo?.Ready(s)!=true) ||
            (RubyFloor03.Managed(s.DungeonId) && RubyFloor03.Find(s)?.InRoom(s)!=true) ||
            (Sanctuary.Handles(s.DungeonId) && (s.SanctuaryRun is not {} holy || !holy.Active(s) || !SanctuaryOpen(holy))) ||
            (SiroccoChallengeDungeons.IsChallengeDungeon(s.DungeonId) &&
                (s.SiroccoChallenge is not {} run || run.CharId!=before.Id ||
                 run.CurrentDungeon!=s.DungeonId || run.Expired(DateTimeOffset.UtcNow))))
        {
            await SendAsync(stream,s,1,43,Packets.Fail(22),"mod-coin-expired43");
            return true;
        }
        if (!drop.Picked)
        {
            string receipt=$"pickup:{from.Run}:{drop.Key}";
            var saved=_store.GrantDungeonLoot(before,receipt,[(drop.Item,1L)]);
            if (saved==null || saved==before)
            {
                await SendAsync(stream,s,1,43,Packets.Fail(22),"mod-coin-pending43");
                await ActivityFeedbackAsync(stream,s,"兑换币未拾取，请检查材料栏空位，在原房间重新拾取。");
                return true;
            }
            var old=CharStore.GetInventory(before);
            var next=CharStore.GetInventory(saved).Single(i=>i.ItemId==drop.Item && !old.Contains(i));
            ApplyTicketRow(s,saved);
            s.GroundDrops[drop.Key]=drop=drop with {Picked=true,Slot=next.Slot};
            await UpdateJourneyAsync(s,JourneyFact.Pickup,item:drop.Item);
            await SendAsync(stream,s,0,14,Packets.UpdateItem14(next.Slot,next.ItemId,next.Count),"mod-coin-item14");
        }
        await SendAsync(stream,s,1,43,[1],"mod-coin-pick43");
        await SendAsync(stream,s,0,39,Packets.GroundPicked(drop,(ushort)before.Id,drop.Slot),"mod-coin-remove39");
        return true;
    }

    // 禁止常规拾取、自动切层或使用固定死亡包的场景，在其实际击杀确认点直接交付实物。
    private async Task DirectModDropsAsync(Stream stream,GameSession s,uint actor,int stage=0)
    {
        if (ModCatalog.Data.Coins==null) return;
        foreach (long item in RollModCoins(s))
        {
            var row=s.Selected!;
            string key=$"mod-drop:{s.DungeonEnteredAt.UtcTicks}:{s.MapId}:{s.Room}:{stage}:{actor}:{item}";
            var saved=_store.GrantDungeonLoot(row,key,[(item,1L)]);
            if (saved==row) continue;
            if (saved!=null)
            {
                ApplyTicketRow(s,saved);
                await SendQuestInventoryChangesAsync(stream,s,row,saved);
                await ActivityFeedbackAsync(stream,s,"怪物掉落兑换币 ×1，已放入材料栏。");
                continue;
            }
            var state=await EnsureAuctionStateAsync();
            await _auctionLock.WaitAsync();
            try
            {
                if (!CurrentPlayer(s) || s.Selected!=row || _store.FindCharacter(row.Id)!=row) return;
                AppendAuctionMail(state,row.Id,row.AccountId,"赛丽亚","地下城掉落","材料栏已满，兑换币已随信送达。",0,0,[(item,1L)]);
            }
            finally { _auctionLock.Release(); }
            await AlarmMailboxAsync(row.Id);
            await ActivityFeedbackAsync(stream,s,"材料栏已满，掉落的兑换币已寄到当前角色邮箱。");
        }
    }
}
