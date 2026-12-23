#nullable enable
using System;
using System.IO;
using System.Threading.Tasks;

namespace FreshRoot;

internal static class BlockListPacket
{
    internal static byte[]? Entry(CharStore.BlockedAccount row,bool date)
    {
        using var ms=new MemoryStream();
        using var w=new BinaryWriter(ms);
        if(!NativeSocialText.Write(w,row.Name,30)) return null;
        if(date)
        {
            w.Write((byte)(row.Added.Year-1900));
            w.Write((byte)(row.Added.Month-1));
            w.Write((byte)row.Added.Day);
        }
        w.Write(row.Job);
        w.Write(row.Growth);
        w.Write(row.Region);
        if(!NativeSocialText.Write(w,row.Group,16) || !NativeSocialText.Write(w,row.Note,40)) return null;
        return ms.ToArray();
    }

    internal static byte[] List(CharStore.BlockedAccount[] entries)
    {
        if(entries.Length>ushort.MaxValue) return Packets.Fail(20);
        using var ms=new MemoryStream();
        using var w=new BinaryWriter(ms);
        w.Write((byte)1);
        w.Write((ushort)entries.Length);
        foreach(var row in entries)
        {
            if(Entry(row,true) is not {} data) return Packets.Fail(20);
            w.Write(data);
        }
        return ms.ToArray();
    }

    internal static byte[] Result(ushort op,CharStore.BlockedAccount row)
    {
        using var ms=new MemoryStream();
        using var w=new BinaryWriter(ms);
        w.Write((byte)1);
        if(op==118)
        {
            if(Entry(row,false) is not {} data) return Packets.Fail(20);
            w.Write(data);
        }
        else
        {
            w.Write(1);
            if(!NativeSocialText.Write(w,row.Group,16)) return Packets.Fail(20);
        }
        return ms.ToArray();
    }
}

public sealed partial class GameServer
{
    private async Task SendSocialBlocksAsync(Stream stream,GameSession s)
    {
        if(!s.Authed || string.IsNullOrEmpty(s.Account)) return;
        var entries=_store.BlockList(s.Account);
        await SendAsync(stream,s,1,120,BlockListPacket.List(entries),"account-blacklist120");
    }

    private async Task EditSocialBlocksAsync(Stream stream,GameSession s,ushort op,byte[] body)
    {
        if(!CurrentPlayer(s) || s.Selected is not {} owner) return;
        int at=0;
        string reason="名单请求不完整，请重新打开";
        CharStore.BlockedAccount? change=null;
        if(op==1530)
        {
            reason="请检查备注长度，不要使用百分号或换行";
            if(NativeSocialText.Read(body,ref at,16,out string group) &&
                NativeSocialText.Read(body,ref at,40,out string note) && at==body.Length && !note.Contains('%'))
                change=_store.UpdateBlockList(owner,op,"",0,group,note,out reason);
        }
        else if(NativeSocialText.Read(body,ref at,30,out string name) && at<body.Length)
        {
            byte region=body[at++];
            if(NativeSocialText.Read(body,ref at,16,out string group) && at==body.Length)
                change=_store.UpdateBlockList(owner,op,name,region,group,"",out reason);
        }
        // The client applies the memo immediately. N1530 belongs to a different feature.
        if(op!=1530) await SendAsync(stream,s,1,op,change==null ? Packets.Fail(20) :
            BlockListPacket.Result(op,change),"account-blacklist-edit");
        if(change!=null) return;
        await SendSocialBlocksAsync(stream,s);
        await ActivityFeedbackAsync(stream,s,"黑名单 · "+reason+"。");
    }
}
