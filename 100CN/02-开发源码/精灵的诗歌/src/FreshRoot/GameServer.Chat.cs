#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading.Tasks;

namespace FreshRoot;

// CN100 formats are cross-checked against the same-client native multiplayer
// reference. Identity always comes from the authenticated server-side session.
internal static class NativeChat
{
    internal const ushort OrdinaryNotice=12,NamedNotice=65;
    internal const byte RoleWhisper=1,OneToOne=38,AdventureWhisper=68,Unavailable=21;
    internal sealed record Request(byte Mode,string Text,string Target="",byte Group=0);
    internal static bool Named(byte mode)=>mode is 1 or 38 or 42 or 43 or 68 or 70;
    internal static bool Public(byte mode)=>mode is 0 or 2 or 3 or 6;
    internal static Request? Read(byte[] body)
    {
        if(body.Length<11||!Public(body[0])&&!Named(body[0]))return null;
        int at=7;
        if(!NativeSocialText.Read(body,ref at,255,out string text)||string.IsNullOrWhiteSpace(text))return null;
        byte mode=body[0] switch{42=>OneToOne,70=>AdventureWhisper,_=>body[0]};
        if(Named(mode)) {
            if(!NativeSocialText.Read(body,ref at,30,out string target)||string.IsNullOrWhiteSpace(target)||
                body.Length-at is <1 or >16||body.AsSpan(at+1).IndexOfAnyExcept((byte)0)>=0)return null;
            return new(mode,text,target,body[at]);
        }
        if(body.Length-at>16||body.AsSpan(at).IndexOfAnyExcept((byte)0)>=0)return null;
        return new(mode,text);
    }
    internal static byte[]? Ordinary(byte mode,ushort actor,byte group,string name,string text)
    {
        using var stream=new MemoryStream();using var writer=new BinaryWriter(stream);
        writer.Write(mode);writer.Write(actor);writer.Write(group);
        if(!NativeSocialText.Write(writer,text,255)||!NativeSocialText.Write(writer,name,30))return null;
        return stream.ToArray();
    }
    internal static byte[]? Private(byte mode,byte status,byte group,string origin,string text,string adventure,string? peer=null)
    {
        using var stream=new MemoryStream();using var writer=new BinaryWriter(stream);
        writer.Write(mode);writer.Write(status);
        if(!NativeSocialText.Write(writer,origin,30))return null;
        writer.Write(group);
        if(!NativeSocialText.Write(writer,text,255)||!NativeSocialText.Write(writer,adventure,16))return null;
        if(mode==OneToOne&&!NativeSocialText.Write(writer,peer??origin,30))return null;
        return stream.ToArray();
    }
    internal static string PrivateEcho(string target,string text)
    {
        string value=$"悄悄话给 {target}：{text}";
        var codec=Encoding.GetEncoding(54936);
        while(codec.GetByteCount(value)>255)value=value[..^1];
        return value;
    }
    internal static string AdventureLabel(string value)
    {
        var codec=Encoding.GetEncoding(54936);
        while(value.Length>0&&codec.GetByteCount(value)>16)value=value[..^1];
        return value;
    }
}

