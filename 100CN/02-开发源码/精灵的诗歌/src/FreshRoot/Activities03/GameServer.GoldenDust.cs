#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Threading.Tasks;

namespace FreshRoot;

public sealed partial class CharStore
{
    // 原材料扣除和产物先在同一份背包副本上试放。取到有效槽位后才允许和活动账本共同落盘。
    internal static AuctionEdit? GoldenTransfer(CharRow row,
        (uint Reason,int Slot,long TemplateId,long Count)[] costs,uint item,int amount,out int slot,out long count)
    {
        slot=-1;count=0;
        if(amount<=0 || costs.Any(c=>!AllowedBagPosition(row,c.TemplateId,c.Slot)))return null;
        var items=GetInventory(row);
        string source=row.StateJson;
        if(costs.Length!=0)
        {
            var root=PrepareBagRemoval(row,costs,out items);
            if(root==null)return null;
            source=root.ToJsonString();
        }
        else if(item!=GoldenDust.Sand||amount!=1)return null;
        if(!PlaceInBag(row,items,item,amount,out var placed,gear:item==400390008))return null;
        if(WriteReceivedItems(row,source,items) is not {} state)return null;
        slot=placed.Slot;count=placed.Count;
        return new AuctionEdit(row,row with { StateJson=state });
    }
}

public sealed partial class GameServer
{
    private sealed partial record Festival
    {
        public GoldDustProgress DustCN {get;init;}=new();
    }
    private sealed record DustSource(int Role,long Run,uint Map,ushort Actor);
    private sealed record GoldDustProgress
    {
        public int Day {get;init;}=-1;
        public DustSource[] Found {get;init;}=[];
        public int Prayers {get;init;}
        public Dictionary<uint,ShopCount> Shop {get;init;}=new();
        public GoldDustProgress At(int day)=>day>Day?this with{Day=day,Found=[]}:this;
    }
    private sealed class DustRun(int role,long token)
    {
        internal readonly int Role=role;
        internal readonly long Token=token;
        internal readonly HashSet<(uint Map,ushort Actor)> Rolled=new();
        internal readonly Dictionary<uint,DustSource> Pending=new();
    }

    private async Task PublishDustAsync(Stream stream,GameSession s)
    {
        if(!CurrentPlayer(s)||s.Selected is not {} row||_store.PostgresUp||!VisibleTogether(GoldenDust.Event))return;
        var state=await EnsureAuctionStateAsync();
        GoldDustProgress book;
        await _auctionLock.WaitAsync();
        try
        {
            if(!CurrentPlayer(s)||s.Selected?.Id!=row.Id||!VisibleTogether(GoldenDust.Event))return;
            book=ReadFestival(state,row.AccountId).DustCN.At(FestivalDay(DateTimeOffset.UtcNow));
        }
        finally{_auctionLock.Release();}
        var clock=Clock03(s,row.Id);
        clock.DustDay=book.Day;
        // The NPC uses the prayer count. No drop-counter HUD is active.
        await SendAsync(stream,s,0,1565,[..BitConverter.GetBytes(book.Prayers),0,0,0,0],"golden-dust-total1565");
    }

