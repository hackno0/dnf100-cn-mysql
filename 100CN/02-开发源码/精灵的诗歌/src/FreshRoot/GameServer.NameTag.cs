#nullable enable
using System;
using System.Buffers.Binary;

namespace FreshRoot;

public sealed partial class GameServer
{
    // CN100 reads the timed item for the dedicated name decoration slot
    // separately from the title appearance and the ordinary worn rows.
    private static void WriteNameTag(byte[] packet, int at, CharRow? row)
    {
        if (row==null || at<0 || at>packet.Length-8) return;
        var tag=CharStore.CurrentNameTag(row);
        if (tag.Item==0) return;
        BinaryPrimitives.WriteUInt32LittleEndian(packet.AsSpan(at,4),tag.Item);
        BinaryPrimitives.WriteUInt32LittleEndian(packet.AsSpan(at+4,4),tag.Until);
    }

    // Write into the stock layout first. Later additions to the aura,
    // dye, name or pet move this record together with the rest of the tail.
    private static void WriteSceneNameTag(byte[] template,CharRow? row)
    {
        const int tail=151+4+6+14*25;
        if (template.Length==637 && template[160]==14)
            WriteNameTag(template,tail+8,row);
    }

    // Mode1Dynamic always ends in a 26-byte equipment suffix followed by
    // the skill count, three bytes per skill and 22 trailing bytes. Insert
    // before runes and companions, so neither changes the offset here.
    private static void WriteActorNameTag(byte[] packet, int skillCount,CharRow? row)
    {
        int tail=packet.Length-23-3*skillCount-26;
        if (tail>=134 && packet[0]==1 && packet[tail+26]==skillCount &&
            packet[tail+4]==0 && packet[tail+5]==0 && packet[tail+8]==0)
            WriteNameTag(packet,tail+9,row);
    }
}