public sealed partial class GameServer
{
    private async Task HandleNativeChatAsync(Stream stream,GameSession sender,byte[] body)
    {
        if(!CurrentPlayer(sender)||sender.Selected is not {} row||sender.Phase is not ("Town" or "Dungeon")||
            NativeChat.Read(body) is not {} request)return;
        long now=Environment.TickCount64;
        if(sender.LastChatTick!=0&&now-sender.LastChatTick<250)return;
        sender.LastChatTick=now;
        byte group=ChannelOp1For(sender)[7];
        if(_store.SpeechStanding(row)>=300) {
            await ActivityFeedbackAsync(stream,sender,"当前角色的发言受到限制。");return;
        }
        if(request.Mode==6) {await PublishGuildLineAsync(sender,request.Text,false);return;}
        var candidates=_online.Values.Where(s=>CurrentPlayer(s)&&s.Stream!=null&&s.Phase is "Town" or "Dungeon").ToArray();
        if(NativeChat.Public(request.Mode)) {
            var packet=NativeChat.Ordinary(request.Mode,checked((ushort)row.Id),group,row.Name,request.Text);
            if(packet==null)return;
            var members=request.Mode==2&&sender.PartyId!=0?_parties.Members(sender.PartyId):[];
            foreach(var target in candidates) {
                bool allowed=request.Mode==2
                    ? target==sender||sender.PartyId!=0&&target.PartyId==sender.PartyId&&
                        members.Any(m=>m.Item1==target.Account&&m.Item2==(uint)target.Selected!.Id)
                    : target==sender||SharesTown(sender,target)||
                        sender.Phase=="Dungeon"&&SeesScenePlayer(sender,target,row.Id);
                if(!allowed||target.Selected is not {} viewer||target!=sender&&_store.BlocksSpeaker(viewer,row))continue;
                await SendToSessionAsync(target,0,NativeChat.OrdinaryNotice,packet,"native-chat12");
            }
            return;
        }
        if(request.Group!=0&&request.Group!=group) {
            await Unavailable();return;
        }
        var matches=candidates.Where(s=>s!=sender&&s.Selected is {} role&&
            (request.Mode==NativeChat.AdventureWhisper
                ? string.Equals(_store.GetAdventureGroup(role.AccountId),request.Target,StringComparison.Ordinal)
                : string.Equals(role.Name,request.Target,StringComparison.Ordinal))).Take(2).ToArray();
        if(matches.Length!=1||matches[0].Selected is not {} recipient||_store.BlocksSpeaker(recipient,row)) {
            await Unavailable();return;
        }
        string adventure=NativeChat.AdventureLabel(_store.GetAdventureGroup(row.AccountId)??"");
        var message=NativeChat.Private(request.Mode,0,group,row.Name,request.Text,adventure);
        if(message==null)return;
        await SendToSessionAsync(matches[0],0,NativeChat.NamedNotice,message,"native-private65");
        if(!CurrentPlayer(matches[0])||matches[0].Stream==null){await Unavailable();return;}
        byte[]? echo=request.Mode is NativeChat.RoleWhisper or 43
            ? NativeChat.Ordinary(3,checked((ushort)row.Id),group,row.Name,NativeChat.PrivateEcho(request.Target,request.Text))
            : NativeChat.Private(request.Mode,0,group,row.Name,request.Text,adventure,recipient.Name);
        if(echo!=null)await SendAsync(stream,sender,0,request.Mode is NativeChat.RoleWhisper or 43?NativeChat.OrdinaryNotice:NativeChat.NamedNotice,echo,"native-private-echo");
        async Task Unavailable() {
            var failure=NativeChat.Private(request.Mode==43?NativeChat.RoleWhisper:request.Mode,NativeChat.Unavailable,group,request.Target,"","");
            if(failure!=null)await SendAsync(stream,sender,0,NativeChat.NamedNotice,failure,"native-private-unavailable65");
        }
    }

    private async Task PublishGuildLineAsync(GameSession sender,string text,bool rateLimit=true)
    {
        if(!CurrentPlayer(sender)||sender.Selected is not {} row||sender.Stream==null||sender.Phase is not ("Town" or "Dungeon")||
            !GuildCN.Line(text,255)||_store.SpeechStanding(row)>=300)return;
        long now=Environment.TickCount64;
        if(rateLimit&&sender.LastChatTick!=0&&now-sender.LastChatTick<250)return;
        sender.LastChatTick=now;
        if(_store.GuildFor(row,DateTimeOffset.UtcNow) is not {} guild) {
            await ActivityTextAsync(sender.Stream,sender,"请先加入公会。");return;
        }
        byte group=ChannelOp1For(sender)[7];
        var packet=NativeChat.Ordinary(6,checked((ushort)row.Id),group,row.Name,text);
        if(packet==null)return;
        var members=guild.Members.ToDictionary(m=>m.Row.Id,m=>m.Row.AccountId);
        foreach(var target in _online.Values.Where(CurrentPlayer).ToArray()) {
            if(target.Selected is not {} viewer||target.Stream==null||!members.TryGetValue(viewer.Id,out var account)||viewer.AccountId!=account||
                target.Phase is not ("Town" or "Dungeon")||target!=sender&&_store.BlocksSpeaker(viewer,row))continue;
            await SendToSessionAsync(target,0,NativeChat.OrdinaryNotice,packet,"native-guild-chat12");
        }
        if(CurrentPlayer(sender)&&sender.Selected is {} current&&current.Id==row.Id) {
            var earned=_store.GuildDo(current,GuildAction.Speech,DateTimeOffset.UtcNow,text);
            if(earned.Ok) {
                ApplyTicketRow(sender,earned.Row);
                if(_store.GuildFor(sender.Selected,DateTimeOffset.UtcNow) is {} updated)await GuildShowAsync(sender.Stream,sender,updated);
                if(earned.Message.Length>0)await ActivityTextAsync(sender.Stream,sender,earned.Message);
            }
        }
    }
}
