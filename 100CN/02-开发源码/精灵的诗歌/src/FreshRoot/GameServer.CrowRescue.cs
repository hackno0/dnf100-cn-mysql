#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;

namespace FreshRoot;

public sealed partial class GameServer
{
    private bool AtCrowBattle(GameSession s,BlackCrowRun run,bool selecting=false) =>
        s.Phase=="Dungeon" || (selecting && s.Phase=="DungeonSelect")
            ? s.SpecialRunKind==11 && ReferenceEquals(s.BlackCrow,run) && s.DungeonId==run.EntryDungeon &&
              BlackCrowRun.IsChargedDungeon(run.EntryDungeon) && s.SpecialRunPartyId==s.PartyId &&
              s.DungeonEnteredAt>=run.StartedAt && !s.SettlementStarted && !s.SettlementPublished &&
              run.InTime(DateTimeOffset.UtcNow) && CurrentPlayer(s) && s.Selected is {} row &&
              row.AccountId==s.Account && CharStore.CrowPaid(row,run,open:true)
            : false;

    private async Task PublishCrowRescuesAsync(Stream stream,GameSession s)
    {
        if(s.BlackCrow is not {} run || !AtCrowBattle(s,run,selecting:true))return;
        // N2002 countdown discards the old APC tables. Refill them once it is
        // over, before the first room creates its actors. A retry reuses the roll.
        await SendAsync(stream,s,0,2004,run.RescueRoomPacket(),"blackcrow-apc-rooms2004");
        if(run.RestoreAllies() is {} restored)
            await SendAsync(stream,s,0,2005,restored,"blackcrow-apc-restore2005");
        if(run.EntryDungeon is BlackCrowRun.Weekly or BlackCrowRun.Solo)
            await SendAsync(stream,s,0,2003,run.IntrusionFlags(),"blackcrow-invasions2003");
    }

    private async Task CompleteCrowRescueAsync(GameSession s)
    {
        // rescueapctrigger/Action/checkclear.act excludes exactly 109012126.
        // The CUSTOM 1 action follows the last real enemy, not a GET OUT report.
        if(s.BlackCrow is not {} run || !AtCrowBattle(s,run) ||
           !s.KilledByMap.TryGetValue(s.MapId,out var killed))return;
        var enemies=RoomMonstersFor(s);
        if(!enemies.Any(m=>run.IsRescueTrigger(m.Item2)) ||
            enemies.Any(m=>!run.IsRescueTrigger(m.Item2) && !killed.Contains(m.Item1)))return;
        var members=CrowMembers(s,run);
        if(members.Length!=s.SpecialRunMembers || !members.Contains(s) ||
            members.Any(p=>!AtCrowBattle(p,run) || p.MapId!=s.MapId))return;
        int[] owners=members.Where(p=>!p.PlayerDead).Select(p=>p.Selected!.Id).ToArray();
        if(run.RescueClearedRoom(s.MapId,owners) is not {} notice)return;
        foreach(var viewer in members)
            await SendToSessionAsync(viewer,0,2005,notice,"blackcrow-rescued2005");
    }

    private async Task CrowActionAsync(Stream stream,GameSession s,ushort op,byte[] body)
    {
        Task Reject()=>SendAsync(stream,s,1,op,Packets.Fail(20),"blackcrow-apc-denied");
        await _partyGate.WaitAsync();
        try
        {
            if(body.Length!=0 || s.PlayerDead || s.BlackCrow is not {} run || !AtCrowBattle(s,run) ||
                s.Selected is not {} row)
            {
                await Reject();
                return;
            }
            var members=CrowMembers(s,run);
            if(members.Length!=s.SpecialRunMembers || !members.Contains(s) ||
                members.Any(p=>!AtCrowBattle(p,run) || p.MapId!=s.MapId))
            {
                await Reject();
                return;
            }
            var ack=new List<byte>{1};
            if(op==1853)
            {
                if(!RoomClearedFor(s) || !run.ResetCooldown(row.Id,s.MapId))
                {
                    await Reject();
                    return;
                }
                Wire.PutU32(ack,1);
                await SendAsync(stream,s,1,1853,ack.ToArray(),"blackcrow-reset-used1853");
                return;
            }
            s.KilledByMap.TryGetValue(s.MapId,out var dead);
            var living=RoomMonstersFor(s)
                .Where(m=>!run.IsRescueTrigger(m.Item2) && dead?.Contains(m.Item1)!=true)
                .Select(m=>m.Item2).ToArray();
            await PublishTeamBuffsAsync(stream,s);
            if(run.UseAlly(row.Id,living) is not {} used)
            {
                await Reject();
                return;
            }
            Wire.PutU32(ack,used.Ally);
            Wire.PutI32(ack,used.Used);
            // The 38.9.12.0 receiver executes the one passive, then checks
            // 1382 for Jenna and performs the other five calls locally.
            await SendAsync(stream,s,1,1852,ack.ToArray(),"blackcrow-use-apc1852");
            foreach(var viewer in members.Where(p=>p!=s))
                await SendToSessionAsync(viewer,0,2005,used.Status,"blackcrow-apc-uses2005");
        }
        finally { _partyGate.Release(); }
    }
}
