#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;

namespace FreshRoot;

internal static partial class OperationHope
{
    internal sealed class Run
    {
        internal readonly int Owner;
        internal readonly Guid Token;
        internal readonly SirocoQuestChain.Layout Layout;
        internal readonly List<uint> Path=[550040];
        internal Run(int owner,byte maze)
        {
            Owner=owner;
            Token=Guid.NewGuid();
            var rooms=Grids[maze].Select(k=>k==550025 ? new SirocoQuestChain.Room(k,8,1,false)
                : new SirocoQuestChain.Room(k,Cells[k].X,Cells[k].Y,false)).ToArray();
            Layout=new(0,CharStore.HopeDungeon,550040,550025,0,rooms,maze);
        }

        internal bool Active(GameSession s) =>
            s.DungeonId==CharStore.HopeDungeon && s.DungeonDifficulty==2 && s.Selected?.Id==Owner &&
            s.Account==s.Selected.AccountId && s.ActiveDungeonRoute==Layout && Path[^1]==s.MapId &&
            CharStore.HopePaid(s.Selected,Token,Layout.Maze);

        // Adjacency alone is insufficient. The exits refer to next *areas*
        // and may warp across several columns of the client minimap.
        private bool Link(uint from,uint to)
        {
            if(!Cells.TryGetValue(from,out var a) || !Cells.TryGetValue(to,out var b) ||
               !Grids[Layout.Maze].Contains(to)) return false;
            if(a.Paid)return !b.Paid && a.Dest.Contains(b.Area);
            return b.Paid && a.Area==b.Area && Math.Abs(a.X-b.X)+Math.Abs(a.Y-b.Y)==1;
        }

        private static bool Cleared(GameSession s,uint map) =>
            s.KilledByMap.TryGetValue(map,out var dead) &&
            Packets.ClearedEnemyCount(map,dead)==Cells[map].Monsters.Length;

        internal CharRow? Advance(CharStore store,GameSession s,SirocoQuestChain.Room target,DateTimeOffset now)
        {
            if(!Active(s) || s.SettlementStarted || Path.Count>=8 || !Cleared(s,s.MapId) ||
               !Layout.Rooms.Contains(target) || !Link(s.MapId,target.Id) || Path.Contains(target.Id)) return null;
            var cell=Cells[target.Id];
            var saved=cell.Paid ? store.ChargeHopeArea(s.Selected!,Token,Layout.Maze,cell.Area,now) : s.Selected;
            if(saved==null)return null;
            Path.Add(target.Id);
            return saved;
        }

        internal bool Won(GameSession s)
        {
            if(!Active(s) || !Ends.Contains(s.MapId) || Path.Count!=8 || Path[0]!=550040 ||
                !Path.All(m=>Cells.ContainsKey(m)&&Cleared(s,m)))return false;
            int mask=0;
            for(int n=1;n<Path.Count;n++)
            {
                if(!Link(Path[n-1],Path[n]))return false;
                var room=Cells[Path[n]];
                if(room.Paid)mask|=1<<room.Area;
            }
            return CharStore.HopeAreasPaid(s.Selected!,mask);
        }
    }

    // [hidden boss appear rate] 26 100. There are four hidden layouts;
    // the table supplies no separate weights for their locations.
    internal static Run Plan(CharRow row,Random random)=>
        new(row.Id,(byte)(random.Next(100)<26 ? random.Next(1,5) : 0));
}

public static partial class Packets
{
    private static void LoadHopeRooms(Dictionary<uint,ExtendedRoom> rooms)
    {
        foreach(var room in OperationHope.Cells.Values)
        {
            // Retain every original placement index so the map can resolve
            // its own successive [monster create trigger] waves.
            var actors=room.Monsters.Select((code,j)=>new long[]{402+j,Math.Abs(code),95,code<0?3:0,0,255}).ToArray();
            rooms.Add(room.Map,new ExtendedRoom(room.Map,room.X,room.Y,actors,
                Enumerable.Range(402,actors.Length).ToArray(),
                Indexes:Enumerable.Range(0,actors.Length).ToDictionary(j=>402+j,j=>(uint)j)));
        }
    }
}

public sealed partial class GameServer
{
    private async Task RefreshHopeAsync(Stream stream,GameSession s)
    {
        if(s.Selected is not {} row)return;
        await SendAsync(stream,s,0,537,CharStore.HopeEntryCounts(row,DateTimeOffset.UtcNow),"hope-count537");
        await SendAsync(stream,s,0,707,Array.Empty<byte>(),"hope-weekly707");
        foreach(var member in OtherAdventureMembers(s))
            await SendToSessionAsync(member,0,707,Array.Empty<byte>(),"hope-member707");
    }

    private async Task<bool> HandleHopeActionAsync(Stream stream,GameSession s,byte[] body)
    {
        if(body.Length!=19 || s.Selected is not {} row)return false;
        ushort slot=BitConverter.ToUInt16(body,0);
        var item=CharStore.GetInventory(row).FirstOrDefault(v=>v.Slot==slot);
        if(item.ItemId!=10307551)return false;
        uint action=BitConverter.ToUInt32(body,7);
        bool ok=CurrentPlayer(s) && s.Phase=="Town" && s.SpecialRunKind==0 && s.SpecialRunPartyId==0 &&
            item.Count==1 && body[2]==0 && BitConverter.ToUInt32(body,3)==0 &&
            BitConverter.ToUInt32(body,11)==0 && BitConverter.ToUInt32(body,15)==0;
        var saved=ok?_store.RestoreHope(row,slot,item.ItemId,DateTimeOffset.UtcNow):null;
        if(saved==null)
        {
            await SendTicket507FailAsync(stream,s,slot,action);
            return true;
        }
        ApplyTicketRow(s,saved);
        var ack=new byte[8];ack[0]=1;
        BitConverter.GetBytes(slot).CopyTo(ack,1);
        BitConverter.GetBytes(action).CopyTo(ack,4);
        await SendAsync(stream,s,1,507,ack,"hope-ticket507");
        await SendAsync(stream,s,0,14,Packets.UpdateItem14(slot,uint.MaxValue,0),"hope-ticket14");
        await RefreshHopeAsync(stream,s);
        return true;
    }
}
