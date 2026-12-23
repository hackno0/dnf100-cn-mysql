#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;

namespace FreshRoot;

public sealed partial class GameServer
{
    // N1361 (15D0450) reads the selected skill and delegates the rest to
    // the N1360 (15D0180) parser. An empty selection is still three bytes.
    private static byte[] SwitchPacket(SkillSwitchCN.Loadout current,SkillSwitchCN.Loadout? previous=null)
    {
        var packet=new List<byte>();
        if(previous==null) Wire.PutU16(packet,current.Skill);
        var updates=new List<(byte Add,byte Target,byte List,ushort Slot)>();
        if (previous!=null)
            foreach(var old in previous.Parts)
                if (!current.Parts.Any(p=>p.Target==old.Target))
                    updates.Add((0,old.Target,49,ushort.MaxValue));
        foreach(var item in current.Parts)
            if (previous==null || !previous.Parts.Contains(item))
                updates.Add((1,item.Target,item.List,item.Slot));
        packet.Add((byte)updates.Count);
        foreach(var x in updates)
        {
            packet.Add(x.Add);
            packet.Add(x.Target);
            packet.Add(x.List);
            Wire.PutU16(packet,x.Slot);
        }
        return packet.ToArray();
    }

    private Task SendSwitchInventoryAsync(Stream stream,GameSession s,string tag)
    {
        var view=s.Selected==null ? SkillSwitchCN.Empty : _store.ActiveSwitch(s.Selected);
        return SendAsync(stream,s,0,1361,SwitchPacket(view),tag);
    }

    private async Task SyncSwitchChangesAsync(Stream stream,GameSession s,CharRow before)
    {
        if (s.Selected is not {} selected || selected.Id!=before.Id) return;
        var prior=_store.ActiveSwitch(before);
        var next=_store.ActiveSwitch(selected);
        if (prior.Skill!=next.Skill)
        {
            await SendAsync(stream,s,0,1361,SwitchPacket(next),"skill-switch-skill-change");
            return;
        }
        byte[] delta=SwitchPacket(next,prior);
        if (delta[0]!=0)
            await SendAsync(stream,s,0,1360,delta,"skill-switch-positions");
    }

    // 15D3A65 / 15D3CCC. The UI toggles its selection locally and sends
    // the resulting value. A second click may therefore send skill zero.
    private async Task SetSwitchAsync(Stream stream,GameSession s,byte[] body)
    {
        string error="请在城镇打开 Buff 强化窗口重新选择。";
        CharRow? updated=null;
        if (body.Length==6 && s.Phase=="Town" && CurrentPlayer(s) && s.Selected is {} row)
            updated=_store.SetSwitch(row,BitConverter.ToUInt16(body,0),body[2],body[3],
                BitConverter.ToUInt16(body,4),out error);
        if (updated==null)
        {
            await SendAsync(stream,s,1,1421,Packets.Fail(1),"skill-switch-declined");
            if(CurrentPlayer(s) && s.Phase=="Town")
            {
                await SendSwitchInventoryAsync(stream,s,"skill-switch-restored");
                await ActivityFeedbackAsync(stream,s,error);
            }
            return;
        }
        ApplyTicketRow(s,updated);
        await SendAsync(stream,s,1,1421,Packets.Ack(),"skill-switch-saved");
        var current=_store.ActiveSwitch(updated);
        bool skillOnly=body[2]==38;
        if (current.Skill!=0 && current.Parts.Length>0 && (skillOnly || body[3]!=49))
            await RecordGrowthMissionActionAsync(stream,s,15);
        if (skillOnly)
            await ActivityTextAsync(stream,s,current.Skill==0
                ? "Buff 强化已取消技能选择。" : "Buff 强化已保存技能。已登记的部位在地下城施放时生效。");
        else
            await ActivityTextAsync(stream,s,body[3]==49
                ? "该部位已取消登记，将使用当前穿戴的物品。"
                : $"Buff 强化已登记，共 {current.Parts.Length} 个部位。");
    }
}
