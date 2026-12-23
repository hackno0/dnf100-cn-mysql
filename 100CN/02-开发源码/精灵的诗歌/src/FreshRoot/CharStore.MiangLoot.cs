#nullable enable
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json.Nodes;

namespace FreshRoot;

public sealed partial class MiangRunState
{
    internal List<int> RollMiangLoot(int room,ushort actor,Random random)
    {
        if(!MonsterRoles.TryGetValue(room,out var roles) || !roles.TryGetValue(actor,out var role))return new();
        if(role=="treasure" || Compass.Special)
        {
            if(role is not ("treasure" or "boss"))return new();
            uint code=RoomMonsters[room].First(m=>m.Actor==actor).Code;
            return MiangIndependent.Roll(code,random);
        }
        var items=MiangCatalog.Current.RollDropItems(Compass.Floor,role,Compass.Party,Options,random);
        if(Compass.Damaged)items.RemoveAll(id=>JadeInventory.IsCompass(id));
        return items;
    }
}

public sealed partial class CharStore
{
    // Replace the receipt set on admission. A different room in this run may
    // reuse the same map and actor identifiers, but never the same ground key.
    internal (CharRow? Row,int Slot) PickMiangDrop(GameSession s,DungeonGroundDrop drop)
    {
        if(s.MiangRun is not {} run || !run.Active(s) || s.Selected is not {} row ||
            drop.Map!=s.MapId || !run.DropRoom.TryGetValue(drop.Key,out int room) || room!=s.Room ||
            !s.GroundDrops.TryGetValue(drop.Key,out var registered) || registered!=drop ||
            drop.Picked || drop.Count!=1 || drop.Raw is not {Length:153} raw ||
            BitConverter.ToUInt32(raw,2)!=drop.Item)return (null,-1);
        bool jade=JadeInventory.IsJade(drop.Item);
        if(!jade && (!JadeInventory.IsCompass(drop.Item) || run.Compass.Special || run.Compass.Damaged ||
                     BitConverter.ToUInt32(raw,6)!=1))return (null,-1);
        var root=JsonNode.Parse(row.StateJson)!.AsObject();
        if((root["miang_picked"]??=new JsonObject()) is not JsonObject receipts)return (null,-1);
        string key=drop.Key.ToString(System.Globalization.CultureInfo.InvariantCulture);
        if(receipts[key] is JsonObject receipt)
            return receipt["item"]?.GetValue<long>()==drop.Item && receipt["slot"]?.GetValue<int>() is int old
                ? (row,old) : (null,-1);
        var bag=jade?JadeInventory.Read(row):JadeInventory.ReadCompasses(row);
        if(bag.Select(p=>p.Slot).Distinct().Count()!=bag.Count)return (null,-1);
        int slot=jade?JadeInventory.FreeSlot(bag):JadeInventory.FreeCompassSlot(bag);
        if(slot<0)return (null,-1);
        receipts[key]=new JsonObject{["item"]=drop.Item,["slot"]=slot};
        string next=jade?JadeInventory.Add(root.ToJsonString(),slot,drop.Item,raw)
                         :JadeInventory.AddCompass(root.ToJsonString(),slot,drop.Item,raw);
        var updated=CommitCharacterState(row,next);
        return (updated,updated==null?-1:slot);
    }
}
