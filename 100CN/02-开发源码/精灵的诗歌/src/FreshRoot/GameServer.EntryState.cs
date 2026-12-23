using System;
using System.Collections.Generic;
using System.IO;
namespace FreshRoot;
public sealed partial class GameServer
{
    private static byte[] BuildNativeEntryState(byte[] template,CharRow row)
    {
        // Current native ACK4: two U32 + four U16 + premium count/9B rows,
        // U32 + thirty U16/U32 rows + extra count/6B rows + initial-town U32.
        // 48C2C30 then reads story-restoration mode/count, NOT watched CG flags.
        if(template.Length!=246||template[17]!=1||BitConverter.ToUInt32(template,211)!=0)throw new InvalidDataException("Unexpected select template");
        var packet=new List<byte>(template.AsSpan(0,219).ToArray());
        packet.Add(0);packet.Add(0); // No pending story restoration on login.
        Wire.PutU16(packet,0);Wire.PutU16(packet,0);
        packet.Add(row!=null&&CharStore.IsTutorialFinished(row)?(byte)1:(byte)0); // 2FF3166 ->360CFE0
        Wire.PutU16(packet,0);packet.Add(0);packet.Add(0);
        return packet.ToArray();
    }
}
