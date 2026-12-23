#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;

namespace FreshRoot;

public sealed partial class GameServer
{
    private async Task EmblemGainsAsync(Stream stream,GameSession s,CharRow before,
        CharStore.EmblemChange change,string label)
    {
        await SendCraftChangesAsync(stream,s,before);
        await RefreshPassViewAsync(stream,s);
        foreach(var item in change.Gains)
        {
            string where=item.Item==EmblemRecipesCN.Fragments ? "材料栏" : "徽章栏";
            string msg=$"{label} · {EmblemRecipesCN.Name(item.Item)} ×{item.Count} 已存入{where}。";
            if(change.Gains.Count==1) await ActivityFeedbackAsync(stream,s,msg);
            else await ActivityTextAsync(stream,s,msg);
        }
        if(change.Gains.Count>1)
        {
            bool extras=change.Gains.Any(i=>i.Item==EmblemRecipesCN.Fragments);
            await ActivityTextAsync(stream,s,extras
                ? $"{label} · 徽章已入徽章栏，碎片已入材料栏。"
                : $"{label} · {change.Gains.Sum(i=>i.Count)} 枚徽章已入徽章栏。",true);
        }
    }

    // C202: 36B8782 sends the selected avatar slot and template. 300ACF0
    // consumes the removed slot, result count and the u16/u32/u32 rows.
    private async Task DisjointAvatarAsync(Stream stream,GameSession s,byte[] body)
    {
        var before=s.Selected;
        CharStore.EmblemChange? change=null;
        string error="请回到城镇重新打开装扮分解窗口。";
        int slot=body.Length==6 ? BitConverter.ToUInt16(body,0) : -1;
        if (CurrentPlayer(s) && before!=null && s.Phase=="Town" && slot>=0)
            change=_store.DisjointAvatar(before,slot,BitConverter.ToUInt32(body,2),out error);
        if (change==null)
        {
            await SendAsync(stream,s,1,202,Packets.Fail(1),"avatar-disjoint-rejected");
            if (CurrentPlayer(s))await ActivityFeedbackAsync(stream,s,"装扮已保留。"+error);
            return;
        }
        ApplyTicketRow(s,change.Row);
        var ack=new List<byte>{1};
        Wire.PutU16(ack,(ushort)slot);
        Wire.PutU16(ack,(ushort)change.Gains.Count);
        foreach(var item in change.Gains)
        {
            Wire.PutU16(ack,(ushort)item.Slot);
            Wire.PutU32(ack,item.Item);
            Wire.PutU32(ack,(uint)item.Count);
        }
        await SendAsync(stream,s,1,202,ack.ToArray(),"avatar-disjoint");
        await SendAsync(stream,s,0,14,Packets.UpdateAvatar14(slot,0,3,0,0,
            DateTimeOffset.UtcNow.ToUnixTimeSeconds()),"avatar-disjoint-removed14");
        await EmblemGainsAsync(stream,s,before!,change,"装扮分解");
    }

    // 38.9.12.0 sends n followed by n (u32 id, u16 slot). The result
    // window takes n (u32 product, u32 quantity) and decrements inputs.
    private async Task CompoundEmblemsAsync(Stream stream,GameSession s,byte[] body)
    {
        var before=s.Selected;
        CharStore.EmblemChange? change=null;
        string error="请在城镇打开合成窗口并重新选择材料。";
        if (CurrentPlayer(s) && before!=null && s.Phase=="Town" &&
            body.Length>=13 && body[0] is >=2 and <=5 && body.Length==1+6*body[0])
        {
            var items=new (uint Item,int Slot)[body[0]];
            for(int i=0;i<items.Length;i++)
                items[i]=(BitConverter.ToUInt32(body,1+6*i),BitConverter.ToUInt16(body,5+6*i));
            if (items.All(i=>SupplyAvailable(s,i.Item)))
                change=_store.CompoundEmblems(before,items,out error);
            else error="选中的活动徽章暂时不可用。";
        }
        if (change==null)
        {
            await SendAsync(stream,s,1,256,Packets.Fail(1),"emblem-compound-rejected");
            if(CurrentPlayer(s))await ActivityFeedbackAsync(stream,s,"合成未扣材料。"+error);
            return;
        }
        ApplyTicketRow(s,change.Row);
        var ack=new List<byte>{1,(byte)change.Gains.Count};
        foreach(var result in change.Gains)
        {
            Wire.PutU32(ack,result.Item);
            Wire.PutU32(ack,(uint)result.Count);
        }
        await SendAsync(stream,s,1,256,ack.ToArray(),"emblem-compound");
        await EmblemGainsAsync(stream,s,before!,change,"徽章合成");
    }
}
