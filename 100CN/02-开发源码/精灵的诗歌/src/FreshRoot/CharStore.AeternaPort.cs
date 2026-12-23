#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace FreshRoot;

internal static partial class AeternaCN
{
    internal static bool OutfitBox(long id) => id is 490019639 or >=490019649 and <=490019654;
    internal static bool PortShop(uint shop) => shop is 400000145 or 400000146 or 400000147 or 400000155;
    internal static Offer[]? PortGoods(uint shop,uint npc) => (shop,npc) switch
    {
        (400000145,400001172) => Ribek,
        (400000146,400001173) => Talin,
        (400000147,400001174) => Schlegel,
        (400000155,400001170) => Talin,
        _ => null
    };
}

public sealed partial class CharStore
{
    internal NpcBuyResult? BuyExpeditionOffer(CharRow row,AeternaCN.Offer offer,uint quantity,out string message)
    {
        lock(_gate)
        {
            message="探险资料已变化，请重新打开商店。";
            if(!ExpeditionCurrent(row)) return null;
            int item=offer.Item;
            bool gear=offer.Currency==1;
            if(quantity==0 || quantity>ushort.MaxValue || quantity>StackCapacity(item) ||
                (gear || AeternaCN.OutfitBox(item)) && quantity!=1)
            { message="购买数量超出商品单格上限。"; return null; }

            long price=(long)offer.Cost*quantity;
            int wallet=GetGold(row);
            string state=row.StateJson;
            var bag=GetInventory(row);
            string cost;
            if(gear)
            {
                cost=$"金币 ×{price}";
                if(wallet<price) { message="购买需要"+cost+"，普通金币不足。"; return null; }
            }
            else
            {
                cost=$"{AeternaCN.ItemName(offer.Currency)} ×{price}";
                message=$"购买需要{cost}，请检查材料数量和道具锁。";
                var lines=new List<(uint,int,long,long)>();
                if(!PlanLandMaterial(row,offer.Currency,price,lines)) return null;
                var root=PrepareBagRemoval(row,lines,out bag);
                if(root==null) return null;
                state=root.ToJsonString();
            }
            message=gear ? "请在装备栏留出一个空位。" : "请检查消耗品栏空位与堆叠上限。";
            if(!PlaceInBag(row,bag,item,quantity,out var gain,gear:gear) || LockedInBag(row,gain.Slot)) return null;
            message="购买未保存，请重新打开商店。";
            if(WriteReceivedItems(row,state,bag) is not {} next) return null;
            var saved=gear ? CommitExpeditionGear(row,WithGold(next,wallet-(int)price),[item]) :
                CommitCharacterState(row,next);
            if(saved==null) return null;
            string product=gear ? AeternaCN.CraftName(item) : AeternaCN.ItemName(item);
            message=$"消耗{cost}，{product} ×{quantity} 已放入"+(gear ? "装备栏。" : "消耗品栏。");
            if(AeternaCN.OutfitBox(item)) message+="礼盒有效期30天，开盒另需8个守护神的意志。";
            return new(saved,gain.Slot,item,gain.Count);
        }
    }

    // Only these seven native boxes consume a second, distinct material at opening.
    internal static List<(int Slot,long ItemId,long Count)> PlanExpeditionOutfit(CharRow row,int slot,long source,
        IReadOnlyList<GiftCatalog.Reward> rewards)
    {
        var set=AeternaCN.Outfits.FirstOrDefault(s=>s.Box==source && s.Items.Length==rewards.Count &&
            s.Items.Select(i=>(long)i).ToHashSet().SetEquals(rewards.Select(r=>r.Item)));
        if(set==null || rewards.Count!=9 || rewards.Any(r=>r.Kind!="avatar" || r.Count!=1 || r.Ability!=0))
            throw new InvalidDataException("请在原礼盒中选择同组的武器和八部位装扮，无需选择属性。");
        if(rewards.Any(r=>!AvatarOptionRules.CanWear(row,r.Item,0)))
            throw new InvalidDataException("请选择当前职业可以穿戴的套装。");
        if(!AllowedBagPosition(row,source,slot) || !GetInventory(row).Any(i=>i.Slot==slot && i.ItemId==source && i.Count==1))
            throw new InvalidDataException("请核对装扮礼盒位置和期限。");
        var lines=new List<(uint,int,long,long)>{(0u,slot,source,1L)};
        if(!PlanLandMaterial(row,490019648,8,lines) || PrepareBagRemoval(row,lines,out var bag)==null)
            throw new InvalidDataException("请备好8个守护神的意志，并解除礼盒和材料的道具锁。");
        return bag;
    }
}

public sealed partial class GameServer
{
    private CharStore.NpcBuyResult? BuyExpeditionPort(GameSession s,byte[] body,out string message)
    {
        uint shopId=BitConverter.ToUInt32(body,8);
        message=shopId==400000155 ? "请在本次通关后出现的塔琳处购买，未扣费。" : "请在永恒大陆港口对应的商店购买，未扣费。";
        if(!CurrentPlayer(s) || !ExpeditionChannel(s) || s.Selected is not {} row) return null;
        if(shopId==400000155 ? s.Expedition?.AtTalin(s)!=true : !ExpeditionTown(s) || s.Area!=1) return null;
        uint item=BitConverter.ToUInt32(body,0),qty=BitConverter.ToUInt32(body,4);
        var shop=AeternaCN.PortGoods(shopId,BitConverter.ToUInt32(body,12));
        if(shop?.FirstOrDefault(x=>x.Item==item) is not {} offer) return null;
        var result=_store.BuyExpeditionOffer(row,offer,qty,out message);
        if(result==null) message+="未扣费。";
        return result;
    }
}
