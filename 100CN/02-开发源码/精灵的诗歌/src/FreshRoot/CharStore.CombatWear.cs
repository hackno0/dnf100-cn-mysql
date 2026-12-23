#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using System.Text.Json.Nodes;
using System.Threading.Tasks;

namespace FreshRoot;

public sealed partial class CharStore
{
    // 单机估算。每间有效战斗房的首次确认击杀独立抽一次武器、一次防具。
    // 上限、可修部位和费用仍取本版修理表。跳过空位，损坏不会转嫁到另一件。
    private const int WeaponRooms = 12;
    private const int ArmorRooms = 18;

    internal CharRow? CombatWear(CharRow row, out List<(int Part,uint Item,int Value)> changes)
    {
        changes=new(2);
        bool weapon=Random.Shared.Next(WeaponRooms)==0;
        int armor=Random.Shared.Next(ArmorRooms)==0 ? Random.Shared.Next(12,17) : -1;
        if(!weapon && armor<0) return null;
        var entries=GetDurability(row);
        foreach(var e in GetEquipment(row))
        {
            if(e.ItemId is 0 or >int.MaxValue)continue;
            int part=e.EquipSlot;
            if(part is 11 or OffHandSlot ? !weapon : part!=armor || armor<0)continue;
            int max=RepairCatalog.MaxDurability((int)e.ItemId);
            if(max<=0)continue;
            int key=65536+part;
            int current=entries.TryGetValue(key,out int actual) ? Math.Min(max,actual) : max;
            if(current>0)changes.Add((part,e.ItemId,current-1));
        }
        if(changes.Count==0)return null;
        var root=JsonNode.Parse(row.StateJson)!.AsObject();
        if((root["durability"]??=new JsonObject()) is not JsonObject values)return null;
        foreach(var e in changes)values[(65536+e.Part).ToString()]=e.Value;
        return CommitCharacterState(row,root.ToJsonString());
    }
}

public sealed partial class GameServer
{
    private async Task CombatWearAsync(Stream stream, GameSession s)
    {
        if(!CurrentPlayer(s) || s.Phase!="Dungeon" || s.DungeonId is 0 or 7115 ||
            s.MapId==0 || s.PlayerDead || s.SettlementStarted || s.SettlementPublished ||
            s.AccelerationRun!=null || s.Selected is not {} row) return;
        var updated=_store.CombatWear(row,out var changes);
        if(updated==null)return;
        ApplyTicketRow(s,updated);
        var unsealed=CharStore.GetUnsealed(updated);
        var durability=CharStore.GetDurability(updated);
        bool broken=false;
        foreach(var change in changes)
        {
            broken|=change.Value==0;
            await SendAsync(stream,s,0,14,Packets.WornUpdate14(CharStore.ActorSlotForEquipSlot(change.Part),
                change.Part,change.Item,unsealed,durability),"combat-wear14");
        }
        // 自动修理沿用现有服务有效期和日限，不自动扣金币或用券。
        if(broken)await RepairOnBreakAsync(stream,s,false);
    }
}
