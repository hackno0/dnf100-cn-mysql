#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading.Tasks;

namespace FreshRoot;

internal static class DirectBeads
{
    // World Tree's Whisper. The original 65 scripts restrict use to the
    // two trade variants of the same title, not every item in slot 17.
    private static uint ForestCard(long id)=>id switch
    {
        >=490710745 and <=490710807 => (uint)(490706080+id-490710745),
        490710840 or 490710841 => (uint)id+2,
        _ => 0
    };
    internal static bool TargetAllowed(long id,long gear) =>
        id is >=490015891 and <=490015894
            ? gear is >0 and <=uint.MaxValue && LevelShops.PalaceProduct(100000304,(uint)gear) is { Gear:true }
            : ForestCard(id)==0 || gear is 400330435 or 400330436;

    // CN100 Lindsay / Dorothy boxes 490023400..405. Each bead's STK names
    // its card. All twelve have a 10 second cooldown and no rarity floor.
    private static uint PalaceCard(long bead) => bead switch
    {
        490023375 => 490023374, 490023379 => 490023376, 490023380 => 490023377,
        490023381 => 490023378, 490023383 => 490023382, 490023385 => 490023384,
        490023387 => 490023386, 490023389 => 490023388, 490023391 => 490023390,
        490023393 => 490023392, 490023397 => 490023396, 490023399 => 490023398,
        _ => 0
    };

    internal static bool Active(long id) => id is >=490015891 and <=490015894 ||
        PalaceCard(id)!=0 || JourneySupplies.Beads.ContainsKey(id) ||
        ForestCard(id)!=0 || NeoDimensionCN.Beads.ContainsKey(id) || ModCatalog.Data.Beads.ContainsKey(id);

    internal static CN100.Mods.ModRules.Bead? Find(long id)
    {
        // These four older beads share the 37 [bead limited usable item]
        // weapons on Dorothy's weapon tab. They specify no cooldown.
        if (id is >=490015891 and <=490015894)
            return new(id switch {490015891=>3600u,490015892=>3722u,490015893=>3604u,_=>3774u},1<<11,0,0);
        uint palace=PalaceCard(id);
        // 490023374 is weapon-only and has no enchanter recipe.
        if (palace==490023374) return new(palace,1<<11,0,10000);
        if (palace!=0 && EnchantCards.Items.TryGetValue(palace,out var fromShop))
            return new(palace,fromShop.Slots,0,10000);
        uint card=ForestCard(id);
        if (card!=0) return new(card,1<<17,0,0);
        if (NeoDimensionCN.Beads.TryGetValue(id,out uint key) &&
            EnchantCards.Items.TryGetValue(key,out var spec) && spec.Slots!=0)
            return new(key,spec.Slots,0,0);
        if(JourneySupplies.Beads.TryGetValue(id,out var native))
            return new(native.Card,native.Parts,0,10000);
        return ModCatalog.Data.Beads.TryGetValue(id,out var added) && added.Card!=0 &&
            added.Parts!=0 && added.CoolTime is >=0 and <=86400000 &&
            added.MinRarity is >=0 and <=7 && ModCatalog.ShowCard(added.Card) ? added : null;
    }
}

