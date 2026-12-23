#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;

namespace FreshRoot;

internal static partial class DarkDimensionCN
{
    internal const uint SantoriniShop=100000330, QuestMerchant=100000534, Merchant=100000551;
    internal const long StageBox=490016958, EpicJar=490016963;
    internal static bool Weekly(long item) =>
        item is >=490016958 and <=490016966 or 490016969 or >=490017043 and <=490017077;

    // 7 templates per product. The item, upgrade field and row are linked.
    internal static bool RemodelGift(long item) => item is >=490017043 and <=490017077;
    internal static int RemodelStep(long box) => RemodelGift(box) ? (int)(box-490017043)%7+1 : 0;
    internal static long RemodelItem(long box) => RemodelGift(box) ? ((box-490017043)/7) switch
    {
        0=>100070753,1=>100060818,2=>100312944,3=>100390412,4=>400310402,_=>0
    } : 0;
}

public sealed partial class CharStore
{
    private static string? ApplyDarkProduct(CharRow row,GiftCatalog.Plan plan,string state)
    {
        if (!DarkDimensionCN.RemodelGift(plan.Source) || plan.OpenCount!=1 ||
            plan.Rewards.Count!=1 || plan.Rewards[0] is not {Kind:"equipment",Count:1,Forge:0} reward ||
            reward.Item!=DarkDimensionCN.RemodelItem(plan.Source) ||
            reward.Upgrade!=DarkDimensionCN.RemodelStep(plan.Source)) return null;
        var used=GetInventory(row).Select(e=>e.Slot).ToHashSet();
        var target=plan.Inventory.Where(e=>e.Slot is >=9 and <=64 && !used.Contains(e.Slot) &&
            e.ItemId==reward.Item && e.Count==1).ToArray();
        if (target.Length!=1) return null;
        int slot=target[0].Slot;
        var craft=GetCraftState(row with {StateJson=state});
        craft[slot]=new CraftState(reward.Item,Upgrade:reward.Upgrade);
        var next=WithCraftState(state,craft);
        return GetCraftState(row with {StateJson=next}).TryGetValue(slot,out var stored) &&
            stored.Item==reward.Item && stored.Upgrade==reward.Upgrade ? next : null;
    }

    internal static AuctionEdit? PaySantorini(CharRow row,uint item,uint quantity,out int slot,out long total)
    {
        slot=-1; total=0;
        if (!DarkDimensionCN.Offers.TryGetValue((row.Job,item),out var price) ||
            quantity==0 || quantity>int.MaxValue/price.Count || price.Equipment && quantity!=1) return null;
        int due=checked((int)quantity*price.Count);
        var costs=new List<(uint,int,long,long)>();
        foreach (var entry in GetInventory(row).OrderBy(e=>e.Slot))
        {
            if (entry.ItemId!=price.Currency || entry.Count<1 ||
                !AllowedBagPosition(row,entry.ItemId,entry.Slot) || LockedInBag(row,entry.Slot)) continue;
            int used=(int)Math.Min(due,entry.Count);
            costs.Add((0,entry.Slot,entry.ItemId,used));
            due-=used;
            if (due==0) break;
        }
        if (due!=0) return null;
        var root=PrepareBagRemoval(row,costs,out var after);
        if (root==null || !PlaceInBag(row,after,item,quantity,out var result,gear:price.Equipment))return null;
        var state=WriteReceivedItems(row,root.ToJsonString(),after);
        if (state==null) return null;
        var saved=row with {StateJson=state};
        if (!GetInventory(saved).OrderBy(e=>e.Slot).SequenceEqual(after.OrderBy(e=>e.Slot)))return null;
        slot=result.Slot; total=result.Count;
        return new(row,saved);
    }
}

public sealed partial class GameServer
{
    private async Task BuySantoriniAsync(Stream stream,GameSession s,byte[] body)
    {
        uint item=BitConverter.ToUInt32(body,0), quantity=BitConverter.ToUInt32(body,4);
        uint npc=BitConverter.ToUInt32(body,12);
        var before=s.Selected;
        int slot=-1;
        long total=0;
        bool ok=BitConverter.ToUInt32(body,8)==DarkDimensionCN.SantoriniShop &&
            await FestivalOperationAsync(stream,s,2552,(row,old,day)=>
            {
                if (row!=before || row.Level<100 || Math.Abs((long)s.X-914)>180 ||
                    Math.Abs((long)s.Y-237)>100) return null;
                // Both town maps have a Santorini at 914,237. Their NPC
                // numbers and the required quest are distinct.
                if (npc==DarkDimensionCN.Merchant)
                {
                    if (s.Town!=79 || s.Area!=1 || !DarkShip(s))return null;
                }
                else if (npc!=DarkDimensionCN.QuestMerchant || s.Town!=77 || s.Area!=0 ||
                         !QuestCatalog.EffectiveCompleted(row).Contains(12211u)) return null;
                var edit=CharStore.PaySantorini(row,item,quantity,out slot,out total);
                return edit==null ? null : new(old,edit,[]);
            });
        if (!ok || s.Selected is not {} after)
        {
            await SendAsync(stream,s,1,21,new byte[]{0,4,0},"santorini-rejected21");
            return;
        }
        var ack=new List<byte>{1};
        Wire.PutU32(ack,(uint)CharStore.GetGold(after));
        Wire.PutU32(ack,0); Wire.PutU32(ack,0);
        Wire.PutU32(ack,(uint)CharStore.GetCera(after));
        ack.AddRange(Packets.UpdateItem14(slot,item,total,CharStore.GetUnsealed(after),
            CharStore.GetDurability(after)).AsSpan(3).ToArray());
        ack.Add(0);
        await SendAsync(stream,s,1,21,ack.ToArray(),"santorini21");
    }
}
