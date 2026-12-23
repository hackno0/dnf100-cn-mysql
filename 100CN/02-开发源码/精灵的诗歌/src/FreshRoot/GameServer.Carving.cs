#nullable enable
using System;
using System.IO;
using System.Linq;
using System.Collections.Generic;
using System.Text.Json;
using System.Threading.Tasks;

namespace FreshRoot;

public sealed partial class GameServer
{
    // Dorothy stands at different positions before and after the town changes.
    private bool AtDorothy(GameSession s)
    {
        if (s.Selected is not { Level: >=100 } || !StandardEquipmentTown(s) || s.Town!=80 || s.Area!=0) return false;
        var done=QuestCatalog.EffectiveCompleted(s.Selected);
        if (!done.Contains(12124u)) return false;
        bool destroyed=done.Contains(12384u) || done.Contains(12394u);
        int x=destroyed ? 1919 : 1063, y=destroyed ? 172 : 155;
        return Math.Abs((long)s.X-x)<=180 && Math.Abs((long)s.Y-y)<=100;
    }

    private async Task HandleEquipmentCarvingAsync(Stream stream,GameSession s,byte[] body)
    {
        var before=s.Selected;
        bool upgrade=body.Length>0 && body[0]==1;
        string reason=upgrade ? "请在切斯特小镇的杜罗西处打开装备升级窗口。" :
            "请在诺顿处打开装备铭刻窗口。";
        CharStore.CarveResult? result=null;
        try
        {
            // C1721. The last flag is always 1 in both CN100 dialogs (keep emblems).
            if (before!=null && body.Length==16 && body[0]<=1 && body[13]<=1 && body[14]<=1 &&
                body[15]==1 && (upgrade ? AtDorothy(s) : AtNorton(s)) && CurrentPlayer(s))
                result=_store.CarveEquipment(before,upgrade,BitConverter.ToUInt16(body,1),BitConverter.ToUInt32(body,3),
                    BitConverter.ToUInt16(body,7),BitConverter.ToUInt32(body,9),body[13]==1,body[14]==1,out reason);
        }
        catch (Exception e) when (e is JsonException or FormatException or InvalidOperationException or OverflowException)
        {
            reason="无法核对原装备信息，请重新打开装备栏。";
        }
        if (result==null)
        {
            await SendAsync(stream,s,1,1721,Packets.Fail(20),"carve-denied1721");
            if (before!=null) await ActivityFeedbackAsync(stream,s,reason+" 未扣材料。");
            return;
        }
        ApplyTicketRow(s,result.Row);
        s.PendingChangeAbility=null;
        await SendCraftChangesAsync(stream,s,before!);
        var ack=new List<byte>{1,body[0]};
        Wire.PutU16(ack,result.Slot);
        Wire.PutU32(ack,result.Item);
        await SendAsync(stream,s,1,1721,ack.ToArray(),"carve-complete1721");
        await ActivityFeedbackAsync(stream,s,(upgrade?"装备升级完成。":"铭刻完成，材料装备已保留。")+
            $"消耗堇青石 ×{result.Ore}"+(result.Crystals==0?"":$"、暗魂水晶 ×{result.Crystals}")+
            (result.Stones==0?"":$"、铭刻之石 ×{result.Stones}")+"。");
    }
}
