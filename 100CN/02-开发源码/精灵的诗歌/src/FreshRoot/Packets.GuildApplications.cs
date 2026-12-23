#nullable enable
using System;
using System.IO;
using System.Linq;

namespace FreshRoot;

internal static class GuildApplicationPackets
{
    internal sealed record Search(byte Mode,string Name,uint Tags,byte Page);
    internal static bool Command(ushort opcode)=>opcode is 347 or 348 or 349 or 350 or 351 or 352 or 365 or 737 or 1445;
    internal static bool Padding(byte[] body,int at)=>at>=0&&at<=body.Length&&body.Length-at<16&&body.AsSpan(at).IndexOfAnyExcept((byte)0)<0;
    internal static bool Name(byte[] body,out string name)
    {
        int at=0;return NativeSocialText.Read(body,ref at,49,out name)&&!string.IsNullOrWhiteSpace(name)&&Padding(body,at);
    }
    internal static bool Application(byte[] body,out string name,out string message)
    {
        message="";int at=0;
        if(!NativeSocialText.Read(body,ref at,49,out name)||string.IsNullOrWhiteSpace(name))return false;
        if(Padding(body,at))return true;
        return NativeSocialText.Read(body,ref at,240,out message)&&Padding(body,at);
    }
    internal static Search? ReadSearch(byte[] body)
    {
        if(body.Length<5)return null;
        if(body[0]==2&&body.Length>=6&&Padding(body,6))return new(2,"",BitConverter.ToUInt32(body,1),body[5]);
        if(body[0]>1)return null;
        int at=1;
        return NativeSocialText.Read(body,ref at,49,out var name)&&!string.IsNullOrWhiteSpace(name)&&Padding(body,at)
            ?new(body[0],name,0,0):null;
    }
    private static byte[] Write(Action<BinaryWriter> action)
    {
        using var stream=new MemoryStream();using var writer=new BinaryWriter(stream);action(writer);return stream.ToArray();
    }
    private static void Text(BinaryWriter writer,string value,int max=240)
    {
        if(!NativeSocialText.Write(writer,value,max))throw new InvalidDataException("公会字段格式异常。");
    }
    internal static byte[] SearchReply(int total,byte page,GuildDirectoryEntry[] rows)=>Write(w=>{
        w.Write((byte)1);w.Write((uint)total);w.Write(page);w.Write((byte)rows.Length);
        foreach(var row in rows) {
            w.Write((uint)row.Group.Id);w.Write(row.Group.JoinMode);w.Write(row.Group.Tags);w.Write((ushort)row.Members);w.Write(0u);
            Text(w,row.Group.Name,49);Text(w,row.Leader.Name,30);Text(w,row.Group.Introduction);
            w.Write(0u);w.Write((byte)1);w.Write((byte)1);
        }
    });
    internal static byte[] Details(GuildDirectoryEntry row)=>Write(w=>{
        var guild=row.Group;
        w.Write((byte)1);w.Write((uint)guild.Id);Text(w,guild.Name,49);w.Write((ushort)row.Members);Text(w,row.Leader.Name,30);w.Write(0u);
        var tags=Enumerable.Range(0,7).Where(n=>(guild.Tags&(1u<<n))!=0).Select(n=>(byte)n).ToArray();
        w.Write((byte)tags.Length);w.Write(tags);Text(w,guild.Introduction);
        w.Write(guild.JoinMode);w.Write(guild.Tags);w.Write(0u);w.Write((uint)guild.Created);
        w.Write((uint)GuildCN.MemberLimit);w.Write(0u);w.Write((byte)1);w.Write((byte)1);
    });
    internal static byte[] Check(GuildDirectoryEntry row)=>Write(w=>{
        w.Write((byte)1);Text(w,row.Group.Name,49);Text(w,row.Leader.Name,30);
        w.Write((uint)row.Members);w.Write((uint)GuildCN.MemberLimit);w.Write(row.Group.JoinMode);
    });
    internal static byte[] Applied(GuildDirectoryEntry row)=>Write(w=>{
        w.Write((byte)1);w.Write((uint)row.Group.Id);Text(w,row.Group.Name,49);Text(w,row.Leader.Name,30);
        w.Write((uint)row.Members);w.Write(row.Group.JoinMode);
    });
    internal static byte[] Pending(GuildDirectoryEntry? row)=>row==null?[0]:Write(w=>{
        w.Write((byte)1);w.Write((uint)row.Group.Id);Text(w,row.Group.Name,49);Text(w,row.Leader.Name,30);
        w.Write(0u);w.Write((uint)row.Members);w.Write((byte)0);Text(w,row.Group.Introduction);
    });
    internal static byte[] Applications((CharRow Row,GuildApplication Application)[] rows)=>Write(w=>{
        w.Write((byte)1);w.Write((uint)rows.Length);
        foreach(var (row,application) in rows) {
            w.Write((uint)row.Id);Text(w,row.Name,30);w.Write((byte)row.Job);w.Write(CharStore.GetGrowType(row));
            w.Write((byte)row.Level);w.Write((byte)0);Text(w,application.Message);w.Write((uint)Math.Clamp(application.Created,0,uint.MaxValue));
            w.Write((byte)0);w.Write(application.Group);
        }
    });
    internal static byte[] Invitation(GuildView view,string inviter)=>Write(w=>{
        var guild=view.Group;
        Text(w,guild.Name,49);Text(w,inviter,30);Text(w,guild.Introduction);
        w.Write(0u);w.Write((ushort)view.Members.Length);
        var tags=Enumerable.Range(0,7).Where(bit=>(guild.Tags&(1u<<bit))!=0).Select(bit=>(byte)bit).ToArray();
        w.Write((byte)tags.Length);w.Write(tags);w.Write((uint)guild.Id);Text(w,view.Leader.Name,30);
        w.Write(guild.Tags);w.Write(0u);w.Write((uint)guild.Created);w.Write((uint)GuildCN.MemberLimit);
        w.Write((uint)guild.Tier);w.Write((uint)GuildCN.Level(guild));
    });
    internal static byte[] InvitationResult(bool accepted,string target)=>Write(w=>{w.Write((byte)(accepted?1:0));Text(w,target,30);});
}