    private async Task<DungeonGroundDrop[]> RollDustAsync(GameSession s,ushort actor)
    {
        if(_store.PostgresUp||s.Phase!="Dungeon"||!CurrentPlayer(s)||s.Selected is not {} row||
            s.DungeonEnteredAt==default||s.SettlementPublished||s.ForestRun!=null||
            s.SpecialRunKind!=0||s.MiangRun!=null||s.SiroccoChallenge!=null||
            !Activities.Enabled(GoldenDust.Event)||Packets.IsExtendedFriend(s.MapId,actor)||
            !ActivityRecommended(s,row,false))return [];
        uint map=s.MapId;
        var mob=RoomMonstersFor(s).FirstOrDefault(m=>m.Item1==actor);
        if(mob.Item2 is 0 or KnightMonster03 or 109011603 or 56718||mob.Item4==5||mob.Item5==1)return [];
        long token=s.DungeonEnteredAt.UtcTicks;
        var clock=Clock03(s,row.Id);
        if(clock.DustRoom is not {} room||room.Token!=token||room.Role!=row.Id)
            clock.DustRoom=room=new(row.Id,token);
        // 原版没有留下国服掉率文件。每只推荐图敌人单独抽一次；每天只按实际拾取的数量封顶。
        if(!room.Rolled.Add((map,actor))||RandomNumberGenerator.GetInt32(10)!=0)return [];
        var state=await EnsureAuctionStateAsync();
        await _auctionLock.WaitAsync();
        try
        {
            if(!CurrentPlayer(s)||s.Selected?.Id!=row.Id||!Activities.Enabled(GoldenDust.Event)||
                room!=clock.DustRoom||s.MapId!=map||s.DungeonEnteredAt.UtcTicks!=token)return [];
            int day=FestivalDay(DateTimeOffset.UtcNow);
            var progress=ReadFestival(state,row.AccountId).DustCN.At(day);
            var source=new DustSource(row.Id,token,map,actor);
            int pending=room.Pending.Count(pair=>pair.Value.Map==map && s.GroundDrops.TryGetValue(pair.Key,out var seen)&&!seen.Picked);
            if(day!=progress.Day||progress.Found.Length+pending>=GoldenDust.Cap||progress.Found.Contains(source))return [];
            int scene=3500+s.GroundDrops.Count;
            while(scene<ushort.MaxValue&&s.GroundDrops.Values.Any(d=>d.Scene==scene))scene++;
            if(scene>=ushort.MaxValue)return [];
            uint key;
            do{key=(uint)RandomNumberGenerator.GetInt32(1000000,int.MaxValue);}
            while(s.GroundDrops.ContainsKey(key)||room.Pending.ContainsKey(key));
            var drop=new DungeonGroundDrop(key,(ushort)scene,GoldenDust.Sand,1,map);
            room.Pending[key]=source;
            s.GroundDrops[key]=drop;
            return [drop];
        }
        finally{_auctionLock.Release();}
    }

    private async Task<bool> ReceiveDustAsync(GameSession s,DungeonGroundDrop drop)
    {
        if(!CurrentPlayer(s)||s.Selected is not {} row||!_clocks03.TryGetValue(s,out var clock)||
            clock.DustRoom is not {} room || room.Role!=row.Id||room.Token!=s.DungeonEnteredAt.UtcTicks||
            s.Phase!="Dungeon"||drop.Map!=s.MapId||drop.Picked||drop.Count!=1||
            !room.Pending.TryGetValue(drop.Key,out var source)||source.Map!=s.MapId||
            !s.GroundDrops.TryGetValue(drop.Key,out var actual)||drop!=actual)return false;
        var state=await EnsureAuctionStateAsync();
        await _auctionLock.WaitAsync();
        try
        {
            if(!CurrentPlayer(s)||s.Selected!=row||clock.DustRoom!=room||!Activities.Enabled(GoldenDust.Event))return false;
            int day=FestivalDay(DateTimeOffset.UtcNow);
            var old=ReadFestival(state,row.AccountId);
            var progress=old.DustCN.At(day);
            if(progress.Day!=day||progress.Found.Length>=GoldenDust.Cap||progress.Found.Contains(source)||
                CharStore.GoldenTransfer(row,[],GoldenDust.Sand,1,out int slot,out _) is not {} edit)return false;
            var change=BeginAuctionChange(state);
            change.Added.Festivals[row.AccountId]=old with{DustCN=progress with{Found=[..progress.Found,source]}};
            if(!CommitAuctionChange(state,change,edit))return false;
            ApplyTicketRow(s,edit.After);
            room.Pending.Remove(drop.Key);
            s.GroundDrops[drop.Key]=drop with{Picked=true,Slot=slot};
            return true;
        }
        finally{_auctionLock.Release();}
    }

    private async Task PickDustAsync(Stream stream,GameSession s,DungeonGroundDrop drop)
    {
        var before=s.Selected;
        if(before==null||!await ReceiveDustAsync(s,drop))
        {
            await SendAsync(stream,s,1,43,Packets.Fail(22),"dust-deferred43");
            if(!drop.Picked)await ActivityFeedbackAsync(stream,s,"黄金之沙 · 请检查消耗栏空位、活动开关和每日 50 份收集上限。");
            return;
        }
        var actual=s.GroundDrops[drop.Key];
        await SendQuestInventoryChangesAsync(stream,s,before,s.Selected!);
        await SendAsync(stream,s,1,43,[1],"dust-pick43");
        await SendAsync(stream,s,0,39,Packets.GroundPicked(actual,(ushort)before.Id,actual.Slot),"dust-ground39");
        await PublishDustAsync(stream,s);
    }

