#nullable enable
using System;
using System.IO;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;

namespace FreshRoot;

public sealed partial class GameServer
{
    // 本版城镇烟火使用 C251。只启用已核过物品分派、显示数据和冷却的纯效果物品。
    // 有奖品的马战爆竹沿用活动事务。未还原的奖励表不能按无奖烟火扣掉。
    private static int TownEffectCooldown(long item) => item switch
    {
        2680401 or 2680415 => 10_000,
        7576 => 5_000,
        10000113 or 10000114 => 1_000,
        10002625 => 100,
        _ => 0
    };

    private static bool ReservedTownEffect(long item) => TownEffectCooldown(item)>0 ||
        item is 2749112 or 2749113 or 10002626 or 10002627 or 10002628 or 2682576 or
            2683301 or 2683404 or 10007680 or 10008554 or 2749713 or 2749714 or 2749939 or
            10002251 or 10002252 or 10002869 or 10003669 or 10003865 or 10005486 or 490000680 or
            2682766 or 2682972 or 2683700 or 2683928 or 10008398 or 10008399;

    private async Task TownEffect251Async(Stream stream,GameSession s,byte[] body)
    {
        if (body.Length!=6 || !CurrentPlayer(s) || s.Selected is not {} row)
        {
            await SendAsync(stream,s,1,251,Packets.Fail(22),"town-effect-invalid251");
            return;
        }
        uint item=BitConverter.ToUInt32(body,0);
        ushort slot=BitConverter.ToUInt16(body,4);
        if (item==490009180)
        {
            await UseJoustItem03Async(stream,s,row,slot,item,body,townRequest:true);
            return;
        }
        int cooldown=TownEffectCooldown(item);
        long now=Environment.TickCount64;
        bool waiting=s.PotionReadyAt.TryGetValue((int)item,out long ready) && now<ready;
        bool allow=cooldown>0 && !waiting && !_store.PostgresUp && !s.PlayerDead &&
            s.Phase=="Town" && s.SpecialRunKind==0 && s.SpecialRunPartyId==0 &&
            CharStore.GetInventory(row).Any(t=>t.Slot==slot && t.ItemId==item && t.Count>0) &&
            CharStore.AllowedBagPosition(row,item,slot) && !CharStore.LockedInBag(row,slot);
        var after=allow ? _store.DeleteBagItems(row,[(0u,slot,item,1L)]) : null;
        if (after==null)
        {
            await SendAsync(stream,s,1,251,Packets.Fail(22),"town-effect-denied251");
            if (!waiting && CurrentPlayer(s) && s.Selected?.Id==row.Id)
                await ActivityFeedbackAsync(stream,s,cooldown==0
                    ? "当前道具尚不支持此燃放方式，未扣除道具。"
                    : "请在城镇使用，检查道具位置和锁定状态，未扣除道具。");
            return;
        }
        ApplyTicketRow(s,after);
        s.PotionReadyAt[(int)item]=now+cooldown;
        await TownEffectReceiptAsync(stream,s,row,slot,item,0);
        await SendQuestInventoryChangesAsync(stream,s,row,after);
    }

    private async Task TownEffectReceiptAsync(Stream stream, GameSession s, CharRow row,
        ushort slot, uint item, byte effect)
    {
        // C251 回调先在来源格减一，随后 N14 校准最终物品。N219 按角色和物品显示一次。
        var ack=new List<byte>{1};
        Wire.PutU16(ack,slot);
        ack.Add(effect);
        await SendAsync(stream,s,1,251,ack.ToArray(),"town-effect251");
        var display=new List<byte>();
        Wire.PutU16(display,(ushort)row.Id);
        Wire.PutU32(display,item);
        display.Add(effect);
        var packet=display.ToArray();
        await SendAsync(stream,s,0,219,packet,"town-effect219");
        foreach(var viewer in _online.Values)
        {
            if(!CurrentPlayer(s) || s.Selected?.Id!=row.Id || s.Phase!="Town")break;
            if(viewer!=s && CurrentPlayer(viewer) && SeesScenePlayer(s,viewer,row.Id))
                await SendToSessionAsync(viewer,0,219,packet,"town-effect-peer219");
        }
    }
}
