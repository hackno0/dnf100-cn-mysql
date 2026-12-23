#nullable enable
using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;

namespace FreshRoot;

internal static class FestivalSupplies
{
    internal const long SanctuaryRoar=490026420;
    internal const long Bamboo=490026252, Remy=490026352;
    internal const long SilverKaleido=490025786, Socket=490026251;
    internal static bool AirshipSupply(long item) => item is 490022039 or 490022061 or >=490022553 and <=490022556;

    // Only materials with a fixed event deletion date are bound here.
    // A seven-day watcher pass (490026291) has its own per-copy timer.
    internal static ushort EventOf(long item) => item switch
    {
        _ when SummerFruit.Goods(item) => OnlineWelfare03.Id,
        _ when NeoDimensionCN.Supply(item) => NeoDimensionCN.Event,
        490009180 or 490009181 or 490009182 or 490009183 or >=490009185 and <=490009190 => 2365,
        490020766 or 490020767 or >=490020769 and <=490020773 or 490020776 => 601,
        _ when AirshipSupply(item) => 2557,
        >=490022046 and <=490022053 or >=490022057 and <=490022060 => 2557,
        490022563 => 2557,
        // 497 is an unlimited, already earned storybook. Reading it
        // cannot create a chapter or a new reward.
        >=490023498 and <=490023517 => DestinyCN.Event,
        >=490710295 and <=490710306 or 490710356 => 2520,
        _ when DanjinClassic.Timed(item) => DanjinClassic.Event,
        _ when JourneySupplies.Journey(item) => 389,
        _ when JourneySupplies.Shop(item) => 615,
        490025757 => 4181,
        >=490025666 and <=490025668 or MythConversion.TreeTicket or 490025673 or 490025676 or 490025677 or
            EquipmentAdjustments.TreeMyth or EquipmentAdjustments.TreeGold => 4182,
        >=490022652 and <=490022662 or 490022559 => 2208,
        >=490025771 and <=490025793 => 2370,
        490025854 => BladeSongCatalog.ActivityId,
        490026233 or >=490026240 and <=490026250 or Socket or Bamboo or 490026253 => 2637,
        >=490026292 and <=490026302 => 143,
        Remy or SanctuaryRoar => Sanctuary.Event,
        _ => 0
    };

    // These items need a target and a dedicated action. Never let the
    // generic "use a consumable" path spend one on the selection window.
    internal static bool QuickPotion(long item) => item is SanctuaryRoar or 490026178 or 490026179 or 490025082 or 490025083;
    internal static bool RequiresAction(long item) =>
        AirshipSupply(item) ||
        WeaponCraftCN.Furnace(item) || QuickPotion(item) || DirectBeads.Active(item) || DanjinClassic.Targeted(item) ||
        item is >=490025094 and <=490025101 || NeoDimensionCN.Gift(item) || NeoDimensionCN.Jar(item) ||
        item is 490023497 or 490023505 or 490023508 or 490023509 or >=490023511 and <=490023513 or 490023515 or ForestFestival.Background ||
        item is 490026070 or 490026071 or 490026086 or 490026186 or 490026190 or
            490026227 or 490026228 or 490026229 ||
        item is 490009180 or 490009189 or 490020766 or 490020767 or 490020769 or 490020771 or
        490026167 or 490026168 or 490026285 or 490020772 or 490020776 or >=490022046 and <=490022051 or >=490022058 and <=490022060 or
         490022661 or 490025772 or 490025854 or 490025775 or 490025776 or 490025777 or SilverKaleido
        or 490026233 or 490026250 or Socket or 490026294 or 490026295 or >=490026297 and <=490026301;
}

public sealed partial class GameServer
{
    private bool SupplyAvailable(GameSession s,long item)
    {
        ushort id=FestivalSupplies.EventOf(item);
        if (id==0) return true;
        if (!CurrentPlayer(s) || s.Selected is not { Level: >=1 }) return false;
        if (item==490023516)
            return s.Phase=="Town" && Activities.Enabled(DestinyCN.Event);
        if (id==OnlineWelfare03.Id)
            return OnlineWelfare03.Period(Activities.Read(),DateTimeOffset.UtcNow,out _,out _) &&
                SummerFruit.Allows(s,item);
        bool active=id is 143 or 2637 or 2646 ? TryMayPeriod(id,DateTimeOffset.UtcNow,out _,out _) :
            VisibleTogether(id);
        if (!active) return false;
        if (item is FestivalSupplies.Remy or FestivalSupplies.Bamboo or 490025103)
            return s.Phase is "Town" or "Dungeon" && !s.PlayerDead;
        if (FestivalSupplies.QuickPotion(item))
            return s.Phase=="Dungeon" && !s.PlayerDead && !s.SettlementStarted && s.DungeonId!=0;
        if (s.Phase!="Town") return false;
        if (FestivalSupplies.AirshipSupply(item)) return s.SpecialRunKind==0 && s.SpecialRunPartyId==0 && !IsAnyRaidChannel(s);
        if (WeaponCraftCN.Furnace(item) || item is >=490710295 and <=490710306 or >=490025094 and <=490025101 ||
            item is EquipmentAdjustments.TreeMyth or >=490025666 and <=490025668 or MythConversion.TreeTicket or 490025673 or 490025676 ||
            item is 490023505 or 490023507 or 490023508 or 490023509 or >=490023511 and <=490023513 or 490023517 ||
            DanjinClassic.NoAssault(item) || JourneySupplies.NoAssault(item) || item is 490020766 or 490020767 or 490020769 or 490020771 or 490020776
            or >=490022046 and <=490022053 or >=490022057 and <=490022060
            or 490025772 or 490025854 or 490025775 or 490025776 or 490025777 or 490025779
            or 490025786 or 490025789 or 490025790 or 490026233 or 490026250 or 490026294
            or 490026295 or 490026297 or 490026298 or 490026299 or 490026300)
            return s.SpecialRunKind==0 && s.SpecialRunPartyId==0 && !IsAnyRaidChannel(s);
        return true;
    }

    private bool SupplySlotAvailable(GameSession s,int slot)
    {
        if (s.Selected is not {} row) return false;
        var item=CharStore.GetInventory(row).FirstOrDefault(i=>i.Slot==slot);
        return FestivalSupplies.EventOf(item.ItemId)==0 ||
            item.Count>0 && SupplyAvailable(s,item.ItemId) && CharStore.AllowedBagPosition(row,item.ItemId,slot)
            && !CharStore.LockedInBag(row,slot);
    }

    // [quick slot auto use item] 1 1. The client applies the appendage on
    // C44 acknowledgement. These replenishing potions have no stack debit.
    private async Task UseQuickFestivalPotionAsync(Stream stream,GameSession s,ushort slot,uint instance,long item,long count)
    {
        var (group,delay)=item is 490026179 or 490025082 ? (13,1800000) : (14,60000);
        var tick=Environment.TickCount64;
        if (!FestivalSupplies.QuickPotion(item) || slot is <3 or >8 || count!=1 || !SupplySlotAvailable(s,slot) ||
            s.PotionReadyAt.TryGetValue(group,out long ready) && ready>tick)
        {
            await SendAsync(stream,s,1,44,Packets.Fail(20),"festival-quick-potion-denied44");
            return;
        }
        s.PotionReadyAt[group]=tick+delay;
        var ack=new System.Collections.Generic.List<byte>{1};
        Wire.PutU16(ack,slot);
        ack.Add(0);
        Wire.PutU32(ack,instance);
        Wire.PutU32(ack,(uint)item);
        await SendAsync(stream,s,1,44,ack.ToArray(),"festival-quick-potion44");
    }
}
