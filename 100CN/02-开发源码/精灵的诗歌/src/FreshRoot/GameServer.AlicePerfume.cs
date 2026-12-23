using System;
using System.Collections.Generic;
using System.IO;
using System.Threading.Tasks;

namespace FreshRoot;

public sealed partial class GameServer
{
    internal const uint AlicePerfume = 10162711;

    // The verified C44 stack is [throw] 2, [unlimited waste] 1, [cool time] 1500.
    // The native 2004 APC action checks HP and distance to passive object 76328.
    // A use request alone cannot finish the encounter or clear quest 3213.
    private async Task UseAlicePerfumeAsync(Stream stream, GameSession s,
        ushort slot, uint instance, long count)
    {
        const int timer = -(int)AlicePerfume;
        long now = Environment.TickCount64;
        if (s.Phase != "Dungeon" || s.PlayerDead || s.SettlementStarted || s.Selected == null ||
            !CharStore.AllowedBagPosition(s.Selected,AlicePerfume,slot) ||
            CharStore.LockedInBag(s.Selected,slot) ||
            (s.PotionReadyAt.TryGetValue(timer,out long until) && until > now))
        {
            await SendAsync(stream,s,1,44,Packets.Fail(20),"alice-perfume-denied44");
            return;
        }
        s.PotionReadyAt[timer] = now + 1500;
        var ack = new List<byte> { 1 };
        Wire.PutU16(ack,slot);
        ack.Add(0);
        Wire.PutU32(ack,instance);
        Wire.PutU32(ack,AlicePerfume);
        await SendAsync(stream,s,1,44,ack.ToArray(),"alice-perfume44");
        await SendAsync(stream,s,0,14,Packets.UpdateItem14(slot,AlicePerfume,count),"alice-perfume-keep14");
    }
}
