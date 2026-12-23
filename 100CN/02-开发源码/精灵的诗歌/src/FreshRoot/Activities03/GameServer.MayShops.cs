#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;

namespace FreshRoot;

public sealed partial class GameServer
{
    private const ushort PandaEvent03 = 2637, JarEvent03 = 143;
    private const uint PandaCoin03 = 490026238, BambooCoin03 = 490026239, JarPiece03 = 490026290;
    private enum MayLimit03 { Event, Day, Thursday }
    private sealed record MayOffer03(uint Currency, int Cost, int Cap = 0,
        MayLimit03 Limit = MayLimit03.Event, int MinimumLevel = 1);
    private sealed partial record Festival
    {
        public Dictionary<uint,ShopCount> MayPurchases03 { get; init; } = new();
    }

    // 400000238_matchingimg + 100000403_brokenpot_shop. 价格、等级和账号限购均来自对应 stk。
    private static readonly Dictionary<uint,MayOffer03> MayOffers03 = new()
    {
        [490026240] = new(PandaCoin03,30,1),
        [490026249] = new(PandaCoin03,10,1,MayLimit03.Thursday),
        [490026233] = new(PandaCoin03,28,1),
        [BambooCoin03] = new(PandaCoin03,1),
        [490026253] = new(BambooCoin03,15,1),
        [490026250] = new(BambooCoin03,4,10),
        [490026251] = new(BambooCoin03,4,8),
        [490026252] = new(BambooCoin03,1),
        [490026302] = new(JarPiece03,5,1,MayLimit03.Day),
        [490026291] = new(JarPiece03,20,1,MayLimit03.Thursday),
        [490026294] = new(JarPiece03,5,3,MayLimit03.Thursday,100),
        [490026295] = new(JarPiece03,5,3,MayLimit03.Thursday,100),
        [490026296] = new(JarPiece03,40,3,MayLimit03.Thursday),
        [490026293] = new(JarPiece03,50,1,MayLimit03.Thursday),
        [490026292] = new(JarPiece03,40,1),
        [490026300] = new(JarPiece03,500,1),
        [490026301] = new(JarPiece03,80,2)
    };

    partial void BuyActivity03(Stream stream,GameSession s,byte[] body,ref Task<bool> result)
    {
        if (body.Length<16) return;
        uint shop=BitConverter.ToUInt32(body,8), npc=BitConverter.ToUInt32(body,12);
        if (shop is 400000238 or 100000403 || npc is 400001417 or 100001455)
            result=BuyMayItem03Async(stream,s,body,npc,shop);
        else if (shop is 400000158 or 400000187 or 400000188 or 400000189 or 101262 ||
            npc is 400001218 or 400001249 or 400001262 or 400001263 or 20325)
            result=BuySideItem03Async(stream,s,body,npc,shop);
    }

    private async Task<bool> BuyMayItem03Async(Stream stream,GameSession s,byte[] body,uint npc,uint shop)
    {
        ushort id=(npc,shop) switch
        {
            (400001417,400000238)=>PandaEvent03,
            (100001455,100000403)=>JarEvent03,
            _=>0
        };
        uint item=BitConverter.ToUInt32(body,0), qty=BitConverter.ToUInt32(body,4);
        var before=s.Selected;
        int slot=0;
        long count=0;
        string reason="请回到赛丽亚旅馆，在对应活动商店重新选择";
        bool ok=body.Length==17 && body[16]==0 && id!=0 && before!=null &&
            MayOffers03.TryGetValue(item,out var offer) && (offer.Currency==JarPiece03)==(id==JarEvent03) &&
            qty>0 && qty<=int.MaxValue/offer.Cost &&
            await FestivalOperationAsync(stream,s,id,(row,old,day)=>
            {
                if (row.Level<offer.MinimumLevel)
                {
                    reason=$"需要角色达到 {offer.MinimumLevel} 级";
                    return null;
                }
                if (row!=before || s.Town!=38 || s.Area!=1 ||
                    !TryMayPeriod(id,DateTimeOffset.UtcNow,out _,out _)) return null;
                int period=offer.Limit switch
                {
                    MayLimit03.Thursday=>(day-3)/7, MayLimit03.Day=>day, _=>0
                };
                var last=old.MayPurchases03.GetValueOrDefault(item);
                if (last!=null && last.Period>period) return null;
                int used=last?.Period==period ? last.Quantity : 0;
                if (offer.Cap>0 && (used<0 || qty>offer.Cap-used))
                {
                    string periodName=offer.Limit switch {MayLimit03.Thursday=>"本周",MayLimit03.Day=>"今日",_=>"本活动"};
                    reason=$"{periodName}还可兑换 {Math.Max(0,offer.Cap-used)} 件";
                    return null;
                }
                reason=$"请检查{FestivalName(offer.Currency)}是否足够（需要 {offer.Cost*(int)qty}）和背包空间";
                var edit=_store.FestivalExchange(row,[(offer.Currency,offer.Cost*(int)qty,null)],item,(int)qty);
                if (edit==null) return null;
                if (item==BambooCoin03)
                {
                    // 换币只进账号栏，在 C21 中不占用背包格。
                    if (edit.FestivalCost==null) return null;
                }
                else
                {
                    var bag=CharStore.GetInventory(row);
                    var gained=CharStore.GetInventory(edit.After).Where(i=>i.ItemId==item && !bag.Contains(i)).ToArray();
                    if (gained.Length!=1) return null;
                    slot=gained[0].Slot;
                    count=gained[0].Count;
                }
                var next=offer.Cap==0 ? old : old with
                {
                    MayPurchases03=new(old.MayPurchases03){[item]=new(period,used+(int)qty)}
                };
                return new(next,edit,[]);
            });
        await SendActivitySale03Async(stream,s,ok,item,slot,count,"may");
        if (CurrentPlayer(s) && s.Selected?.Id==before?.Id)
        {
            string shopName=id==PandaEvent03 ? "熊猫商店" : "美罐商店";
            string where=item==BambooCoin03 ? "账号材料栏" : RewardTab(slot);
            if(id!=0 && !Activities.Enabled(id))reason="活动当前未开启";
            await ActivityFeedbackAsync(stream,s,ok ? $"{shopName} · {FestivalName(item)} ×{qty} 已放入{where}" :
                $"{shopName} · {reason}，未扣材料");
            if(ok && item==490026291)
                await ActivityTextAsync(stream,s,"无尽之裂缝注视者通行证 · 自领取起 7 天内在背包中生效。挑战终末的引导仍需凝视之光。");
        }
        return true;
    }

    private async Task<bool> SendActivitySale03Async(Stream stream,GameSession s,bool ok,
        uint item,int slot,long count,string source)
    {
        if (!ok || s.Selected is not {} after)
        {
            await SendAsync(stream,s,1,21,new byte[]{0,4,0},source+"-buy-rejected21");
            return true;
        }
        var ack=new List<byte>{1};
        Wire.PutU32(ack,(uint)CharStore.GetGold(after));
        Wire.PutU32(ack,0);
        Wire.PutU32(ack,0);
        Wire.PutU32(ack,(uint)CharStore.GetCera(after));
        ack.AddRange(Packets.UpdateItem14(slot,item==BambooCoin03?0u:item,count,
            CharStore.GetUnsealed(after),CharStore.GetDurability(after)).AsSpan(3).ToArray());
        ack.Add(0);
        await SendAsync(stream,s,1,21,ack.ToArray(),source+"-buy21");
        return true;
    }
}
