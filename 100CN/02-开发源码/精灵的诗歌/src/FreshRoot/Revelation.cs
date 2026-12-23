#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;

namespace FreshRoot;

internal static partial class Revelation
{
    // Layout is initialized lazily because Cells is in the generated partial.
    private static readonly Lazy<SirocoQuestChain.Layout> Plan = new(BuildPlan);
    private static SirocoQuestChain.Layout BuildPlan() =>
        new(0,CharStore.RevelationDungeon,100002013,100001938,0,
            Cells.Select(c=>new SirocoQuestChain.Room(c.Map,c.X,c.Y,false)).ToArray(),0);
    internal static SirocoQuestChain.Layout Layout=>Plan.Value;
    internal static bool Active(GameSession s) => s.DungeonId==CharStore.RevelationDungeon &&
        s.DungeonDifficulty==1 && s.Selected!=null && s.Selected.AccountId==s.Account &&
        s.ActiveDungeonRoute==Layout && CharStore.RevelationMatches(s.Selected,s.RevelationEntry) &&
        Array.Exists(Cells,c=>c.Map==s.MapId);

    private static bool Cleared(GameSession s,uint map)
    {
        int total=Packets.RoomMonsterCount(map);
        return total>0 && s.KilledByMap.TryGetValue(map,out var killed) &&
            Packets.ClearedEnemyCount(map,killed)==total;
    }

    // The original single path doubles back in grid space. In particular
    // (4,3) cannot jump straight to (4,2) despite sharing a grid boundary.
    internal static bool CanMove(GameSession s,SirocoQuestChain.Room target)
    {
        if(!Active(s) || s.SettlementStarted || !Cleared(s,s.MapId)) return false;
        int from=Array.FindIndex(Cells,c=>c.Map==s.MapId);
        int to=Array.FindIndex(Cells,c=>c.Map==target.Id&&c.X==target.X&&c.Y==target.Y);
        return to>=0 && !target.Layer && (Math.Abs(from-to)==1 || Warps.Contains((s.MapId,target.Id)));
    }

    internal static bool Won(GameSession s)
    {
        if(!Active(s) || s.MapId!=Layout.Boss || !Cleared(s,s.MapId)) return false;
        // Only the four rooms inside the long branch may be bypassed.
        foreach(var cell in Cells)
            if(cell.Map is not (>=100002017 and <=100002020) && !Cleared(s,cell.Map))return false;
        return s.KilledByMap[s.MapId].Any(a=>a<=ushort.MaxValue &&
            Packets.TryGetRoomMonster(s.MapId,(ushort)a,out uint code,out _,out _) && code==109012177);
    }
}

public static partial class Packets
{
    private static void LoadRevelationRooms(Dictionary<uint,ExtendedRoom> rooms)
    {
        foreach(var cell in Revelation.Cells)
        {
            var actors=cell.Spawns.Select((m,j)=>new long[]{402+j,m.Type,135,m.Rank,0,255}).ToArray();
            rooms.Add(cell.Map,new ExtendedRoom(cell.Map,cell.X,cell.Y,actors,
                Enumerable.Range(402,actors.Length).ToArray(),
                Indexes:Enumerable.Range(0,actors.Length).ToDictionary(j=>402+j,j=>(uint)j)));
        }
    }
}

public sealed partial class GameServer
{
    private bool RevelationChannel(GameSession s)=>IsSpecialChannel(s,106) && LoginChannelType(s)==74;

    private byte[] RewardCountsFor(CharRow row)=>OculusRules.RewardCountsPacket(
        CharStore.GetDungeonCounts(row,DateTimeOffset.UtcNow),_store.SpecialRewardRemaining(row));

    // Both original vouchers specify [use action packet] 1. Like the other
    // single-use C507 items the action is echoed, the occupied slot decides.
    private async Task<bool> HandleRevelationVoucherAsync(Stream stream,GameSession s,byte[] body)
    {
        if(body.Length!=19 || s.Selected is not {} row) return false;
        ushort slot=BitConverter.ToUInt16(body,0);
        var line=CharStore.GetInventory(row).FirstOrDefault(p=>p.Slot==slot);
        if(!CharStore.RevelationVoucher(line.ItemId))return false;
        uint action=BitConverter.ToUInt32(body,7);
        bool ok=CurrentPlayer(s) && s.Phase=="Town" && s.SpecialRunKind==0 && s.SpecialRunPartyId==0 &&
            line.Count==1 && body[2]==0 && BitConverter.ToUInt32(body,3)==0 &&
            BitConverter.ToUInt32(body,11)==0 && BitConverter.ToUInt32(body,15)==0;
        var saved=ok?_store.RedeemRevelation(row,slot,line.ItemId,DateTimeOffset.UtcNow):null;
        if(saved==null)
        {
            await SendTicket507FailAsync(stream,s,slot,action);
            return true;
        }
        ApplyTicketRow(s,saved);
        var ack=new byte[8];
        ack[0]=1;
        BitConverter.GetBytes(slot).CopyTo(ack,1);
        BitConverter.GetBytes(action).CopyTo(ack,4);
        await SendAsync(stream,s,1,507,ack,"revelation-voucher507");
        await SendAsync(stream,s,0,14,Packets.UpdateItem14(slot,uint.MaxValue,0),"revelation-voucher14");
        await RefreshRevelationAsync(stream,s);
        return true;
    }

    private async Task RefreshRevelationAsync(Stream stream,GameSession s)
    {
        if(s.Selected is not {} row)return;
        await SendAsync(stream,s,0,537,_store.RevelationCounts(row),"revelation-entries537");
        await SendAsync(stream,s,0,1734,RewardCountsFor(row),"revelation-rewards1734");
        await SendAsync(stream,s,0,707,Array.Empty<byte>(),"revelation-counts707");
        foreach(var peer in OtherAdventureMembers(s))
            await SendToSessionAsync(peer,0,707,Array.Empty<byte>(),"revelation-account707");
    }

    private async Task<bool> SaveRevelationAsync(Stream stream,GameSession s)
    {
        if(!CurrentPlayer(s) || !s.SettlementStarted || !Revelation.Won(s)) return false;
        if(s.Selected is not {} before)return false;
        var after=_store.FinishRevelation(before,s.RevelationEntry,DateTimeOffset.UtcNow);
        if(after==null) return false;
        if(after!=before)
        {
            ApplyTicketRow(s,after);
            await SendQuestInventoryChangesAsync(stream,s,before,after);
            if(after.StateJson.Contains(CharStore.WeeklyMailQueue,StringComparison.Ordinal))
                await FlushAradMailAsync(s);
            await RefreshRevelationAsync(stream,s);
        }
        return true;
    }
}
