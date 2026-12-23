#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;

namespace FreshRoot;

// 0526_Pre_Sanctus_Bellum, map/common/(r)gate_seria and world map 330.
// The three dummy level 1..99 notices use event 9999, not this event.
internal static partial class Sanctuary
{
    internal const ushort Event=2646;
    internal const uint Town=155, Bhan=400001420, Shop=400000239, Mark=490026303;
    internal static readonly uint[] Quests=[17000,17001,17002,17003,17004];
    internal static bool Quest(uint id) => id is >=17000 and <=17004;
    internal static bool ScenarioQuest(uint id) => id is >=17001 and <=17003;
    internal static int Flag(uint id) => Quest(id) ? 1<<(int)(id-17000) : 0;
    internal static bool Unlocked(uint id,int week) =>
        week is >=0 and <3 && Quest(id) && (!ScenarioQuest(id) || id-17001<=week);
    internal static bool DelayedGift(long item) =>
        item is 490026346 or 490026350 or 490026351 or 490026539 or 490026540;
    // The 100CN catalog contains the preview boxes, but none of the later
    // equipment/material targets. Use the same decision before paying and opening.
    internal static bool MissingRewards(long item) => DelayedGift(item);

    internal static bool AtBhan(GameSession s) =>
        s.Phase=="Town" && s.Town==38 && s.Area==1 &&
        Math.Abs((long)s.X-118)<=180 && Math.Abs((long)s.Y-226)<=100;
}

public sealed partial class GameServer
{
    private sealed partial record Festival
    {
        public Dictionary<uint,ShopCount> SanctuaryPurchases { get; init; }=new();
    }

    private bool SanctuaryConversation(GameSession s,uint quest) =>
        !_store.PostgresUp && CurrentPlayer(s) && s.Selected is { Level: >=100 } row &&
        Sanctuary.AtBhan(s) && Sanctuary.Unlocked(quest,Activities.MayWeek(Sanctuary.Event,DateTimeOffset.UtcNow)) &&
        QuestCatalog.RequirementsMet(row,quest);

    private bool SanctuaryAccess(GameSession s) =>
        !_store.PostgresUp && CurrentPlayer(s) && s.Selected is { Level: >=100 } row &&
        s.SpecialRunKind==0 && s.SpecialRunPartyId==0 && !IsAnyRaidChannel(s) &&
        TryMayPeriod(Sanctuary.Event,DateTimeOffset.UtcNow,out _,out _) &&
        CharStore.GetCompletedQuests(row).Contains(17000u);

    private async Task BuySanctuaryAsync(Stream stream,GameSession s,byte[] body)
    {
        // NPC 400001420 has one shop, and only these three prices are valid.
        uint item=BitConverter.ToUInt32(body,0), qty=BitConverter.ToUInt32(body,4);
        int price=item switch {490026352=>3,490026420=>120,490026540=>600,_=>0};
        bool weekly=item is 490026420 or 490026540;
        string reason=Sanctuary.MissingRewards(item) ? "本版缺少对应的 Lv105 装备，无法兑换此盒" :
            weekly && qty!=1 ? "该商品每周限兑一件" : "请在活动商店重新选择商品";
        int slot=-1;
        long count=0;
        var before=s.Selected;
        bool ok=BitConverter.ToUInt32(body,8)==Sanctuary.Shop && BitConverter.ToUInt32(body,12)==Sanctuary.Bhan &&
            price>0 && !Sanctuary.MissingRewards(item) && qty>0 && qty<=int.MaxValue/price && (!weekly || qty==1) &&
            await FestivalOperationAsync(stream,s,Sanctuary.Event,(row,old,day)=>
            {
                if (row!=before || row.Level<1 || !Sanctuary.AtBhan(s) ||
                    !TryMayPeriod(Sanctuary.Event,DateTimeOffset.UtcNow,out _,out _)) return null;
                int week=(day-3)/7;
                var last=old.SanctuaryPurchases.GetValueOrDefault(item);
                if (weekly && last!=null && last.Period>=week)
                {
                    reason="该商品本周已经兑换";
                    return null;
                }
                reason=$"请检查圣域之痕是否足够（需要 {price*(int)qty}）和背包空间";
                var edit=_store.FestivalExchange(row,[(Sanctuary.Mark,price*(int)qty,null)],item,(int)qty);
                if (edit==null) return null;
                var prior=CharStore.GetInventory(row);
                var goods=CharStore.GetInventory(edit.After).Where(i=>i.ItemId==item && !prior.Contains(i)).ToArray();
                if (goods.Length!=1) return null;
                slot=goods[0].Slot;
                count=goods[0].Count;
                var next=weekly ? old with
                {
                    SanctuaryPurchases=new(old.SanctuaryPurchases){[item]=new(week,1)}
                } : old;
                return new(next,edit,[]);
            });
        if (!ok || s.Selected is not {} after)
        {
            await SendAsync(stream,s,1,21,new byte[]{0,4,0},"sanctuary-rejected21");
            if (CurrentPlayer(s) && s.Selected?.Id==before?.Id)
                await ActivityFeedbackAsync(stream,s,$"圣域商店 · {reason}，未扣圣域之痕");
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
        await SendAsync(stream,s,1,21,ack.ToArray(),"sanctuary-shop21");
        if (CurrentPlayer(s) && s.Selected?.Id==before?.Id)
            await ActivityFeedbackAsync(stream,s,$"圣域商店 · {FestivalName(item)} ×{qty} 已放入背包");
    }
}
