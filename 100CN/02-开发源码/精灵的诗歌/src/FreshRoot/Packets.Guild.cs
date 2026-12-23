#nullable enable
using System;
using System.IO;
using System.Collections.Generic;
using System.Linq;
using System.Text;
namespace FreshRoot;

public static partial class Packets
{
    // Some recommended routes (including 100000002) have no entry in
    // DungeonBasisLevel. Their players still earn guild XP on a real clear.
    internal static uint GuildBasis(int level)=>ClearExpByLevel[Math.Clamp(level,1,100)-1];

    private static byte[] GuildPayload(Action<BinaryWriter> write)
    {
        using var ms=new MemoryStream();
        using var w=new BinaryWriter(ms);
        write(w);
        return ms.ToArray();
    }
    private static void GuildText(BinaryWriter w,string value,int max=255)
    {
        if(!NativeSocialText.Write(w,value,max))throw new InvalidDataException("公会字段长度异常");
    }
    internal static byte[] GuildLine(string text)=>GuildPayload(w=>GuildText(w,text));
    internal static byte[] GuildMemo(string name,string memo)=>GuildPayload(w=>{GuildText(w,name,30);GuildText(w,memo,30);});
    internal static byte[] GuildCreated(GuildGroup g)=>GuildPayload(w=>{w.Write(g.Id);GuildText(w,g.Name,30);});
    internal static byte[] GuildEntered(GuildGroup g,CharRow row)=>GuildPayload(w=>{
        w.Write(g.Id);w.Write(row.Id);GuildText(w,g.Name,30);GuildText(w,row.Name,30);
    });
    internal static byte[] GuildExit(string guildName,string character,byte region)=>GuildPayload(w=>{
        w.Write((byte)1);w.Write(region);GuildText(w,guildName,30);w.Write((byte)0);GuildText(w,character,30);
    });
    // N70, CN100 reader 0308AEB0. The grade table is fixed (6 x 28),
    // followed by a counted list of active services. No fictitious leases.
    internal static byte[] GuildInfo(GuildView view,byte group=0,Func<int,(byte Group,byte Channel)?>? presence=null)=>GuildPayload(w=>{
        var g=view.Group;
        GuildText(w,g.Name,49);
        w.Write((byte)(view.Character==g.Leader?1:0));w.Write((byte)0);w.Write((ushort)view.Members.Length);w.Write((byte)0);
        GuildText(w,g.Notice,240);
        w.Write((byte)1);w.Write((ushort)0);w.Write(0u);w.Write((uint)g.Xp);
        GuildText(w,view.Leader.Name,30);GuildText(w,view.Leader.Name,30);
        w.Write((ushort)view.Members.Count(m=>presence?.Invoke(m.Row.Id)!=null||presence==null&&m.Row.Id==view.Character));
        GuildText(w,g.Introduction,240);
        string[] names=["会长","副会长","优秀会员","普通会员","新会员","临时会员"];
        for(int n=0;n<names.Length;n++)
        {
            w.Write(n==0?0x7fffffff:0);
            var label=new byte[24];Encoding.GetEncoding(54936).GetBytes(names[n]).CopyTo(label,0);
            w.Write(label);
        }
        w.Write((byte)0);
        w.Write(0u);w.Write((byte)0);w.Write(0u);w.Write((byte)0);
        w.Write(new byte[19]);w.Write(group);w.Write(g.Tags);w.Write(g.JoinMode);w.Write((uint)g.Created);
        w.Write((uint)g.Tier);w.Write((uint)GuildCN.Level(g));w.Write((ulong)g.Xp);
        w.Write(0u);w.Write((uint)g.Funds);w.Write((uint)g.Crystals);w.Write((byte)0);
    });
    // CN100 C140/C141: level, group, channel and contribution fields differ
    // from the older member list. Keep pages bounded to the native 64 rows.
    internal static IEnumerable<(ushort Opcode,byte[] Body)> GuildMemberPages(GuildView view,uint reference,byte group,
        Func<int,(byte Group,byte Channel)?> presence)
    {
        var representatives=view.Members.GroupBy(m=>m.Row.AccountId).ToDictionary(m=>m.Key,m=>m.Min(p=>p.Row.Id));
        for(int offset=0;offset<view.Members.Length;offset+=64) {
            bool first=offset==0;
            var rows=view.Members.Skip(offset).Take(64).ToArray();
            yield return ((ushort)(first?140:141),GuildPayload(w=>{
                w.Write((byte)1);w.Write((uint)view.Group.Id);
                if(first){GuildText(w,view.Group.Name,30);w.Write((ushort)view.Members.Length);}
                w.Write((ushort)rows.Length);
                foreach(var (row,member) in rows) {
                    var live=presence(row.Id);
                    w.Write((uint)row.Id);GuildText(w,row.Name,30);GuildText(w,member.Memo,30);
                    w.Write((ushort)row.Level);w.Write((byte)row.Job);w.Write(CharStore.GetGrowType(row));w.Write(live?.Group??group);
                    w.Write((byte)0);w.Write(live?.Channel??byte.MaxValue);w.Write((byte)0);w.Write((byte)0);
                    w.Write((byte)(row.Id==view.Group.Leader?1:4));w.Write(0u);w.Write((uint)representatives[row.AccountId]);
                    w.Write((byte)(row.Id==representatives[row.AccountId]?1:0));GuildText(w,"",30);
                    w.Write((byte)(live==null?1:0));w.Write(live?.Group??group);w.Write((ushort)0);
                    w.Write((uint)member.Points);w.Write(0u);w.Write((uint)Math.Clamp(member.Total,0,uint.MaxValue));w.Write((ushort)0);
                }
                w.Write(reference);
            }));
        }
    }
    // 03012380 handles C67 / C139 / C140 / C141. One account fits the first page.
    internal static byte[] GuildMembers(GuildView v,int who,byte region,ushort op,Func<int,(byte Group,byte Channel)?>? presence=null)=>GuildPayload(w=>{
        bool first=op is 67 or 140, all=op is 140 or 141;
        w.Write((byte)1);w.Write(v.Group.Id);
        if(first){GuildText(w,v.Group.Name,30);w.Write((ushort)v.Members.Length);}
        w.Write((ushort)(first?v.Members.Length:0));
        if(first)foreach(var (r,person) in v.Members)
        {
            var online=presence?.Invoke(r.Id);bool live=presence==null?r.Id==who:online!=null;
            w.Write(r.Id);GuildText(w,r.Name,30);GuildText(w,"",20);
            w.Write((ushort)(live?r.Id:0));
            w.Write((byte)r.Job);w.Write(CharStore.GetGrowType(r));w.Write((byte)r.Level);
            w.Write(live);w.Write(online?.Channel??(byte)(live?1:255));w.Write((byte)(r.Id==v.Group.Leader?1:4));
            w.Write(live);w.Write(region);w.Write(person.Points);w.Write(person.Monthly);
            w.Write((byte)0);GuildText(w,person.Memo,30);w.Write(false);
            w.Write(region);w.Write((byte)0);w.Write(live);
            w.Write(0);w.Write(0);w.Write(0);w.Write((byte)0);w.Write((byte)0);
        }
        if(all)w.Write(0);
    });
    internal static byte[] GuildGrades(GuildView v,int who,byte region,ushort op,Func<int,(byte Group,byte Channel)?>? presence=null)=>GuildPayload(w=>{
        w.Write((byte)1);w.Write(v.Group.Id);
        if(op==1447)w.Write((ushort)v.Members.Length);
        w.Write((ushort)(op==1447?v.Members.Length:0));
        if(op==1447)foreach(var (r,_) in v.Members)
        {
            w.Write(region);GuildText(w,r.Name,49);
            w.Write((byte)(r.Id==v.Group.Leader?1:4));w.Write((byte)r.Level);w.Write(presence==null?r.Id==who:presence(r.Id)!=null);
        }
    });
}

