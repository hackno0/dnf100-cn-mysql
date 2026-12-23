#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;

namespace FreshRoot;

internal static partial class NeoDimensionCN
{
    // 138 is the destination of [town movable area] in all four 2022 ship maps.
    internal const uint Town=138;
    internal const int InnX=814, InnY=246;
    internal static readonly Dictionary<long,uint> Beads=new()
    {
        [490025087]=10319782,[490025088]=10312959,[490025089]=490021388,
        [490025090]=490021390,[490025091]=490021392,[490025092]=490021394,
        [490025093]=10317423,[490025190]=10312957,[490025191]=10312955
    };
    internal static bool Supply(long item) =>
        item is >=490025082 and <=490025103 or 490025190 or 490025191 or 490025192 or 490025137 or 490025138 ||
        Gift(item) || Jar(item) || Tickets.ContainsKey(item);

    internal static bool Shop(uint shop,uint npc) => shop is >=400000216 and <=400000225 ||
        npc is 400001345 or 400001346 or >=400001394 and <=400001401;

    internal static int Shelf(int level) => level switch { >=50=>4,>=32=>3,>=23=>2,>=9=>1,_=>0 };
    internal static uint Captain(bool ship,int level)
    {
        int n=Shelf(level);
        if (ship) return n==0 ? 400001345u : (uint)(400001393+n);
        return n==0 ? 400001346u : (uint)(400001397+n);
    }
    internal static uint Counter(bool ship,int level)
    {
        int n=Shelf(level);
        if (ship) return n==4 ? 400000216u : (uint)(400000217+n);
        return (uint)(400000221+n);
    }
    internal static bool AtCaptain(GameSession s,bool ship) => s.Phase=="Town" &&
        s.Town==(ship ? Town : 38u) && s.Area==1 &&
        Math.Abs((long)s.X-(ship ? 1449 : InnX))<=190 &&
        Math.Abs((long)s.Y-(ship ? 161 : InnY))<=110;
}

public sealed partial class GameServer
{
    private async Task BuyNeoAsync(Stream stream,GameSession s,byte[] body)
    {
        uint item=BitConverter.ToUInt32(body,0), qty=BitConverter.ToUInt32(body,4);
        uint shop=BitConverter.ToUInt32(body,8), npc=BitConverter.ToUInt32(body,12);
        var owner=s.Selected;
        int slot=-1;
        long count=0;
        string reason="请完成船长鲁特的引导任务，在活动开放时到他身旁购买。";
        bool ship=s.Town==NeoDimensionCN.Town;
        bool Near() => NeoDimensionCN.AtCaptain(s,ship) && (!ship || NeoChannel(s)) && NeoUnlocked(s);
        bool ok=NeoDimensionCN.Goods.TryGetValue(item,out var offer) && Near() &&
            qty>0 && qty<=int.MaxValue/offer.Price &&
            await FestivalOperationAsync(stream,s,NeoDimensionCN.Event,(row,old,day)=>
            {
                if (owner!=row || !Near() || old.Neo?.Day>day) return null;
                var book=(old.Neo ?? new NeoDimensionCN.Book()).ForDay(day);
                reason="货架已更新，请重新与船长对话。";
                if (NeoDimensionCN.Captain(ship,book.Level)!=npc || NeoDimensionCN.Counter(ship,book.Level)!=shop)
                    return null;
                reason=$"需要次元等级 {offer.Level}。";
                if (book.Level<offer.Level) return null;
                // 两名船长和各等级货架共用购买记录。周四清掉的只有 weekly 项。
                int week=(day-3)/7;
                if (week<book.Week) return null;
                var orders=new Dictionary<uint,int>(book.Purchases);
                if (book.Week!=week)
                    foreach (var product in NeoDimensionCN.Goods.Values.Where(v=>v.Weekly)) orders.Remove(product.Item);
                if (offer.Limit>0)
                {
                    int remaining=Math.Max(0,offer.Limit-orders.GetValueOrDefault(item));
                    string period=offer.Weekly?"本周":"本账号";
                    reason=$"{offer.Name} {period}还可兑换 {remaining} 件。";
                    if (qty>remaining) return null;
                    orders[item]=orders.GetValueOrDefault(item)+(int)qty;
                }
                int paid=offer.Price*(int)qty;
                reason=$"需要{FestivalName(offer.Currency)} ×{paid}，请核对余额和背包空间。";
                var edit=_store.FestivalExchange(row,[(offer.Currency,paid,null)],item,(int)qty);
                if (edit==null) return null;
                var prior=CharStore.GetInventory(row);
                var changes=CharStore.GetInventory(edit.After).Where(i=>i.ItemId==item && !prior.Contains(i)).ToArray();
                if (changes.Length!=1) return null;
                slot=changes[0].Slot;
                count=changes[0].Count;
                var updated=book with {Week=week,Purchases=orders};
                return new(old with {Neo=updated},edit,[]);
            });
        if (!ok || s.Selected is not {} after || owner?.Id!=after.Id || offer==null)
        {
            await SendAsync(stream,s,1,21,new byte[]{0,4,0},"neo-shop-denied21");
            if (CurrentPlayer(s) && owner?.Id==s.Selected?.Id)
                await ActivityFeedbackAsync(stream,s,"魂·异界 · "+reason+"未扣材料。");
            return;
        }
        var ack=new List<byte>{1};
        Wire.PutU32(ack,(uint)CharStore.GetGold(after));
        Wire.PutU32(ack,0);
        Wire.PutU32(ack,0);
        Wire.PutU32(ack,(uint)CharStore.GetCera(after));
        ack.AddRange(Packets.UpdateItem14(slot,item,count,CharStore.GetUnsealed(after),
            CharStore.GetDurability(after)).AsSpan(3).ToArray());
        ack.Add(0);
        await SendAsync(stream,s,1,21,ack.ToArray(),"neo-shop21");
        string tab=item==490025097?"材料栏":"消耗品栏";
        await ActivityFeedbackAsync(stream,s,$"魂·异界 · {offer.Name} ×{qty} 已放入{tab}。消耗{FestivalName(offer.Currency)} ×{offer.Price*(int)qty}。");
        if (item==NeoDimensionCN.CareerBook)
            await ActivityTextAsync(stream,s,"转换书在普通频道的赛丽亚房间使用，仅限同一角色系内变更转职。");
    }
}
