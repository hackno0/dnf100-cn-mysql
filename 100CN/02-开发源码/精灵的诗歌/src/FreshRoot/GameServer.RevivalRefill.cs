#nullable enable
using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;

namespace FreshRoot;

public sealed partial class CharStore
{
    // 道具仍在背包时不算复活次数。兑换和消耗在同一次角色提交内完成。
    internal CharRow? UseRevivalRefill(CharRow row,ushort slot,out uint added,out string why)
    {
        why="请选择背包中的复活币、贺年币或硬币册。";
        var item=GetInventory(row).FirstOrDefault(i=>i.Slot==slot);
        added=item.ItemId switch {42 or 7180=>1u,7181=>5u,_=>0u};
        if (item.ItemId==10098140)
            why="本版未标明这件道具的补充数量，已保留道具。";
        if (added==0 || !AllowedBagPosition(row,item.ItemId,slot)) return null;
        var root=PrepareBagRemoval(row,[(0u,slot,item.ItemId,1L)],out var inv);
        if (root==null) { why="道具已锁定或位置已变化，请检查背包。"; return null; }
        long balance=inv.Where(i=>i.ItemId==1).Sum(i=>i.Count);
        if (balance<0 || balance>int.MaxValue-added || inv.Any(i=>i.Slot==1 && i.ItemId!=1))
        { why="复活币余额不能继续增加，请检查背包。"; return null; }
        inv.RemoveAll(i=>i.ItemId==1);
        inv.Add((1,1,balance+added));
        var state=WriteReceivedItems(row,root.ToJsonString(),inv);
        why="无法保存复活币余额，请刷新背包后重试。";
        return state==null ? null : CommitCharacterState(row,state);
    }
}

public sealed partial class GameServer
{
    // 本版 036C35F8、036C362B、036C4954 单独发送 C30，只写格号，不经过 C44。
    private async Task RefillRevivalAsync(Stream stream,GameSession s,byte[] body)
    {
        var before=s.Selected;
        if (body.Length!=2 || !CurrentPlayer(s) || before==null || s.Phase is not ("Town" or "Dungeon"))
        {
            await SendAsync(stream,s,1,30,Packets.Fail(20),"coin-use-invalid30");
            return;
        }
        ushort slot=BitConverter.ToUInt16(body);
        var saved=_store.UseRevivalRefill(before,slot,out uint amount,out string reason);
        if (saved==null)
        {
            await SendAsync(stream,s,1,30,Packets.Fail(20),"coin-use-denied30");
            await ActivityFeedbackAsync(stream,s,reason);
            return;
        }
        ApplyTicketRow(s,saved);
        // 03014123..153 成功必读 2/1/4/2/2。采用本版无属性运算的默认分支
        // (03014D44..0301505E)，数量以 N14 实存余额为准，避免叠加疲劳、经验或合同。
        byte[] reply=[1,..BitConverter.GetBytes(slot),byte.MaxValue,..BitConverter.GetBytes(amount),0,0,0,0];
        await SendAsync(stream,s,1,30,reply,"coin-refill30");
        await SendQuestInventoryChangesAsync(stream,s,before,saved);
        long balance=CharStore.GetInventory(saved).Where(i=>i.ItemId==1).Sum(i=>i.Count);
        await ActivityFeedbackAsync(stream,s,$"已补充 {amount} 个复活币，当前共 {balance} 个。");
    }
}
