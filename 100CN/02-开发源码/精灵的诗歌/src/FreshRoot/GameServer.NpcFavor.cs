#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using System.Threading.Tasks;

namespace FreshRoot;

public sealed partial class GameServer
{
    // N733 clears the native cache before it reads the first relationship.
    // Always send the complete set for this character, including after C4.
    private async Task SendNpcFavorAsync(Stream stream,GameSession s)
    {
        if(!CurrentPlayer(s) || s.Selected is not {} row) return;
        var entries=CharStore.NpcRelationships(row);
        var packet=new List<byte>{checked((byte)entries.Count)};
        foreach(var relation in entries)
        {
            Wire.PutU32(packet,(uint)relation.Npc);
            Wire.PutU32(packet,(uint)relation.Points);
            packet.Add((byte)relation.Sent);
            int countAt=packet.Count;
            packet.Add(0);
            for(byte slot=0;slot<relation.Colors.Length;slot++)
            {
                if(relation.Colors[slot]==0) continue;
                packet.Add(slot);
                packet.Add(relation.Colors[slot]);
                packet[countAt]++;
            }
        }
        await SendAsync(stream,s,0,733,packet.ToArray(),"npc-favor-list733");
    }

    private async Task HandleNpcFavorAsync(Stream stream,GameSession s,byte[] body)
    {
        async Task Reject(string text,byte error=1)
        {
            await SendAsync(stream,s,1,806,Packets.Fail(error),"npc-favor-declined806");
            // The dedicated error already opens the native prompt.
            if(error==1) await ActivityFeedbackAsync(stream,s,text+" 未扣除礼物。");
            else await ActivityTextAsync(stream,s,text+" 未扣除礼物。");
        }
        if(!CurrentPlayer(s) || s.Selected is not {} row || s.Phase!="Town")
        { await Reject("请在城镇中赠礼。"); return; }
        if(body.Length>0 && body[0]==1)
        {
            var saved=_store.ChangeNpcAppearance(row,s.Town,s.Area,body);
            if(saved==null)
            {
                await SendAsync(stream,s,1,806,Packets.Fail(1),"npc-appearance-declined806");
                await ActivityFeedbackAsync(stream,s,"外观未更改。请确认已达到亲密阶段，并在原窗口重新选择颜色。");
                await SendNpcFavorAsync(stream,s);
                return;
            }
            ApplyTicketRow(s,saved);
            await SendAsync(stream,s,1,806,Packets.Ack(body),"npc-appearance806");
            return;
        }
        if(body.Length!=8 || !((body[0]==0 && body[5]==36) || (body[0]==2 && body[5]==0)))
        { await Reject("赠礼栏位不正确。"); return; }
        int npc=BitConverter.ToInt32(body,1);
        var result=_store.GiveNpcGift(row,s.Town,s.Area,npc,body[5],BitConverter.ToUInt16(body,6),out var reason,out byte giftError);
        if(result==null)
        {
            await Reject(reason,giftError);
            await SendNpcFavorAsync(stream,s);
            return;
        }
        ApplyTicketRow(s,result.Row);
        var relation=result.Relation;
        var response=new List<byte>{1,body[0]};
        Wire.PutU32(response,(uint)relation.Npc);
        Wire.PutU16(response,checked((ushort)result.Delta));
        Wire.PutU32(response,(uint)relation.Points);
        response.Add((byte)relation.Sent);
        await SendAsync(stream,s,1,806,response.ToArray(),"npc-favor-given806");
        await SendQuestInventoryChangesAsync(stream,s,row,result.Row);
        if(s.AcceptedQuests.Count>0)
            await SendAsync(stream,s,0,561,Packets.ActiveQuestList(
                QuestCatalog.EffectiveAccepted(result.Row,s.AcceptedQuests),result.Row),"npc-favor-quest561");
        await ActivityTextAsync(stream,s,$"已赠送 {result.Cost} 个物品，好感度 +{result.Delta}，当前 {relation.Points}。今日已送 {relation.Sent}/{NpcFavorCN.GiftLimit} 次。");
    }
}
