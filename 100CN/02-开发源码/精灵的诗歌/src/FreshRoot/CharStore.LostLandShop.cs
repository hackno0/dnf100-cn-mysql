#nullable enable
using System;
using System.Collections.Generic;
using System.Linq;

namespace FreshRoot;

public sealed partial class CharStore
{
    // Split stacks can pay together. Only use real, unlocked material slots.
    private static bool PlanLandMaterial(CharRow row,int item,long amount,
        List<(uint Reason,int Slot,long TemplateId,long Count)> lines)
    {
        if(amount<=0 || amount>int.MaxValue) return false;
        foreach(var i in GetInventory(row).Where(x=>x.ItemId==item && x.Count>0).OrderBy(x=>x.Slot))
        {
            if(!AllowedBagPosition(row,item,i.Slot) || LockedInBag(row,i.Slot)) continue;
            long take=Math.Min(i.Count,amount);
            lines.Add((0u,i.Slot,item,take));
            amount-=take;
            if(amount==0) return true;
        }
        return false;
    }

    internal NpcBuyResult? BuyLandOffer(CharRow row,uint shop,uint item,uint quantity,out string message)
    {
        message="该商店没有此商品，未扣材料。";
        if(PostgresUp || LostLandCN.Offered(shop,item) is not {} offer) return null;
        if(quantity is 0 or >ushort.MaxValue || quantity>StackCapacity(item) || offer.Gear && quantity!=1)
        {
            message="购买数量超出该物品的单格上限，未扣材料。";
            return null;
        }
        long price=(long)offer.Price*quantity;
        string cost=(offer.Material==10001802 ? "押运证明" : LostLandCN.ChestNames[offer.Material])+$" ×{price}";
        var lines=new List<(uint,int,long,long)>();
        if(!PlanLandMaterial(row,offer.Material,price,lines))
        {
            message=$"兑换需要{cost}，请核对材料数量和道具锁。未扣材料。";
            return null;
        }
        message="兑换未完成，请检查背包空位和道具锁。未扣材料。";
        var root=PrepareBagRemoval(row,lines,out var inv);
        if(root==null || !PlaceInBag(row,inv,item,quantity,out var gain,gear:offer.Gear)) return null;
        string? json=WriteReceivedItems(row,root.ToJsonString(),inv);
        if(json==null || CommitCharacterState(row,json) is not {} saved) return null;
        message=$"消耗{cost}，{offer.Name} ×{quantity}";
        return new(saved,gain.Slot,item,gain.Count);
    }
}

public sealed partial class GameServer
{
    private bool AtLandShop(GameSession s,uint shop,uint npc)
    {
        if(!CurrentPlayer(s) || s.Selected is not {} row) return false;
        if(AtJoann(s)) return (shop==71 && npc==146) || (shop==101 && npc==1055);
        if(s.Land is not {} run || !run.Playing(s) || !CharStore.HasLandEntry(row,run)) return false;
        return s.MapId switch
        {
            // 1053 on the MAP opens shop 71, whose original owner is 146.
            LostLandCN.Start => shop==71 && npc is 1053 or 146,
            38039 => (shop==1005 && npc==1051) || (shop==1006 && npc==1054),
            LostLandCN.Doctor => shop==1007 && npc==1052,
            _ => false
        };
    }
}
