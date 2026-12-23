#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text.Json.Nodes;
using System.Threading.Tasks;

namespace FreshRoot;

public sealed partial class CharStore
{
    internal CraftOutcome? ForgeWeapon(CharRow row,byte list,int slot,uint weapon,
        int source,long material,bool portable)
    {
        if (list is not (0 or 3) || source<3 ||
            (portable ? !WeaponCraftCN.Furnace(material) : material!=WeaponCraftCN.Energy))
            return null;
        var root=JsonNode.Parse(row.StateJson)!.AsObject();
        var bag=GetInventory(row);
        if (!CraftBagRow(row,root,bag,source,material)) return null;
        int key=slot;
        if (list==3)
        {
            if (InternalSlotForActorSlot(slot)!=11 || ActorSlotForEquipSlot(11)!=slot)
                return null;
            key=65536+11;
            var worn=GetEquipment(row).Where(x=>x.EquipSlot==11).ToArray();
            if (worn.Length!=1 || worn[0].ItemId!=weapon || LockedForCraft(root,key)) return null;
        }
        else if (slot==source || !CraftBagRow(row,root,bag,slot,weapon) ||
            !bag.Any(x=>x.Slot==slot && x.Count==1)) return null;

        var old=GetCraftState(row).GetValueOrDefault(key) ?? new CraftState(weapon);
        if (old.Item!=weapon || old.GrowthUntil!=0 || old.Type is <0 or >4) return null;
        int cost=WeaponCraftCN.Cost(row,weapon,old.Forge,portable);
        if (cost<=0 || !ConsumeCraft(bag,source,material,cost)) return null;
        // No upgrade loss on a failed forge. The energy or furnace is still spent.
        bool ok=RandomNumberGenerator.GetInt32(10000)<WeaponCraftCN.Success[old.Forge];
        var next=ok ? old with {Forge=(byte)(old.Forge+1)} : old;
        var saved=SaveUpgrade(row,root,bag,key,next);
        return saved==null ? null : new(saved,source,bag.FirstOrDefault(i=>i.Slot==source).Count,
            slot,next,old.Forge,ok ? (byte)0 : (byte)1);
    }
}

public sealed partial class GameServer
{
    private bool PortableForgeReady(GameSession s,long item,int slot) =>
        WeaponCraftCN.Furnace(item) && CurrentPlayer(s) && s.Selected is {} row &&
        s.Phase=="Town" && s.SpecialRunKind==0 && s.SpecialRunPartyId==0 &&
        !IsAnyRaidChannel(s) && SupplyAvailable(s,item) &&
        CharStore.AllowedBagPosition(row,item,slot) && !CharStore.LockedInBag(row,slot);

    // town/shonan/shonan_workshop.map and _storm: Jun, NPC 124, 1233/198.
    private static bool AtJunForge(GameSession s,CharRow row) =>
        s.Town==11 && s.Area==1 && row.Level>=75 &&
        QuestCatalog.EffectiveCompleted(row).Contains(3616u) &&
        Math.Abs((long)s.X-1233)<=180 && Math.Abs((long)s.Y-198)<=100;

    private async Task HandleForgeWeaponAsync(Stream stream,GameSession s,byte[] body)
    {
        // list, position, weapon, material position, display-name length and
        // display name, mode. The name is not used to identify the equipment.
        if (!CurrentPlayer(s) || s.Selected is not {} row || s.Phase!="Town" ||
            body.Length<14 || body.Length>142 || BitConverter.ToUInt32(body,9)!=body.Length-14 ||
            body[^1]>1)
        {
            await SendAsync(stream,s,1,430,Packets.Fail(20),"forge-request430");
            return;
        }

        byte list=body[0];
        ushort slot=BitConverter.ToUInt16(body,1),source=BitConverter.ToUInt16(body,7);
        uint item=BitConverter.ToUInt32(body,3);
        long material=CharStore.GetInventory(row).FirstOrDefault(x=>x.Slot==source).ItemId;
        bool portable=body[^1]==1;
        if (!(portable ? PortableForgeReady(s,material,source) :
                material==WeaponCraftCN.Energy && AtJunForge(s,row)) ||
            _store.ForgeWeapon(row,list,slot,item,source,material,portable) is not {} result)
        {
            await SendAsync(stream,s,1,430,Packets.Fail(20),"forge-unavailable430");
            return;
        }
        ApplyTicketRow(s,result.Row);
        var ack=new List<byte>{1};
        Wire.PutU16(ack,source);
        Wire.PutU32(ack,(uint)result.Remaining);
        ack.Add(result.Previous);
        ack.Add(result.Result);
        ack.Add(result.State.Forge);
        ack.Add(list);
        Wire.PutU16(ack,slot);
        await SendAsync(stream,s,1,430,ack.ToArray(),"weapon-forge430");
        await SendCraftChangesAsync(stream,s,row);
        if (list==3)
        {
            await SendAsync(stream,s,0,14,Packets.WornUpdate14(slot,11,item,
                CharStore.GetUnsealed(result.Row),CharStore.GetDurability(result.Row)),"forge-worn14");
            await SendAsync(stream,s,0,2,TownUserInfo549For(s),"forge-town2");
        }
    }
}
