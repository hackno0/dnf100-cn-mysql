#nullable enable
using System;
using System.IO;
using System.Linq;

namespace FreshRoot;

public sealed class MarketConfig
{
    public bool Enabled {get;set;}
    public int MaximumListings {get;set;}=30;
    public int RegistrationDeposit {get;set;}=10000;
    public bool BotEnabled {get;set;}
    internal void Validate()
    {
        if(MaximumListings is <1 or >255||RegistrationDeposit<0)throw new InvalidDataException("Invalid native market limits.");
    }
}

internal static class NativeAuction
{
    internal sealed record Registration(byte List,ushort Slot,int Item,int Quantity,int Starting,int Buyout,int Unit,int Hours);
    internal sealed record Query(int Offset,int[] Items,bool Own);
    internal static bool Padding(byte[] body,int size)=>size<=body.Length&&body.Length-size<16&&body.AsSpan(size).IndexOfAnyExcept((byte)0)<0;
    internal static Registration? ReadRegistration(byte[] body)
    {
        if(!Padding(body,40)||body[0]!=0||body[1]!=0)return null;
        return new(body[1],BitConverter.ToUInt16(body,2),BitConverter.ToInt32(body,4),BitConverter.ToInt32(body,8),
            BitConverter.ToInt32(body,12),BitConverter.ToInt32(body,16),BitConverter.ToInt32(body,20),BitConverter.ToInt32(body,24));
    }
    internal static ulong Key(ulong id,long expires)=>checked(((ulong)(uint)expires<<32)|(uint)id);
    internal static Query? ReadQuery(ushort opcode,byte[] body)
    {
        if(opcode==188)return Padding(body,1)&&body[0]==0?new(0,[],true):null;
        if(body.Length<8||body[0]!=0)return null;
        int count=opcode==186?body[7]:0,descriptor=opcode==186?10+8*count:12;
        if(count>20||opcode==186&&count==0||!Padding(body,descriptor+173))return null;
        int offset=BitConverter.ToInt32(body,1);if(offset<0||offset%10!=0)return null;
        if(opcode==187&&(BitConverter.ToUInt16(body,5)!=50031||body[7]!=8||body[8]!=0||body[9]!=31||body[10]!=0||body[11]!=100))return null;
        var items=Enumerable.Range(0,count).Select(index=>BitConverter.ToInt32(body,10+8*index)).ToArray();
        if(items.Any(item=>item<=0))return null;
        return new(offset,items.Distinct().ToArray(),false);
    }
    internal static byte[] Average(uint price)
    {
        var packet=new byte[58];packet[0]=1;BitConverter.GetBytes(Math.Max(1u,price)).CopyTo(packet,2);return packet;
    }
    internal static byte[] Mutation(ushort opcode,bool ok)=>ok?opcode==334?[1]:[1,0]:opcode==334?[0,210,0]:[0,210,0,0];
    internal static byte[] Row(ulong key,long item,long count,uint price,uint buyout,uint bid,byte[]? raw,bool own)
    {
        var packet=new byte[208];BitConverter.GetBytes(key).CopyTo(packet,0);
        uint displayedTotal=buyout==uint.MaxValue ? bid>0?bid:price : buyout;
        BitConverter.GetBytes(checked((uint)(displayedTotal/count))).CopyTo(packet,own?8:12);BitConverter.GetBytes(buyout).CopyTo(packet,own?12:16);
        raw=raw==null?Packets.UpdateItem14(9,item,count)[3..]:(byte[])raw.Clone();
        if(raw.Length!=153||BitConverter.ToUInt32(raw,2)!=item)throw new InvalidDataException("Auction item snapshot mismatch");
        if(CharStore.CategoryRange(item).Start!=9)BitConverter.GetBytes(checked((uint)count)).CopyTo(raw,6);
        raw.AsSpan(110,4).CopyTo(packet.AsSpan(own?200:20));
        int at=own?30:25;
        packet[at]=(byte)(CharStore.CategoryRange(item).Start switch {9=>1,65=>2,121=>3,177=>4,233=>10,289=>9,_=>0});
        raw.AsSpan(2,4).CopyTo(packet.AsSpan(at+2));packet[at+6]=raw[10];raw.AsSpan(6,4).CopyTo(packet.AsSpan(at+7));
        if(BitConverter.ToInt32(packet,at+7)==0)BitConverter.GetBytes(1).CopyTo(packet,at+7);
        raw.AsSpan(11,2).CopyTo(packet.AsSpan(at+11));raw.AsSpan(14,4).CopyTo(packet.AsSpan(at+13));raw.AsSpan(19,3).CopyTo(packet.AsSpan(at+17));
        raw.AsSpan(56,4).CopyTo(packet.AsSpan(at+33));raw.AsSpan(97,4).CopyTo(packet.AsSpan(at+70));raw.AsSpan(114,5).CopyTo(packet.AsSpan(at+82));
        raw.AsSpan(120,4).CopyTo(packet.AsSpan(at+88));raw.AsSpan(128,20).CopyTo(packet.AsSpan(at+92));return packet;
    }
}
