#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using System.Threading.Tasks;

namespace FreshRoot;

public sealed partial class GameServer
{
    private bool ExpeditionChannel(GameSession s) => LoginChannelType(s)==AeternaCN.Channel;

    private string? ExpeditionAreaDenial(GameSession s)
    {
        if(!ExpeditionChannel(s) || !AeternaStory.Open(s.Selected,s.Area))
            return "请在达到100级并完成前置任务后，通过永恒大陆专属频道进入。";
        if(_store.ExpeditionProfile(s.Selected!) is not {} p)
            return "暂时无法读取探险等级，请重新进入永恒大陆。";
        int required=AeternaCN.AreaLevel(s.Area);
        return p.Level<required ? $"此区域需要探险等级 {required} 级，当前 {p.Level} 级。" : null;
    }

    private bool ExpeditionTown(GameSession s) => CurrentPlayer(s) && ExpeditionChannel(s) &&
        s.Phase=="Town" && s.Town==AeternaStory.Town && s.SpecialRunKind==0 &&
        AeternaStory.Open(s.Selected,s.Area);

    private async Task PublishExpeditionAsync(Stream stream,GameSession s)
    {
        if(ExpeditionTown(s) && _store.ExpeditionProfile(s.Selected!) is {} profile)
        {
            await SendAsync(stream,s,0,2015,profile.Profile(),"ilrustrea-profile2015");
            await SendExpeditionFieldAsync(stream,s,true);
            await PublishExpeditionDailyAsync(stream,s,profile);
            await PublishExpeditionWorkshopAsync(stream,s);
            await PublishExpeditionBooksAsync(stream,s,profile);
        }
    }

    private async Task ClaimExpeditionLevelAsync(Stream stream,GameSession s,byte[] body)
    {
        if(body.Length==14) body=body[13..];
        int level=body.Length==1 ? body[0] : -1;
        string reason=level<0 ? "领取请求不完整，请重新打开" : "请在永恒大陆城镇领取";
        var before=s.Selected;
        var saved=level>=0 && ExpeditionTown(s) && before!=null ?
            _store.ClaimExpeditionLevel(before,level,out reason) : null;
        if(saved==null)
        {
            await SendAsync(stream,s,1,1859,Packets.Fail(20),"ilrustrea-level-denied1859");
            await PublishExpeditionAsync(stream,s);
            if(CurrentPlayer(s)) await ActivityFeedbackAsync(stream,s,"永恒大陆 · "+reason+"。");
            return;
        }
        ApplyTicketRow(s,saved);
        await SendAsync(stream,s,1,1859,new byte[]{1,0,0,0,0},"ilrustrea-level1859");
        await SendQuestInventoryChangesAsync(stream,s,before!,saved);
        await PublishExpeditionAsync(stream,s);
        await PublishBagReceiptAsync(stream,s,$"永恒大陆 · 探险等级 {level}",before!,saved,AeternaCN.Name);
    }

    private async Task UseExpeditionCapsuleAsync(Stream stream,GameSession s,ushort slot,uint instance,long item)
    {
        string reason="请在永恒大陆城镇使用探险经验胶囊";
        var before=s.Selected;
        var saved=ExpeditionTown(s) && before!=null ?
            _store.ConsumeExpeditionCapsule(before,slot,item,out reason) : null;
        if(saved==null)
        {
            await SendAsync(stream,s,1,44,Packets.Fail(20),"ilrustrea-capsule-denied44");
            await PublishExpeditionAsync(stream,s);
            if(CurrentPlayer(s)) await ActivityFeedbackAsync(stream,s,"永恒大陆 · "+reason+"，未扣胶囊。");
            return;
        }
        await ConfirmExpeditionItemAsync(stream,s,before!,saved,slot,instance,item);
        await PublishExpeditionAsync(stream,s);
        if(_store.ExpeditionProfile(saved) is {} p)
            await ActivityFeedbackAsync(stream,s,$"永恒大陆 · 已使用{AeternaCN.ItemName((int)item)}，当前探险等级 {p.Level}。");
    }

    private async Task ConfirmExpeditionItemAsync(Stream stream,GameSession s,CharRow before,
        CharRow saved,ushort slot,uint instance,long item)
    {
        ApplyTicketRow(s,saved);
        var ack=new List<byte>{1};
        Wire.PutU16(ack,slot);
        ack.Add(0);
        Wire.PutU32(ack,instance);
        Wire.PutU32(ack,(uint)item);
        await SendAsync(stream,s,1,44,ack.ToArray(),"ilrustrea-item44");
        await SendQuestInventoryChangesAsync(stream,s,before,saved);
    }
}