public sealed partial class CharStore
{
    // Use the same slot mapping, craft metadata and receipt as other
    // equipment actions. A direct bead has no enchanter profession costs.
    internal CharRow? ApplyJourneyBead(CharRow row,ushort source,long item,byte list,ushort target)
    {
        if (row.Level<1 || list is not (0 or 3) ||
            DirectBeads.Find(item) is not {} bead) return null;
        var root=JsonNode.Parse(row.StateJson)!.AsObject();
        var bag=GetInventory(row);
        if (!CraftBagRow(row,root,bag,source,item)) return null;
        int key=target;
        int part;
        long equipment;
        if (list==3)
        {
            part=InternalSlotForActorSlot(target);
            if (part is <11 or >23 || ActorSlotForEquipSlot(part)!=target) return null;
            key=65536+part;
            var worn=GetEquipment(row).Where(x=>x.EquipSlot==part).ToArray();
            if (worn.Length!=1 || LockedForCraft(root,key)) return null;
            equipment=worn[0].ItemId;
            if (EquipmentMetadata.WornSlot(equipment)!=part) return null;
        }
        else
        {
            if (target==source || target<9 || target>40+GetExpansionExtraSlots(row)) return null;
            var gear=bag.FirstOrDefault(x=>x.Slot==target);
            if (gear.Count!=1 || !CraftBagRow(row,root,bag,target,gear.ItemId)) return null;
            equipment=gear.ItemId;
            part=EquipmentMetadata.WornSlot(equipment);
        }
        if (!DirectBeads.TargetAllowed(item,equipment) || part is <11 or >23 || (bead.Parts & (1<<part))==0 ||
            (bead.MinRarity>0 && EquipmentMetadata.Rarity(equipment)<bead.MinRarity)) return null;
        var prev=GetCraftState(row).GetValueOrDefault(key)??new CraftState(equipment);
        if (!WeaponCraftCN.AllowEnchant(equipment) || prev.Item!=equipment || prev.GrowthUntil!=0 || prev.Type>=128 ||
            prev.EnchantCard==bead.Card || !ConsumeCraft(bag,source,item,1)) return null;
        if (!bag.Any(x=>x.Slot==source) && !ClearBagPosition(root,row,source,false)) return null;
        if ((root["equipment_craft"]??=new JsonObject()) is not JsonObject records) return null;
        if (records[key.ToString()] is JsonObject old)
        {
            old[nameof(CraftState.EnchantCard)]=bead.Card;
            old[nameof(CraftState.EnchantStage)]=0;
        }
        else records[key.ToString()]=JsonSerializer.SerializeToNode(prev with {EnchantCard=bead.Card,EnchantStage=0});
        string? state=WriteReceivedItems(row,root.ToJsonString(),bag);
        if (state==null) return null;
        var next=row with {StateJson=state};
        var planned=GetCraftState(next).GetValueOrDefault(key);
        if (planned==null || planned.Item!=equipment || planned.EnchantCard!=bead.Card || planned.EnchantStage!=0)
            return null;
        return CommitCharacterState(row,state);
    }
}

public sealed partial class GameServer
{
    private async Task<bool> TryJourneyBeadAsync(Stream stream,GameSession s,byte[] body)
    {
        if (body.Length!=10 || body[0]!=0 || s.Selected is not {} row) return false;
        ushort source=BitConverter.ToUInt16(body,1),target=BitConverter.ToUInt16(body,4);
        long item=CharStore.GetInventory(row).FirstOrDefault(x=>x.Slot==source).ItemId;
        if (DirectBeads.Find(item) is not {} bead) return false;
        int timer=checked(-(int)item);
        long tick=Environment.TickCount64;
        if (!CurrentPlayer(s) || s.Phase!="Town" ||
            BitConverter.ToUInt32(body,6)!=0 || !SupplySlotAvailable(s,source) ||
            (s.PotionReadyAt.TryGetValue(timer,out long ready) && ready>tick) ||
            _store.ApplyJourneyBead(row,source,item,body[3],target) is not {} saved)
        {
            await SendAsync(stream,s,1,272,Packets.Fail(20),"journey-bead-denied272");
            return true;
        }
        s.PotionReadyAt[timer]=tick+bead.CoolTime;
        ApplyTicketRow(s,saved);
        await SendCraftChangesAsync(stream,s,row);
        if (body[3]==3)
        {
            int part=CharStore.InternalSlotForActorSlot(target);
            var equip=CharStore.GetEquipment(saved).Single(x=>x.EquipSlot==part);
            await SendAsync(stream,s,0,14,Packets.WornUpdate14(target,part,equip.ItemId,
                CharStore.GetUnsealed(saved),CharStore.GetDurability(saved)),"journey-bead-worn14");
        }
        await SendAsync(stream,s,1,272,new byte[]{1,body[3],body[4],body[5]},"journey-bead272");
        if (body[3]==3) await SendAsync(stream,s,0,2,TownUserInfo549For(s),"journey-bead-worn2");
        return true;
    }
}