    private async Task PrayDustAsync(Stream stream,GameSession s,byte[] body)
    {
        int prize=-1,total=0;
        // 018D4F46、018D4F74 将两个材料所在背包格写入长 21 字节对象的末 8 字节。
        // 只由已登录角色的真实格子解析颜色。每次祈愿都消耗两颗，不能用同一颗抵两次。
        bool ok=body.Length==21 && s.Town==38 && s.Area==1 && s.SpecialRunKind==0 &&
            await FestivalOperationAsync(stream,s,GoldenDust.Event,(row,old,day)=>
            {
                int a=BitConverter.ToInt32(body,13),b=BitConverter.ToInt32(body,17);
                var bag=CharStore.GetInventory(row);
                var first=bag.FirstOrDefault(i=>i.Slot==a);
                var second=bag.FirstOrDefault(i=>i.Slot==b);
                if(first.ItemId is <490009250 or >490009254 || second.ItemId is <490009250 or >490009254)return null;
                int x=Array.IndexOf(GoldenDust.Eyes,(int)first.ItemId),y=Array.IndexOf(GoldenDust.Eyes,(int)second.ItemId);
                if(x<0||y<0)return null;
                prize=GoldenDust.Pairs[5*x+y];
                (uint,int,long,long)[] costs=a==b?[(0,a,first.ItemId,2)]:[(0,a,first.ItemId,1),(0,b,second.ItemId,1)];
                if(CharStore.GoldenTransfer(row,costs,(uint)prize,1,out _,out _) is not {} edit)return null;
                var progress=old.DustCN.At(day);
                if(day!=progress.Day||progress.Prayers is <0 or int.MaxValue)return null;
                total=progress.Prayers+1;
                Letter[] letters=GoldenDust.Steps.Where(t=>t.Total==total).Select(t=>new Letter(
                    "探险迷妹","黄金之沙 神秘之瞳",$"累计祈愿 {total} 次，附件为{FestivalName(t.Reward)}。",t.Reward,1)).ToArray();
                return new(old with { DustCN=progress with { Prayers=total } },edit,letters);
            });
        await SendAsync(stream,s,1,1443,[(byte)(ok?1:0),..BitConverter.GetBytes(ok?prize:-1),0,0,0,0],"golden-dust-pray1443");
        if(ok)await PublishDustAsync(stream,s);
        await ActivityFeedbackAsync(stream,s,ok?$"黄金之沙 · 真理之光礼盒已放入背包，已累计祈愿 {total} 次。"
            :"黄金之沙 · 请在赛丽亚房间选两颗未锁定的眼瞳，保留消耗栏空位。未扣材料。");
    }

    private async Task BuyDustAsync(Stream stream,GameSession s,byte[] body)
    {
        uint item=BitConverter.ToUInt32(body),qty=BitConverter.ToUInt32(body,4);
        int slot=-1;long count=0;
        bool ok=BitConverter.ToUInt32(body,8)==400000030 && BitConverter.ToUInt32(body,12)==20472 &&
            s.Town==38 && s.Area==1 && qty is >0 and <=999 && GoldenDust.Offers.TryGetValue(item,out var offer) &&
            await FestivalOperationAsync(stream,s,GoldenDust.Event,(row,old,day)=>
            {
                var progress=old.DustCN.At(day);
                int period=offer.Weekly?(day-3)/7:0;
                var bought=progress.Shop.GetValueOrDefault(item);
                int used=bought?.Period==period?bought.Quantity:0;
                if(progress.Day!=day||bought?.Period>period||used<0||offer.Limit>0&&qty>offer.Limit-used)return null;
                int left=offer.Cost*(int)qty;
                var lines=new List<(uint,int,long,long)>();
                foreach(var stack in CharStore.GetInventory(row).Where(i=>i.ItemId==GoldenDust.Light&&i.Count>0&&
                    !CharStore.LockedInBag(row,i.Slot)).OrderBy(i=>i.Slot))
                {
                    int take=(int)Math.Min(left,stack.Count);
                    lines.Add((0,stack.Slot,stack.ItemId,take));left-=take;if(left==0)break;
                }
                if(left!=0||CharStore.GoldenTransfer(row,lines.ToArray(),item,(int)qty,out slot,out count) is not {} edit)return null;
                if(offer.Limit>0) progress=progress with{Shop=new(progress.Shop){[item]=new(period,used+(int)qty)}};
                return new(old with{DustCN=progress},edit,[]);
            });
        await SendActivitySale03Async(stream,s,ok,item,slot,count,"golden-dust");
        await ActivityFeedbackAsync(stream,s,ok?$"探险迷妹 · 已兑换 {qty} 件，物品已存入背包。":
            "探险迷妹 · 请核对真理之光、账号限购、商店位置和背包空间，未扣材料。");
    }
}
