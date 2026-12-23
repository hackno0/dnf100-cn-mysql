#nullable enable
using System;
using System.IO;
using System.Threading.Tasks;

namespace FreshRoot;

public sealed partial class GameServer
{
    private async Task PublishExpeditionWorkshopAsync(Stream stream,GameSession s)
    {
        if(ExpeditionTown(s) && _store.ExpeditionProfile(s.Selected!) is {} progress &&
            AeternaWorkshop.Current(progress,DateTimeOffset.UtcNow) is {} current)
            await SendAsync(stream,s,0,2017,current.Packet(),"ilrustrea-craft2017");
    }

    private async Task ExpeditionWorkshopAsync(Stream stream,GameSession s,byte[] body)
    {
        if(body.Length==16) body=body[13..];
        var before=s.Selected;
        var view=s.ExpeditionView;
        string reason="请在永恒大陆城镇重新打开制作窗口";
        CharRow? saved=null;
        AeternaCN.Product? prize=null;
        int action=-1,slot=-1,value=0;
        if(body.Length==3 && ExpeditionTown(s) && before!=null && view?.Character==before.Id)
        {
            action=body[0];
            slot=body[1];
            value=body[2];
            if(action==2 && view.LastCatalyst is {} prior && prior.Slot==slot &&
                prior.Amount==value && Environment.TickCount64-prior.Time<500)
                reason="上一笔加速已经处理，请查看最新时间";
            else
                saved=_store.MakeExpeditionProduct(before,action,slot,value,DateTimeOffset.UtcNow,
                    out prize,out reason);
        }
        if(saved==null)
        {
            await SendAsync(stream,s,1,1861,Packets.Fail(20),"ilrustrea-craft-denied1861");
            await PublishExpeditionWorkshopAsync(stream,s);
            if(CurrentPlayer(s)) await ActivityFeedbackAsync(stream,s,"永恒大陆 · "+reason+"。");
            return;
        }

        ApplyTicketRow(s,saved);
        view!.LastCatalyst=action==2 ? (slot,value,Environment.TickCount64) : null;
        // Only collection has an additional result id: the PVF line, not its
        // ordinal, master index or item template. Recipe 2 has 400 such lines.
        var reply=new byte[9];
        reply[0]=1;
        if(prize!=null) BitConverter.GetBytes(prize.Line).CopyTo(reply,5);
        await SendAsync(stream,s,1,1861,reply,"ilrustrea-craft1861");
        await SendQuestInventoryChangesAsync(stream,s,before!,saved);
        await PublishExpeditionWorkshopAsync(stream,s);
        if(prize!=null)
        {
            await PublishBagReceiptAsync(stream,s,prize.Great!=0?"永恒大陆 · 制作大成功":"永恒大陆 · 制作完成",
                before!,saved,AeternaCN.CraftName);
            if(_store.ExpeditionProfile(saved) is {} p)
            {
                await PublishExpeditionDailyAsync(stream,s,p);
                await PublishExpeditionBooksAsync(stream,s,p);
            }
        }
        else if(action==2)
            await ActivityFeedbackAsync(stream,s,$"永恒大陆 · 制作槽 {slot+1} 已加速，消耗复苏金 ×{value}。");
        else
            await ActivityFeedbackAsync(stream,s,$"永恒大陆 · 制作槽 {slot+1} 已开始制作，完成后可领取。");
    }
}
