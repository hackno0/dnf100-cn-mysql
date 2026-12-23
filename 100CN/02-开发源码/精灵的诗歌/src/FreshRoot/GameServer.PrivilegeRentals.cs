#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json.Nodes;
using System.Threading.Tasks;

namespace FreshRoot;

internal static partial class PrivilegeRentals
{
    internal readonly record struct Piece(long Item,int Upgrade,byte Forge,uint Card);
    private static readonly Lazy<HashSet<long>> Restricted = new(BuildRestrictedItems);
    private static HashSet<long> BuildRestrictedItems() => Packages.Values
        .SelectMany(x=>Enumerable.Range(0,12).Select(i=>(long)x[i*4])).ToHashSet();
    internal static bool Available => Packages.Count==129;
    internal static bool Contains(long item)=>item is >=400000000 and <490000000 && Restricted.Value.Contains(item);
    internal static Piece[]? Find(int job,int index,bool buff)
    {
        if (!Packages.TryGetValue((job,index,buff),out var source) || source.Length!=48) return null;
        var pieces=new Piece[12];
        for (int i=0;i<pieces.Length;i++)
            pieces[i]=new(source[i*4],source[i*4+1],checked((byte)source[i*4+2]),checked((uint)source[i*4+3]));
        return pieces;
    }
}

public sealed partial class CharStore
{
    // 只处理本服直接标了来源的这一类租件，穿在身上的和移过格的都跟随每件自己的标记。
    // 不按格号或物品名推断归属。所有新旧装备都在临时计划内移动，任一步失败不提交。
    internal static AuctionEdit? PlanPrivilegeLease(CharRow row,PrivilegeRentals.Piece[] pieces,
        bool buff,long until,int[] slots,Action<string> report)
    {
        byte kind=(byte)(buff ? 10 : 9);
        long now=DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        if (until<=now || pieces.Length!=12 || slots.Length!=12 ||
            pieces.Select(p=>WornSlotForEquipment(p.Item)).Distinct().Count()!=12 ||
            pieces.Any(p=>!PrivilegeRentals.Contains(p.Item) || WornSlotForEquipment(p.Item) is <11 or 17 or >23))
            return null;
        int minimum=pieces.Max(p=>EquipmentMetadata.Level(p.Item));
        if (row.Level<minimum)
        {
            report($"本角色礼遇已生效，当前 {row.Level} 级，{(buff?"增益":"主")}套需要 {minimum} 级，本次未占用名额");
            return null;
        }
        var root=JsonNode.Parse(row.StateJson)!.AsObject();
        var worn=GetEquipment(row).ToList();
        var bag=GetInventory(row);
        var craft=GetCraftState(row);
        if (bag.GroupBy(x=>x.Slot).Any(g=>g.Count()!=1) || worn.GroupBy(x=>x.EquipSlot).Any(g=>g.Count()!=1))
            return null;
        var old=craft.Where(p=>p.Value.PrivilegeLease==kind && p.Value.GrowthUntil>now).ToArray();
        foreach (var (key,entry) in old)
        {
            if (!PrivilegeRentals.Contains(entry.Item) || !entry.NoDisassembly || !entry.NoEpicExchange ||
                key<3 || key>=131072 || LockedForCraft(root,key))
            {
                report("原租赁装备被锁定或位置有变化，请解锁并重新打开窗口");
                return null;
            }
            int removed=key>=65536
                ? worn.RemoveAll(x=>x.EquipSlot==key-65536 && x.ItemId==entry.Item)
                : bag.RemoveAll(x=>x.Slot==key && x.ItemId==entry.Item && x.Count==1);
            if (removed!=1 || !ClearBagPosition(root,row,key,false)) return null;
        }
        // 从不移动非租赁装备挤出空间，也不把原套装从持久记录中提前删除。
        string state=WithInventory(WithEquipment(root.ToJsonString(),worn),bag);
        var cleared=row with {StateJson=state};
        if (!GetEquipment(cleared).OrderBy(i=>i.EquipSlot).SequenceEqual(worn.OrderBy(i=>i.EquipSlot)) ||
            !GetInventory(cleared).OrderBy(i=>i.Slot).SequenceEqual(bag.OrderBy(i=>i.Slot))) return null;
        for (int i=0;i<12;i++)
        {
            if (!PlaceInBag(cleared,bag,pieces[i].Item,1,out var receipt,gear:true) || !receipt.IsNew)
            {
                report("装备栏空间不足，收回同类租装后需要 12 个空格");
                return null;
            }
            slots[i]=receipt.Slot;
        }
        string? inserted=WriteReceivedItems(cleared,state,bag);
        if (inserted==null) return null;
        craft=GetCraftState(row with {StateJson=inserted});
        for (int i=0;i<12;i++)
        {
            var p=pieces[i];
            craft[slots[i]]=new(p.Item,Upgrade:p.Upgrade,Forge:p.Forge,EnchantCard:p.Card,
                NoDisassembly:true,NoEpicExchange:true,GrowthUntil:until,PrivilegeLease:kind);
        }
        var after=row with {StateJson=WithCraftState(inserted,craft)};
        if (until<=DateTimeOffset.UtcNow.ToUnixTimeSeconds()) return null;
        var recorded=GetCraftState(after);
        if (slots.Any(k=>!recorded.TryGetValue(k,out var staged) || staged!=craft[k]) ||
            !GetInventory(after).OrderBy(i=>i.Slot).SequenceEqual(bag.OrderBy(i=>i.Slot))) return null;
        return new(row,after);
    }
}

