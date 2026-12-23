using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;

namespace FreshRoot;

public sealed partial class GameServer
{
    // C44 is the PVF use-item route for slot tickets. Older handlers also send
    // C507 action 130. Both must commit the same native quests exactly once.
    private async Task<bool> UseGrowthTicketAsync(Stream stream, GameSession s, CharRow row,
        ushort slot, long ticket, ushort command, uint instance)
    {
        if (!CompletionTickets.Active.TryGetValue(ticket,out var rule)) return false;
        if (command == 44 && AdventureRules.Product(ticket) != null) return false;
        var quests = rule.Quests;
        int minLevel = rule.Level, bit = rule.SlotBit;
        // Awakening requires the explicit action 119 or 122. Never discard it as a consumable.
        if (quests.Length > 0 && CurrentPlayer(s) && s.Phase == "Town" && s.Selected?.Id == row.Id
            && s.Account == row.AccountId && row.Level >= minLevel && !CharStore.LockedInBag(row,slot) &&
            (DateTimeOffset.UtcNow - s.LastTicketUse).TotalMilliseconds >= 1000 &&
            (CharStore.GetEquipSlotStat(row) & bit) == 0 &&
            !CharStore.GetCompletedQuests(row).Contains(quests[^1]))
        {
            var change = _store.CommitCompletionTicket(row, slot, ticket, quests, bit, null);
            if (change.Row != null)
            {
                ApplyTicketRow(s, change.Row);
                s.LastTicketUse = DateTimeOffset.UtcNow;
                var ack = new List<byte> { 1 };
                Wire.PutU16(ack, slot);
                ack.Add(0);
                Wire.PutU32(ack, command == 44 ? instance : 130u);
                if (command == 44) Wire.PutU32(ack, (uint)ticket);
                await SendAsync(stream, s, 1, command, ack.ToArray(), "growth-ticket");
                await SendAsync(stream, s, 0, 14, Packets.UpdateItem14(slot,
                    change.Remaining > 0 ? ticket : uint.MaxValue, change.Remaining), "growth-ticket14");
                await ProjectCompletionTicketsAsync(stream, s, quests);
                return true;
            }
        }
        if (command == 507) await SendTicket507FailAsync(stream, s, slot, 130);
        else await SendAsync(stream, s, 1, 44, Packets.Fail(20), "growth-ticket-rejected44");
        return true;
    }
}
