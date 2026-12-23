#nullable enable
using System;
using System.IO;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace FreshRoot;

public sealed partial class CharStore
{
    internal sealed record TransferDetails(long Item,string Attributes);
    private static readonly string[] TransferAttributeKeys=["unsealed","durability","equipment_craft","change_ability"];
    internal static TransferDetails CaptureTransferDetails(CharRow row,int slot,long item)
    {
        var root=JsonNode.Parse(row.StateJson)!.AsObject();var details=new JsonObject();
        foreach(string key in TransferAttributeKeys)
            if(root[key]?[slot.ToString()] is {} value)details[key]=value.DeepClone();
        return new(item,details.ToJsonString());
    }
    private static string? ApplyTransferDetails(string state,int slot,long item,TransferDetails details)
    {
        if(details.Item!=item||slot is <9 or >64||JsonNode.Parse(details.Attributes) is not JsonObject stored||stored.Any(p=>!TransferAttributeKeys.Contains(p.Key)))return null;
        var root=JsonNode.Parse(state)!.AsObject();
        if(stored["equipment_craft"] is {} gear&&(gear.Deserialize<CraftState>() is not {} craft||craft.Item!=item))return null;
        if(stored["change_ability"] is {} changed&&(changed.Deserialize<ChangeAbilityState>() is not {} ability||ability.Item!=item))return null;
        foreach(var (key,value) in stored) {
            if((root[key]??=new JsonObject()) is not JsonObject attributes)return null;
            attributes[slot.ToString()]=value?.DeepClone();
        }
        return root.ToJsonString();
    }
    internal static AuctionEdit? PlanAuctionSource(CharRow row,int slot,long item,long count,long fee,out byte[]? raw,out TransferDetails? details)
    {
        raw=null;details=null;
        if(slot<3||item<=0||count is <=0 or >int.MaxValue||fee is <0 or >int.MaxValue||GetGold(row)<fee||
            GetInventory(row).Count(p=>p.Slot==slot&&p.ItemId==item&&p.Count>=count)!=1||LockedInBag(row,slot)||
            DailyShopItem(item)||VoucherDays(item)>0||SpecialWeekly(item)||MondayCashItem(item)||MonthlyCashItem(item)||
            PcRoomRental.IsRental(item)||PrivilegeRentals.Contains(item)||
            ModCatalog.HiddenCollectionCoin(item)||ModCatalog.ReservedConsumable(item)||AdventureRules.Currency(item)!=TeamCurrency.None)return null;
        string binding=AccountCargoPolicy.Binding(item)??"";
        bool gear=CategoryRange(item).Start==9;
        var craft=GetCraftState(row).GetValueOrDefault(slot);
        if(binding!="[free]"&&!(gear&&binding is "[sealing]" or "[seal]"&&!GetUnsealed(row).ContainsKey(slot)))return null;
        if(gear&&(count!=1||GetInventory(row).Single(p=>p.Slot==slot).Count!=1||craft is {BoundByWear:true} or {Inherited:true} or {PurifiedSoul:true} or {Fusion:not null} or {GrowthUntil:>0} or {PrivilegeLease:>0}))return null;
        if(!AllowedBagPosition(row,item,slot)||SharedStone(item)&&DatedJarStone(row,slot))return null;
        var packet=Packets.UpdateItem14(slot,item,count,GetUnsealed(row),GetDurability(row));
        Packets.ApplyCraftAttributes(packet,3,slot,GetCraftState(row),GetChangeAbility(row));
        raw=packet[3..];
        if(gear)details=CaptureTransferDetails(row,slot,item);
        var root=PrepareBagRemoval(row,[(0u,slot,item,count)],out var bag);
        if(root==null)return null;
        string state=WithInventory(root.ToJsonString(),bag);
        return AuctionWallet(row,-fee,0,state);
    }
    internal static CharRow? PlanAuctionDetailedReturn(CharRow row,long item,long count,TransferDetails? details)
    {
        if(details==null)return PlanAuctionReturn(row,item,count);
        if(details.Item!=item||count!=1)return null;
        var bag=GetInventory(row);
        if(!PlaceInBag(row,bag,item,1,out var placed,gear:true)||!placed.IsNew||WriteReceivedItems(row,row.StateJson,bag) is not {} state)return null;
        state=ApplyTransferDetails(state,placed.Slot,item,details);
        return state==null?null:row with {StateJson=state};
    }
}
