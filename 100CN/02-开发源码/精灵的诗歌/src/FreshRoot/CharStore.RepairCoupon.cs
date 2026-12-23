#nullable enable
using System;
using System.IO;
using System.Linq;
using System.Text.Json.Nodes;
using System.Threading.Tasks;

namespace FreshRoot;

public sealed partial class CharStore
{
    internal static bool RepairTool(long item) => item is 10162253 or 10093456;

    // C23 tool path. Resolve both slots from the same immutable character.
    // 10093456 requires [action usable dungeon] 4000, not just a dungeon phase.
    internal CharRow? RepairWithTool(CharRow row,byte list,ushort slot,ushort tool,
        string phase,uint dungeon)
    {
        if (phase is not ("Town" or "Dungeon") || list is not (0 or 3) ||
            slot==ushort.MaxValue || tool==ushort.MaxValue || list==0 && slot==tool) return null;
        var bag=GetInventory(row);
        int at=bag.FindIndex(p=>p.Slot==tool);
        if (at<0 || bag.Count(p=>p.Slot==tool)!=1 || LockedInBag(row,tool)) return null;
        var voucher=bag[at];
        if (!RepairTool(voucher.ItemId) || voucher.Count<1 || !AllowedBagPosition(row,voucher.ItemId,tool) ||
            voucher.ItemId==10093456 && (phase!="Dungeon" || dungeon!=4000)) return null;

        int key;
        long item;
        if (list==3)
        {
            int worn=InternalSlotForActorSlot(slot);
            if ((worn is <11 or >23 && worn!=OffHandSlot) || ActorSlotForEquipSlot(worn)!=slot) return null;
            var gear=GetEquipment(row).Where(p=>p.EquipSlot==worn).ToArray();
            if (gear.Length!=1) return null;
            item=gear[0].ItemId;
            key=65536+worn;
        }
        else
        {
            var gear=bag.Where(p=>p.Slot==slot).ToArray();
            if (gear.Length!=1 || gear[0].Count!=1 || slot<3 || !AllowedBagPosition(row,gear[0].ItemId,slot)) return null;
            item=gear[0].ItemId;
            key=slot;
        }
        if (item is <=0 or >int.MaxValue || !IsKnownEquipment(item) || LockedInBag(row,key)) return null;
        int maximum=RepairCatalog.MaxDurability((int)item);
        if (maximum<=0 || !GetDurability(row).TryGetValue(key,out int previous) || previous>=maximum) return null;

        if (voucher.Count==1) bag.RemoveAt(at);
        else bag[at]=(tool,voucher.ItemId,voucher.Count-1);
        var root=JsonNode.Parse(WithInventory(row.StateJson,bag))!.AsObject();
        if (root["durability"] is not JsonObject durability) return null;
        durability[key.ToString()]=maximum;
        var updated=row with {StateJson=root.ToJsonString()};
        if (GetDurabilityFor(updated,(int)item,key)!=maximum || GetGold(updated)!=GetGold(row) ||
            !GetInventory(updated).OrderBy(p=>p.Slot).SequenceEqual(bag.OrderBy(p=>p.Slot))) return null;
        return CommitCharacterState(row,updated.StateJson);
    }
}

public sealed partial class GameServer
{
    private async Task RepairWithToolAsync(Stream stream,GameSession s,byte list,ushort slot,ushort tool)
    {
        var saved=_store.RepairWithTool(s.Selected!,list,slot,tool,s.Phase,s.DungeonId);
        if (saved==null)
        {
            await DenyRepairAsync(stream,s,"修理券未消耗。请检查装备耐久度、锁定状态和修理券的使用地点。");
            return;
        }
        ApplyTicketRow(s,saved);
        var bag=CharStore.GetInventory(saved);
        var left=bag.SingleOrDefault(p=>p.Slot==tool);
        var seals=CharStore.GetUnsealed(saved);
        var durability=CharStore.GetDurability(saved);
        await SendAsync(stream,s,1,23,Packets.RepairSuccess((uint)CharStore.GetGold(saved),list,slot),"repair-tool23");
        if (list==3)
        {
            int worn=CharStore.InternalSlotForActorSlot(slot);
            var item=CharStore.GetEquipment(saved).Single(p=>p.EquipSlot==worn);
            await SendAsync(stream,s,0,14,Packets.WornUpdate14(slot,worn,item.ItemId,seals,durability),"repair-tool-worn14");
        }
        else
        {
            var item=bag.Single(p=>p.Slot==slot);
            await SendAsync(stream,s,0,14,Packets.UpdateItem14(slot,item.ItemId,1,seals,durability),"repair-tool-bag14");
        }
        await SendAsync(stream,s,0,14,Packets.UpdateItem14(tool,left.Count>0?left.ItemId:uint.MaxValue,
            left.Count,seals,durability),"repair-tool-left14");
    }
}
