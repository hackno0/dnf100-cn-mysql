#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json.Nodes;
using System.Threading.Tasks;

namespace FreshRoot;

internal static partial class ElfForest
{
    internal const uint Spice=490025760, SpiceObject=500000798, SpiceMonster=500000256;
    // 30secdungeon.evt → dgn [special passive object item] → map [special passive object] [item]。
    // 物品表索引不是房间号。20 关两处分别使用 0、1 号条目。
    internal static int SpiceIndex(uint dungeon,uint map) => (dungeon,map) switch
    {
        (500000012,500000263) or (500000013,500000284) or (500000014,500000308)
            or (500000018,500000416) or (500000021,500000544) => 0,
        (500000021,500000519) => 1,
        _ => -1
    };
}

public sealed partial class CharStore
{
    // Only age spice with a known issue date. Never stamp pre-existing unmarked supplies.
    private const string SpiceDay="elfForestSpiceDay";
    internal CharRow? AgeForestSpice(CharRow row,int day)
    {
        if (!row.StateJson.Contains(SpiceDay,StringComparison.Ordinal)) return row;
        var root=JsonNode.Parse(row.StateJson)!.AsObject();
        if (root[SpiceDay] is not JsonValue stamp || !stamp.TryGetValue<int>(out int then) || then>day) return null;
        if (then==day) return row;
        var old=GetInventory(row).Where(i=>i.ItemId==ElfForest.Spice)
            .Select(i=>(0u,i.Slot,i.ItemId,i.Count)).ToArray();
        if (old.Length==0)
        {
            root.Remove(SpiceDay);
            return CommitCharacterState(row,root.ToJsonString());
        }
        var clean=PrepareBagRemoval(row,old,out var after);
        if (clean==null) return null;
        clean.Remove(SpiceDay);
        return CommitCharacterState(row,WithInventory(clean.ToJsonString(),after));
    }

    internal CharRow? TakeForestSpice(CharRow row,int day)
    {
        var inv=GetInventory(row);
        var root=JsonNode.Parse(row.StateJson)!.AsObject();
        if (inv.Any(i=>i.ItemId==ElfForest.Spice) && root[SpiceDay]?.GetValue<int>()!=day) return null;
        if (!PlaceInBag(row,inv,ElfForest.Spice,1,out var received,quickFirst:true) ||
            !received.IsNew || received.Count!=1) return null;
        root[SpiceDay]=day;
        var state=WriteReceivedItems(row,root.ToJsonString(),inv);
        return state==null ? null : CommitCharacterState(row,state);
    }

    internal CharRow? ThrowForestSpice(CharRow row,int day,ushort slot)
    {
        if (!AllowedBagPosition(row,ElfForest.Spice,slot)) return null;
        var root=PrepareBagRemoval(row,[(0u,slot,ElfForest.Spice,1L)],out var after);
        if (root==null || root[SpiceDay]?.GetValue<int>()!=day) return null;
        if (!after.Any(i=>i.ItemId==ElfForest.Spice)) root.Remove(SpiceDay);
        return CommitCharacterState(row,WithInventory(root.ToJsonString(),after));
    }
}

public sealed partial class GameServer
{
    private async Task<bool> RefreshForestSpiceAsync(Stream stream,GameSession s,int day)
    {
        if (!CurrentPlayer(s) || s.Selected is not {} row || _store.PostgresUp) return false;
        if (s.ForestSpiceChecked is {} previous && previous==(row.AccountId,row.Id,day)) return true;
        var next=_store.AgeForestSpice(row,day);
        if (next==null) return false;
        if (next!=row)
        {
            ApplyTicketRow(s,next);
            await SendQuestInventoryChangesAsync(stream,s,row,next);
        }
        s.ForestSpiceChecked=(row.AccountId,row.Id,day);
        return true;
    }

    // 仅在客户端确实沿用物件破坏 C39 时采用本分支。物件不计击杀，也不把编号截为怪物号。
    private async Task CollectForestSpiceAsync(Stream stream,GameSession s,ElfForest.Run run,byte[] body)
    {
        int index=ElfForest.SpiceIndex(s.DungeonId,s.MapId);
        int day=FestivalDay(DateTimeOffset.UtcNow);
        if (index<0 || !QuestObjects.IsObjectReport(body) || !ForestActive(s,run) ||
            run.Taken.Contains(index) || !await RefreshForestSpiceAsync(stream,s,day) ||
            s.Selected is not {} before || s.ForestRun!=run || !ForestActive(s,run)) return;
        var next=_store.TakeForestSpice(before,day);
        if (next==null)
        {
            await ActivityFeedbackAsync(stream,s,"精灵之森 · 精灵香料未放入，请检查快捷栏、消耗栏空位和已有香料。");
            return;
        }
        run.Taken.Add(index);
        ApplyTicketRow(s,next);
        await SendQuestInventoryChangesAsync(stream,s,before,next);
        await ActivityFeedbackAsync(stream,s,"精灵之森 · 获得精灵香料 ×1，请在快捷栏或消耗栏查看，遇到对应怪物时使用。");
    }

    private async Task UseForestSpiceAsync(Stream stream,GameSession s,ushort slot,uint instance)
    {
        int day=FestivalDay(DateTimeOffset.UtcNow);
        if (s.ForestRun is {} run && ForestActive(s,run) &&
            run.Stage.Rooms[s.Room].Monster==ElfForest.SpiceMonster &&
            !s.RoomKills.Contains(ElfForest.Actor(s.Room)) &&
            !(s.KilledByMap.TryGetValue(s.MapId,out var dead) && dead.Contains(ElfForest.Actor(s.Room))) &&
            run.Clock.ElapsedMilliseconds>=run.NextThrow &&
            await RefreshForestSpiceAsync(stream,s,day) && s.Selected is {} row &&
            s.ForestRun==run && ForestActive(s,run) &&
            _store.ThrowForestSpice(row,day,slot) is {} used)
        {
            run.NextThrow=run.Clock.ElapsedMilliseconds+1500;
            run.ThrownAt=s.MapId;
            ApplyTicketRow(s,used);
            var result=new List<byte>{1};
            Wire.PutU16(result,slot);
            result.Add(0);
            Wire.PutU32(result,instance);
            Wire.PutU32(result,ElfForest.Spice);
            await SendAsync(stream,s,1,44,result.ToArray(),"forest-spice-use44");
            await SendQuestInventoryChangesAsync(stream,s,row,used);
            return;
        }
        await SendAsync(stream,s,1,44,Packets.Fail(20),"forest-spice-reject44");
        if (CurrentPlayer(s))await ActivityFeedbackAsync(stream,s,
            "精灵香料只能在限时内对相应房间的怪物使用。请检查道具锁和冷却，未扣香料。");
    }
}
