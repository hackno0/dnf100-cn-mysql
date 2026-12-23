#nullable enable
using System.Collections.Generic;

namespace FreshRoot;

public static partial class Packets
{
    // Notification 1884 has its own reader, separate from the team profile.
    // Each row is the box ID, its purchase count and the adventure coin cost.
    internal static byte[] AradGabrielShop(AradGabrielState state)
    {
        var offer=AradGabriel.Current(state);
        var bytes=new List<byte>(24);
        Wire.PutU32(bytes,offer==null ? 0u : 1u);
        Wire.PutU32(bytes,state.Day==CharStore.AdventureServiceDay() ? (uint)state.Opens : 0u);
        Wire.PutU32(bytes,offer==null ? 0u : 1u);
        if (offer!=null)
        {
            Wire.PutU32(bytes,offer.Item);
            Wire.PutU32(bytes,state.Sold ? 1u : 0u);
            Wire.PutU32(bytes,(uint)offer.Price);
        }
        return bytes.ToArray();
    }
}
