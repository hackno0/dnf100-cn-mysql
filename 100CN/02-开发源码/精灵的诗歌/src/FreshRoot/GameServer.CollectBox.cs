#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using System.Threading.Tasks;

namespace FreshRoot;

public sealed partial class GameServer
{
    // N1018 replaces exactly one grid. Zero seconds plus the separate long-term
    // flag is the MOD-0003 rule requested for all 12 collection themes.
    private static byte[] CollectBoxMessage(CharStore.BoxView book,byte group)
    {
        int[] items=book.Group(group);
        var data=new List<byte>(8+4*items.Length){group,(byte)(group==book.Selected ? 1 : 0)};
        Wire.PutU32(data,0);
        data.Add(1);
        data.Add((byte)items.Length);
        foreach (int item in items) Wire.PutU32(data,(uint)item);
        return data.ToArray();
    }

    private Task SendCollectBoxAsync(Stream stream,GameSession s,CharStore.BoxView book,byte group) =>
        SendAsync(stream,s,0,1018,CollectBoxMessage(book,group),"collect-box1018");

    private async Task RestoreCollectBoxesAsync(Stream stream,GameSession s)
    {
        if (!CurrentPlayer(s) || s.Selected is not {} row || _store.PostgresUp) return;
        if (_store.CollectBoxes(row) is not {} book)
        {
            await ActivityFeedbackAsync(stream,s,"收集箱记录需要核对，已保留原物品。");
            return;
        }
        // Send the active one last. An empty list clears a previous character's
        // grid even if the client retained its UI across character selection.
        for (byte g=1;g<=CollectBoxCN.Last;g++)
            if (g!=book.Selected) await SendCollectBoxAsync(stream,s,book,g);
        await SendCollectBoxAsync(stream,s,book,book.Selected);
    }

    private async Task HandleCollectBoxAsync(Stream stream,GameSession s,ushort op,byte[] body)
    {
        byte group=body.Length==0 ? (byte)0 : body[0];
        bool valid=CollectBoxCN.Valid(group) && (op switch
        {
            1015=>body.Length==1,
            1016 or 1018=>body.Length==8 && body[1]==0,
            1017=>body.Length==5,
            _=>false
        });
        string reason="请重新打开收集箱并选择对应的主题。";
        CharStore.BoxChange? change=null;
        bool current=CurrentPlayer(s) && s.Selected!=null && !_store.PostgresUp;
        if (valid && current)
        {
            if (s.Phase!="Town") reason="请回到城镇再操作收集箱。";
            else if (op==1018) reason="收集箱已长期生效，不需要延期，未消耗物品。";
            else
            {
                int slot=op==1016 ? BitConverter.ToUInt16(body,2) : -1;
                int item=op==1015 ? 0 : BitConverter.ToInt32(body,op==1016 ? 4 : 1);
                change=_store.ChangeCollectBox(s.Selected!,op,group,slot,item,out reason);
            }
        }
        if (change==null)
        {
            await SendAsync(stream,s,1,op,Packets.Fail(op==1017 ? (byte)21 : (byte)95),"collect-box-rejected");
            if (current)
            {
                if (s.Phase=="Town" && _store.CollectBoxes(s.Selected!) is {} book)
                    await SendCollectBoxAsync(stream,s,book,book.Selected);
                await ActivityFeedbackAsync(stream,s,reason);
            }
            return;
        }
        ApplyTicketRow(s,change.Row);
        // The command response releases the client busy flag. N1018 alone
        // cannot acknowledge a selection, even for an empty box.
        await SendAsync(stream,s,1,op,op==1015 ? [1,group] : [1],"collect-box-ok");
        if (op!=1015) await SendItemMain13Async(stream,s);
        await SendCollectBoxAsync(stream,s,change.View,group);
    }
}