public sealed partial class GameServer
{
    // C1769 是租赁，和 N1769 的洞察次数分属两种消息。原窗接收后自行逐件穿戴或登记。
    private async Task RentPrivilegeAsync(Stream stream,GameSession s,byte[] body)
    {
        bool valid=body.Length==17 && body[15]<=1 && body[16]<=1;
        bool buff=valid && body[15]==1;
        bool auto=valid && body[16]==1;
        int[] slots=new int[12];
        string reason="请先打开本季优享礼遇窗口";
        long end=0;
        bool ok=valid && PrivilegeRentalReady && s.PrivilegeView is {} view && view.Enabled &&
            s.Selected?.Id==view.Character &&
            await FestivalOperationAsync(stream,s,2484,(row,old,day)=>
            {
                var now=DateTimeOffset.UtcNow;
                reason="需要本季有效合约";
                if (!FestivalDiscount(s) || !old.HasPrivilege(now) || old.Privilege.Season!=FestivalRules.Season ||
                    view.Start!=old.PrivilegeStart || view.Day!=day || old.Privilege.LastDay!=day ||
                    day!=FestivalDay(now)) return null;
                reason="今天已由账号内其他角色租赁，早 6 点后可重新选择角色";
                var log=old.Privilege.ReserveRental(day,row.Id);
                if (log==null) return null;
                int index=body[14];
                reason=buff ? "本职业的该选项没有增益套装" : "请选择本职业的租赁套装";
                if (row.Job!=body[13] || PrivilegeRentals.Find(row.Job,index,buff) is not {} pieces) return null;
                if ((buff?log.BuffOption:log.MainOption)==index)
                {
                    reason="今天已租用这套装备，请查看装备栏和穿戴位置";
                    return null;
                }
                log=buff ? log with {BuffOption=index} : log with {MainOption=index};
                reason="未能保存套装，原装备和本次租赁资格保留";
                // chn_DNF_privileag_equip：已租装备在次日凌晨六点删除。
                end=PcRoomRental.Reset(now);
                var edit=CharStore.PlanPrivilegeLease(row,pieces,buff,end,slots,why=>reason=why);
                if (edit==null || FestivalDay(DateTimeOffset.UtcNow)!=day) return null;
                return new(old with {Privilege=log},edit,[]);
            });
        if (!ok || !CurrentPlayer(s) || s.Selected is not {} current)
        {
            await SendAsync(stream,s,1,1769,Packets.Fail(20),"privilege-rent-refused1769");
            if (CurrentPlayer(s))
            {
                await PublishPrivilegeAsync(stream,s);
                await ActivityFeedbackAsync(stream,s,"优享租赁 · "+reason);
            }
            return;
        }
        // 先同步已提交的背包、穿戴槽及附魔。相同物品号再次占用同一格也刷新。
        await SendAsync(stream,s,0,13,Packets.WornSnapshot13(current),"privilege-rent-worn13");
        await SendAsync(stream,s,0,13,Packets.ItemMain13Town((uint)Math.Max(0,CharStore.GetGold(current)),
            CharStore.GetInventory(current),CharStore.GetExpansionExtraSlots(current),CharStore.GetUnsealed(current),
            CharStore.GetDurability(current)),"privilege-rent-bag13");
        var ack=new byte[125];
        ack[0]=1;
        // 旧位置已由两个 N13 替换，不再要求原窗按旧格删除，否则可能清掉刚补入的装备。
        Array.Fill(ack,byte.MaxValue,1,120);
        for (int i=0;i<slots.Length;i++)
        {
            int at=1+36+i*3;
            ack[at]=0;
            BitConverter.GetBytes(checked((short)slots[i])).CopyTo(ack,at+1);
        }
        await SendAsync(stream,s,1,1769,ack,"privilege-rent1769");
        await PublishPrivilegeAsync(stream,s);
        var clock=DateTimeOffset.FromUnixTimeSeconds(end).ToOffset(TimeSpan.FromHours(8));
        await ActivityFeedbackAsync(stream,s,$"优享租赁 · {(buff?"增益":"主")}装备 12 件已放入装备栏，{clock:MM/dd HH:mm} 到期"+
            (auto ? "，穿戴结果以原窗口为准" : ""));
    }
}
