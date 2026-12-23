#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace FreshRoot;

internal static class NativeCashCart
{
    internal sealed record AvatarChoice(int Item,byte Option);
    internal sealed record PackageChoice(int Item,ushort Group,ushort Selection);
    internal sealed record Line(uint Product,byte Payment,byte Ability,byte Period,
        AvatarChoice[] Avatars,PackageChoice[] Packages,uint RelatedItem,ushort RelatedSlot)
    {
        internal bool Plain=>Payment==0&&Avatars.Length==0&&Packages.Length==0&&RelatedItem==0&&RelatedSlot==0;
    }
    internal sealed record Request(byte Currency,byte Gift,byte PcRoom,Line[] Lines);
    internal static Request? Read(byte[] body)
    {
        if(body.Length is <19 or >65536||body[2] is <1 or >64)return null;
        using var stream=new MemoryStream(body,false);using var reader=new BinaryReader(stream);
        byte currency=reader.ReadByte(),gift=reader.ReadByte(),count=reader.ReadByte(),pc=reader.ReadByte();
        var lines=new List<Line>(count);
        try {
            for(int n=0;n<count;n++) {
                byte payment=reader.ReadByte(),ability=reader.ReadByte(),period=reader.ReadByte();
                uint product=reader.ReadUInt32();if(product is 0 or >int.MaxValue)return null;
                int avatarCount=reader.ReadByte();if(avatarCount>64)return null;
                var avatars=new List<AvatarChoice>(avatarCount);var uniqueAvatars=new HashSet<int>();
                for(int k=0;k<avatarCount;k++) {
                    int item=reader.ReadInt32();byte option=reader.ReadByte();
                    if(item<=0||!uniqueAvatars.Add(item))return null;avatars.Add(new(item,option));
                }
                int packageCount=reader.ReadByte();if(packageCount>64)return null;
                var packages=new List<PackageChoice>(packageCount);var uniquePackages=new HashSet<(int,ushort)>();
                for(int k=0;k<packageCount;k++) {
                    int item=reader.ReadInt32();ushort group=reader.ReadUInt16(),selection=reader.ReadUInt16();
                    if(item<=0||!uniquePackages.Add((item,group)))return null;packages.Add(new(item,group,selection));
                }
                lines.Add(new(product,payment,ability,period,avatars.ToArray(),packages.ToArray(),reader.ReadUInt32(),reader.ReadUInt16()));
            }
        }catch(EndOfStreamException){return null;}
        return stream.Position==stream.Length?new(currency,gift,pc,lines.ToArray()):null;
    }
}
