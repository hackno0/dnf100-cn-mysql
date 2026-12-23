#nullable enable annotations
using System;
using System.Linq;
using System.Collections.Generic;
using System.Text.Json.Nodes;

namespace FreshRoot;

internal static partial class AssaultExchange
{
    internal sealed record Offer(bool Sirocco,int Material,int Cost,int Max=0,
        bool Account=false,bool Weekly=false,int Refund=0,uint Shop=0,uint Npc=0,
        int ExtraMaterial=0,int ExtraCost=0);

    internal static bool DedicatedAction(long id) => id is
        490021213 or 490021300 or 490017880 or 490018228 or 490018229 or 490020090
        or >=10325828 and <=10325838 or 10325816 or 10325866 or 10325867 or 10325868 or 10325870;
}

public sealed partial class CharStore
{
    // Commit inventory, consumption and the purchase counter in one CAS.
    // The single-player account may have several characters. An account-bound
    // unopened box can be returned by another character on that same account.
    private NpcBuyResult? BuyAssaultGoods(CharRow row,uint npc,uint shop,uint item,uint quantity,
        AssaultExchange.Offer price,DateTimeOffset now)
    {
        if (PostgresUp || quantity is 0 or >ushort.MaxValue || quantity>StackCapacity(item) ||
            (npc,shop)!=(price.Shop!=0 ? (price.Npc,price.Shop) :
                price.Sirocco ? (100000558u,100000334u) : (100000767u,100000372u))) return null;
        lock (_gate)
        {
            if (!_file.Characters.Contains(row)) return null;
            var payment=new List<(uint,int,long,long)>();
            if (!PlanLandMaterial(row,price.Material,(long)price.Cost*quantity,payment) ||
                (price.ExtraCost>0 && !PlanLandMaterial(row,price.ExtraMaterial,(long)price.ExtraCost*quantity,payment)))return null;
            var root=PrepareBagRemoval(row,payment,out var bag);
            if (root==null || !PlaceInBag(row,bag,item,quantity,out var gain) || LockedInBag(row,gain.Slot))return null;
            if (price.Refund==490021299)
            {
                if (quantity!=1)return null;
                root.Remove("sirocco_residue_box_bought");
            }
            else if (price.Max>0 || price.Refund!=0)
            {
                long product=price.Refund!=0 ? price.Refund : (long)item;
                var limited=AssaultExchange.Find(product);
                if (limited==null || limited.Max<=0)return null;
                string key="raid_shop_"+product;
                string reset=limited.Weekly ? DungeonCountsWeek(now) : "once";
                int Used(JsonObject obj) => obj[key] is JsonObject tally &&
                    tally["period"]?.GetValue<string>()==reset ? tally["bought"]?.GetValue<int>()??0 : 0;
                int own=Used(root);
                int total=own;
                if(limited.Account)
                    foreach(var other in _file.Characters.Where(c=>c.AccountId==row.AccountId && c.Id!=row.Id &&
                        c.StateJson.Contains(key,StringComparison.Ordinal)))
                        total+=Used(JsonNode.Parse(other.StateJson)!.AsObject());
                if(total<0 || total>limited.Max || price.Refund==0 && total+quantity>limited.Max)return null;
                // Older unopened goods can be returned, never credited below zero.
                int delta=price.Refund!=0 ? -Math.Min(total,(int)quantity) : (int)quantity;
                root[key]=new JsonObject {["period"]=reset,["bought"]=own+delta};
            }
            var next=WriteReceivedItems(row,root.ToJsonString(),bag);
            if (next==null || CommitCharacterState(row,next) is not {} after)return null;
            return new(after,gain.Slot,item,gain.Count);
        }
    }
}


internal static partial class AssaultExchange
{
    internal static bool BoundGift(long source) => source is 490019788 or 490019789 or 490021382 or >=10325863 and <=10325865
        or >=490021538 and <=490021562 or 490023449;
}

public sealed partial class CharStore
{
    // The raid boxes only specify "set epic exchange instance type".
    // Other restrictions, e.g. no disassembly, do not apply to these boxes.
    private static string? MarkAssaultGift(CharRow before,GiftCatalog.Plan plan,string state)
    {
        var occupied=GetInventory(before).Select(i=>i.Slot).ToHashSet();
        var gear=GetCraftState(before with {StateJson=state});
        foreach(var drop in plan.Rewards)
        {
            if(drop.Count!=1)return null;
            if(plan.Source==490023449 && drop.Item==10316033 && drop.Kind=="stackable")continue;
            var piece=plan.Inventory.FirstOrDefault(i=>i.ItemId==drop.Item && i.Count==1 &&
                i.Slot is >=9 and <=64 && !occupied.Contains(i.Slot));
            if(piece.ItemId==0 || drop.Kind!="equipment" || !occupied.Add(piece.Slot))return null;
            if(plan.Source is 490019788 or 490019789 && EquipmentMetadata.Rarity(piece.ItemId)==7)
            {
                if(!gear.TryGetValue(piece.Slot,out var fresh) || fresh.Item!=piece.ItemId ||
                    fresh.Myth is not {Length:10})return null;
                gear[piece.Slot]=fresh with {NoEpicExchange=true};
                continue;
            }
            string? option=EpicChoiceCN.OzmaOption(piece.ItemId,false);
            if(plan.Source is >=490021538 and <=490021562 && option==null)return null;
            uint quality=0;
            if(plan.Source is >=10325863 and <=10325865)
            {
                int percent=System.Security.Cryptography.RandomNumberGenerator.GetInt32(86,101);
                quality=percent==100 ? 999999998u : 999999893u+(uint)percent;
            }
            if(!gear.TryAdd(piece.Slot,new CraftState(piece.ItemId,Quality:quality,NoEpicExchange:true,Myth:option??"")))return null;
        }
        return WithCraftState(state,gear);
    }
}

