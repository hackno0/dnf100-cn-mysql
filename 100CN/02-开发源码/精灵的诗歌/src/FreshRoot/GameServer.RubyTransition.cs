#nullable enable
using System;
using System.IO;
using System.Threading.Tasks;

namespace FreshRoot;

public sealed partial class GameServer
{
    // This is a preview only. The receipt, quest, place and fatigue are all
    // checked again by the actual C16 before the following layer is charged.
    private uint RubyNextPaidFloor(GameSession s)
    {
        if (!CurrentPlayer(s) || s.Selected is not {} row || s.Town!=42 || s.Area!=0 ||
            !s.SettlementStarted || !s.SettlementPublished || !CharStore.RubyUnlocked03(row) ||
            RubyFloor03.Find(s) is not {} previous || !previous.Won(s)) return 0;
        if (s.PartyId!=0)
        {
            var party=_parties.Members(s.PartyId);
            if (party.Count!=1 || party[0].Item2!=row.Id) return 0;
        }
        var now=DateTimeOffset.UtcNow;
        return previous.Week==CharStore.DungeonCountsWeek(now) &&
            CharStore.RubyReceipt03(row,previous,settled:true) &&
            (GmPanelRates.FreeFatigue || CharStore.GetFatigueAt(row,now)>0) ? RubyFloor03.Next(previous.Floor) : 0;
    }

    private bool RubyMayEnterTomb(GameSession s,RubyFloor03.Run from,uint requested)
    {
        if (_store.PostgresUp || from.IsTomb || !RubyFloor03.Hidden(requested) || from.Portal!=requested ||
            !CurrentPlayer(s) || s.Selected is not {} row || s.Town!=42 || s.Area!=0 ||
            !s.SettlementStarted || !s.SettlementPublished || !from.Won(s) ||
            !CharStore.RubyUnlocked03(row) || !CharStore.RubyReceipt03(row,from,true)) return false;
        if (s.PartyId!=0)
        {
            var party=_parties.Members(s.PartyId);
            if (party.Count!=1 || party[0].Item2!=row.Id) return false;
        }
        var now=DateTimeOffset.UtcNow;
        return from.Week==CharStore.DungeonCountsWeek(now) && CharStore.GetFatigueAt(row,now)>=GmPanelRates.Cost(RubyFloor03.TombCost);
    }

    // The normal repeat action (choice zero) continues to the next floor.
    // Never reopen the previous one, including the gap between 50 and 51.
    private async Task ContinueRubyAsync(Stream stream,GameSession s,string remote,byte[] body)
    {
        uint next=RubyNextPaidFloor(s);
        if (RubyFloor03.Find(s) is not {} previous || next==0 && !RubyMayEnterTomb(s,previous,previous.Portal))
        {
            await SendAsync(stream,s,1,72,new byte[]{0,22,0,0},"ruby-no-more72");
            return;
        }
        if (body[0]==2)
        {
            if (body.Length==3 && body[2]==1)
                await SendAsync(stream,s,1,72,new byte[]{1,2,0},"ruby-next-preview72");
            return;
        }
        // 普通下一层与伪墓都先发 1,0。只有待选伪墓时留给原客户端报选图，
        // 不能替玩家预先填下一层、抢扣两点，或擅自改为三点的伪墓。
        if (RubyMayEnterTomb(s,previous,previous.Portal))
        {
            await SendAsync(stream,s,1,72,new byte[]{1,1,0},"ruby-choice72");
            if (!previous.OfferedSelector)
            {
                await SendAsync(stream,s,0,27,new byte[47],"ruby-choice27");
                previous.OfferedSelector=true;
            }
            return;
        }
        var enter=new byte[25];
        BitConverter.GetBytes(next).CopyTo(enter,0);
        enter[4]=2;
        // Already in the current command's serialized scope. Keep the full
        // C16 post-processing for pet and event fatigue. Acknowledge C72 only
        // once the new receipt and fatigue have been committed.
        await DispatchTestSerializedAsync(stream,s,remote,16,enter,previous);
    }

    private Task DenyRubyEntry03Async(Stream stream,GameSession s,RubyFloor03.Run? previous,string reason) =>
        previous==null ? SendAsync(stream,s,1,16,Packets.Fail(20),reason) :
            SendAsync(stream,s,1,72,new byte[]{0,22,0,0},"ruby-next-denied72");
}
