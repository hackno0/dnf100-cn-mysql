#nullable enable
using System;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading.Tasks;

namespace FreshRoot;

internal static partial class AeternaCN
{
    internal const int Horn=490019630;
}

internal static class NativeSocialText
{
    private static readonly Encoding Codec=Encoding.GetEncoding(54936,
        EncoderFallback.ExceptionFallback,DecoderFallback.ExceptionFallback);

    internal static bool Read(byte[] bytes,ref int at,int max,out string text)
    {
        text="";
        if(at<0 || at>bytes.Length-4) return false;
        int length=BitConverter.ToInt32(bytes,at);
        at+=4;
        if(length<0 || length>max || length>bytes.Length-at) return false;
        try { text=Codec.GetString(bytes,at,length); }
        catch(DecoderFallbackException) { return false; }
        at+=length;
        return !text.Any(char.IsControl);
    }

    internal static bool Write(BinaryWriter w,string value,int max)
    {
        if(value.Any(char.IsControl)) return false;
        byte[] bytes;
        try { bytes=Codec.GetBytes(value); }
        catch(EncoderFallbackException) { return false; }
        if(bytes.Length>max) return false;
        w.Write(bytes.Length);
        w.Write(bytes);
        return true;
    }
}

public sealed partial class GameServer
{
    private void WriteSpeechStanding(byte[] template,GameSession s)
    {
        if(template.Length==637 && s.Selected is {} row)
            BitConverter.GetBytes(_store.SpeechStanding(row)).CopyTo(template,556);
    }

    private byte[]? HornSpeech(GameSession s,CharRow speaker,string text,byte kind)
    {
        var channel=ChannelOp1For(s);
        using var ms=new MemoryStream();
        using var w=new BinaryWriter(ms);
        w.Write(kind);
        w.Write(channel[7]);
        w.Write((byte)0); // Unspecified origin server: the client resolves the speaker by name.
        w.Write(channel[9]);
        w.Write((ushort)speaker.Id);
        if(!NativeSocialText.Write(w,speaker.Name,29) || !NativeSocialText.Write(w,text,511) ||
            !NativeSocialText.Write(w,"",16)) return null;
        return ms.ToArray();
    }

    private async Task SendHornSpeechAsync(Stream stream,GameSession s,ushort op,byte[] body)
    {
        if(!CurrentPlayer(s) || s.Selected is not {} row) return;
        Task Deny(string reason) => ActivityFeedbackAsync(stream,s,reason+"，未扣喇叭。");
        byte kind=body[0];
        if(kind==77)
        {
            if(!ExpeditionChannel(s) || s.Phase is not ("Town" or "Dungeon") ||
                (s.Phase=="Town" ? s.Town!=AeternaStory.Town : s.Expedition?.Matches(s)!=true))
            { await Deny("请在永恒大陆频道使用"); return; }
        }
        else if(s.Phase!="Town" || s.DungeonId!=0)
        { await Deny("请回到城镇后使用服务器喇叭"); return; }
        if(op==416)
        {
            // Each 206-byte link contains more than an item code. A matching code alone
            // cannot certify the attributes or tell apart two copies of the same item.
            await Deny("暂时无法核对物品链接，请去掉链接后再发"); return;
        }
        int at=7;
        if(body.Length<11 || BitConverter.ToUInt16(body,1)!=0 ||
            !NativeSocialText.Read(body,ref at,511,out string text) || text.Length>=255)
        { await Deny("请检查喊话内容和长度"); return; }
        text=text.Replace('%',' ');
        if(string.IsNullOrWhiteSpace(text))
        { await Deny("请输入喊话文字"); return; }
        if(at!=body.Length || HornSpeech(s,row,text,kind) is not {} packet)
        { await Deny("喊话内容不完整，请重新输入"); return; }
        int slot=BitConverter.ToInt32(body,3);
        int fingerprint=StringComparer.Ordinal.GetHashCode(text);
        long now=Environment.TickCount64;
        if(s.LastExpeditionSpeech is {} previous && previous.Character==row.Id &&
            previous.Slot==slot && previous.Fingerprint==fingerprint && now-previous.At is >=0 and <500)
        { await Deny("相同的喊话刚刚已经发出"); return; }
        if(_store.SpendHorn(row,slot,kind,out int horn,out string reason) is not {} saved)
        { await Deny(reason); return; }
        ApplyTicketRow(s,saved);
        s.LastExpeditionSpeech=(row.Id,slot,fingerprint,now);
        // The native echo decrements the local stack by name before N14 reconciles it.
        await SendAsync(stream,s,0,118,packet,"ilrustrea-megaphone118");
        await SendQuestInventoryChangesAsync(stream,s,row,saved);
        if(kind!=77 && s.AcceptedQuests.Contains(6598u) &&
            CharStore.QuestRemaining(row,6598)!=CharStore.QuestRemaining(saved,6598))
            await SendAsync(stream,s,0,561,Packets.ActiveQuestList(s.AcceptedQuests,saved),"horn-title561");
        // When there are split stacks the echo may have selected the first one by code.
        // Restore any other copies to their actual counts without another echo.
        foreach(var stack in CharStore.GetInventory(saved).Where(x=>x.ItemId==horn && x.Slot!=slot))
            await SendAsync(stream,s,0,14,Packets.UpdateItem14(stack.Slot,stack.ItemId,stack.Count),"ilrustrea-horn-stack14");
        foreach(var viewer in _online.Values)
        {
            if(!CurrentPlayer(s) || s.Selected?.Id!=row.Id) break;
            if(viewer==s || (kind==77 && viewer.GamePort!=s.GamePort) || viewer.Phase is not ("Town" or "Dungeon") ||
                !CurrentPlayer(viewer) || viewer.Selected is not {} recipient ||
                recipient.Name==row.Name || _store.BlocksSpeaker(recipient,row)) continue;
            await SendToSessionAsync(viewer,0,118,packet,"ilrustrea-megaphone-peer118");
        }
    }
}
