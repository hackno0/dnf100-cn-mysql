#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;

namespace FreshRoot;

public sealed partial class GameServer
{
    // Valid altar locations are the actual PVF towns/areas with the matching NPC role.
    private bool CanUseFusion(GameSession s,bool ozma)
    {
        if (!CurrentPlayer(s) || s.Selected==null || s.Phase!="Town" || s.Selected.Level<100 ||
            s.SpecialRunKind!=0 || s.SpecialRunPartyId!=0) return false;
        if (ozma)
        {
            if (s.Town==98 && s.Area==1) return IsSpecialChannel(s,109);
            if (s.Town!=80 || s.Area!=0 || IsAnyRaidChannel(s)) return false;
            var story=QuestCatalog.EffectiveCompleted(s.Selected);
            return story.Contains(12384u) || story.Contains(12394u);
        }
        if (s.Town==83 && s.Area==1) return IsSpecialChannel(s,113);
        if (IsAnyRaidChannel(s)) return false;
        if (s.Town==40 && s.Area==3) return QuestCatalog.EffectiveCompleted(s.Selected).Contains(12312u);
        return false;
    }

    // CN100 C1738 = WDWD, C1739 = WD, C1740 = WBW.
    // The client reads one WD on merge, two on division and no payload on reroll.
    private async Task HandleAmalgamationAsync(Stream stream,GameSession s,ushort op,byte[] body)
    {
        var before=s.Selected;
        CharStore.FusionResult? result=null;
        string reason="请在对应祭坛打开融合界面，确认角色已完成前置任务。";
        try
        {
            if (before!=null && body.Length==(op==1738?12:op==1739?6:5))
            {
                ushort slot=BitConverter.ToUInt16(body,0);
                bool ozma=s.Town is 80 or 98;
                if (CanUseFusion(s,ozma))
                {
                    if (op==1738)
                        result=_store.CombineEquipment(before,slot,BitConverter.ToUInt32(body,2),
                            BitConverter.ToUInt16(body,6),BitConverter.ToUInt32(body,8),ozma,out reason);
                    else if (op==1739)
                        result=_store.SplitEquipment(before,slot,BitConverter.ToUInt32(body,2),ozma,out reason);
                    else if (!ozma && (body[2]==0 || SupplySlotAvailable(s,BitConverter.ToUInt16(body,3))))
                        result=_store.RerollResidue(before,slot,body[2],BitConverter.ToUInt16(body,3),out reason);
                }
            }
        }
        catch (Exception ex) when (ex is JsonException or InvalidOperationException or FormatException or OverflowException)
        {
            reason="装备资料已变化，请重新选择。";
        }
        if (result==null || before==null)
        {
            await SendAsync(stream,s,1,op,Packets.Fail(20),"amalgamation-rejected");
            if (before!=null) await ActivityFeedbackAsync(stream,s,reason+" 未扣除材料。");
            return;
        }
        s.PendingChangeAbility=null;
        ApplyTicketRow(s,result.Row);
        var ack=new List<byte>{1};
        if (op!=1740)
        {
            Wire.PutU16(ack,result.Slot);
            Wire.PutU32(ack,result.Item);
            if (op==1739)
            {
                Wire.PutU16(ack,result.Other);
                Wire.PutU32(ack,result.Material);
            }
        }
        await SendCraftChangesAsync(stream,s,before);
        await SendAsync(stream,s,1,op,ack.ToArray(),"amalgamation-"+op);
    }
}
