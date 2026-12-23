#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json.Nodes;
using System.Threading.Tasks;

namespace FreshRoot;

public sealed partial class CharStore
{
    internal static string? AttendanceStoneProblem(CharRow row,int slot)
    {
        if (row.Level<100) return "需要达到 100 级。";
        var at=GetInventory(row).Where(i=>i.Slot==slot).ToArray();
        if (at.Length!=1 || at[0].ItemId!=AttendanceStoneCN.Item || at[0].Count is <1 or >ushort.MaxValue ||
            !AllowedBagPosition(row,AttendanceStoneCN.Item,slot) || LockedInBag(row,slot))
            return "请检查跨界石所在的格子和道具锁。";
        return null;
    }

    internal (CharRow? Row,int Slot) TransportEpic(CharRow row,ushort stone,ushort gear,
        out long item,out string reason)
    {
        item=0;
        reason=AttendanceStoneProblem(row,stone) ?? "";
        if (reason.Length>0) return default;
        reason="请把一件符合条件的 100 级史诗放在装备栏，并解除道具锁。";
        if (PostgresUp || gear==stone || gear is <9 or >64) return default;
        var at=GetInventory(row).Where(i=>i.Slot==gear).ToArray();
        if (at.Length!=1 || at[0].Count!=1 || !AllowedBagPosition(row,at[0].ItemId,gear) ||
            LockedInBag(row,gear)) return default;
        item=at[0].ItemId;
        reason="这件装备不在 Lv100 史诗跨界石的适用范围内。";
        if (!AttendanceStoneCN.Includes(item) || CategoryRange(item).Start!=9 ||
            EquipmentMetadata.Level(item)!=100 || EquipmentMetadata.Rarity(item)!=4) return default;
        reason="限时、租赁、继承或禁止跨界的装备不能使用这颗跨界石。";
        if (PrivilegeRentals.Contains(item) || PcRoomRental.IsRental(item)) return default;
        var craft=GetCraftState(row).GetValueOrDefault(gear);
        // [set epic exchange instance type] prevents Dark Soul conversion.
        // [set ban transport stone] is independent and is set on PurifiedSoul.
        if (craft!=null && (craft.Item!=item || craft.PurifiedSoul || craft.Inherited || craft.Fusion!=null ||
            craft.GrowthUntil!=0 || craft.PrivilegeLease!=0)) return default;
        var snapshot=AccountCargoSnapshot(row.AccountId);
        int capacity=snapshot["Capacity"]?.GetValue<int>() ?? 0;
        reason="请先在赛丽亚房间开启账号金库。";
        if (capacity<=0 || capacity>ushort.MaxValue) return default;

        // Build both changes in memory. The final store compares the original
        // character and the original account cargo, then publishes both once.
        reason="背包状态有变化，请重新选择。";
        var paid=PrepareBagRemoval(row,[(0u,stone,AttendanceStoneCN.Item,1L)],out var bag);
        if (paid==null || paid[AdventureExpiry] is JsonObject timers && timers.ContainsKey(gear.ToString()) ||
            WriteReceivedItems(row,paid.ToJsonString(),bag) is not {} state) return default;
        var staging=AccountCargoVirtual(row with {StateJson=state},snapshot);
        reason="请确认账号金库有空位，装备状态正常。";
        var plan=PlanPersonalCargo(staging,true,gear,ushort.MaxValue,1,item,capacity);
        if (plan.State==null || plan.Slot<0 || plan.Slot>=capacity) return default;
        reason="账号金库或角色状态有变化，请重新打开窗口。";
        if (!ActivitySwitches.Enabled(2208)) return default;
        return FinishAccountCargoPlan(row,snapshot,plan);
    }
}

public sealed partial class GameServer
{
    private string? StoneLocation(GameSession s)
    {
        if (!CurrentPlayer(s) || s.Phase!="Town" || !DestinyCN.AtInn(s))
            return "请在赛丽亚房间使用。";
        if (!SupplyAvailable(s,AttendanceStoneCN.Item) || _store.PostgresUp)
            return "请在周周惊喜乐开怀活动开启时使用。";
        return null;
    }

    private async Task OpenAttendanceStoneAsync(Stream stream,GameSession s,ushort slot,byte[] body)
    {
        string? reason=StoneLocation(s) ?? CharStore.AttendanceStoneProblem(s.Selected!,slot);
        if (reason!=null)
        {
            await SendAsync(stream,s,1,44,Packets.Fail(20),"attendance-stone-keep44");
            if (CurrentPlayer(s)) await ActivityFeedbackAsync(stream,s,reason+"跨界石已保留。");
            return;
        }
        await SendGrowthUseAckAsync(stream,s,slot,AttendanceStoneCN.Item,body);
        await SendGrowthSupplyAsync(stream,s,slot,AttendanceStoneCN.Item);
    }

    private async Task UseAttendanceStoneAsync(Stream stream,GameSession s,byte[] body)
    {
        // C549, standard account-cargo branch only. Other lists name a
        // different target and must never move a bag slot by accident.
        string? reason=StoneLocation(s);
        if (body.Length!=9 || body[4]!=0 || BitConverter.ToUInt32(body,5)!=0)
            reason="请使用 Lv100 史诗跨界石并选择背包中的装备。";
        ushort stone=0, gear=0;
        long item=0;
        (CharRow? Row,int Slot) move=default;
        var row=s.Selected;
        if (reason==null && row!=null)
        {
            stone=BitConverter.ToUInt16(body,0);
            gear=BitConverter.ToUInt16(body,2);
            move=_store.TransportEpic(row,stone,gear,out item,out reason);
        }
        if (move.Row==null || row==null)
        {
            await SendAsync(stream,s,1,549,Packets.Fail(20),"attendance-stone-rejected549");
            if (CurrentPlayer(s)) await ActivityFeedbackAsync(stream,s,reason+"装备未转移，本次未扣石。");
            return;
        }
        ApplyTicketRow(s,move.Row);
        long left=CharStore.GetInventory(move.Row).FirstOrDefault(i=>i.Slot==stone).Count;
        var answer=new List<byte>{1};
        Wire.PutU16(answer,stone);
        Wire.PutU16(answer,gear);
        Wire.PutU16(answer,(ushort)left);
        Wire.PutU16(answer,(ushort)move.Slot);
        answer.Add(0);
        // The client reads these two old bag slots in ACK549 before it
        // removes either of them. Follow it with the saved inventories.
        await SendAsync(stream,s,1,549,answer.ToArray(),"attendance-stone549");
        await SendItemMain13Async(stream,s);
        await SyncSwitchChangesAsync(stream,s,row);
        foreach (var viewer in _online.Values.Where(v=>CurrentPlayer(v) && v.Account==s.Account && v.Phase=="Town").ToArray())
            await SendToSessionAsync(viewer,0,13,AccountCargo13(viewer),"attendance-stone-cargo13");
        string name=AttendanceNamesCN.Name(item) ?? "Lv100 史诗装备";
        await ActivityFeedbackAsync(stream,s,$"{name} ×1 已转入账号金库第 {move.Slot+1} 格。消耗跨界石 ×1，原格还剩 {left} 个。");
    }
}
