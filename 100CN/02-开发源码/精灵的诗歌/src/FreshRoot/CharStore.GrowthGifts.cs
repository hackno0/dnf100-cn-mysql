using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace FreshRoot;

public sealed partial class CharStore
{
    // CN100 10302653 has 16 selection categories and 37 unique one-day results.
    internal static bool EpicTrialGear(long item) => item is
        101000770 or 101010914 or 101020723 or 101030784 or 101040516 or 102000538 or 102010601 or
        102020507 or 102030507 or 102040573 or 104000573 or 104010561 or 104020557 or 104030561 or
        104040577 or 106000524 or 106010552 or 106020598 or 106030629 or 106040497 or 108000527 or
        108010515 or 108020433 or 108030536 or 108040484 or 109000495 or 109010452 or 109030344 or
        109040327 or 114000253 or 114010235 or 114020140 or 114030140 or 116000149 or 116010126 or
        116020126 or 116030156;

    private static bool GrowthGearExpired(JsonElement root, int slot, long item)
    {
        return root.TryGetProperty("equipment_craft",out var craft) && craft.ValueKind==JsonValueKind.Object &&
            craft.TryGetProperty(slot.ToString(),out var entry) && entry.ValueKind==JsonValueKind.Object &&
            entry.TryGetProperty("Item",out var id) && id.ValueKind==JsonValueKind.Number && id.TryGetInt64(out long value) && value==item &&
            entry.TryGetProperty("GrowthUntil",out var limit) && limit.ValueKind==JsonValueKind.Number &&
            limit.TryGetInt64(out long end) && end>0 && end<=DateTimeOffset.UtcNow.ToUnixTimeSeconds();
    }

    // 整个开盒计划只在 CommitGift 中提交一次，专用栏位不足时保留礼盒和所有原有物品。
    private static string ApplyGrowthGift(CharRow expected, GiftCatalog.Plan plan, string state)
    {
        if(plan.Rewards.Any(r=>r.Kind=="silver"))
        {
            if(plan.Rewards.Count!=1 || plan.Rewards[0].Count!=1 || GetCargoCapacity(expected)>=40)return null;
            state=WithCargoStage(state,2); // 本版 110 银质金库为 40 格，初始 8 格，每档 16 格。
        }
        foreach(var r in plan.Rewards.Where(r=>r.Kind=="growth-medal"))
        {
            var medal=PlanMedal(expected with {StateJson=state},r.Item,r.Count);
            if(medal.State==null)return null;
            state=medal.State;
        }
        if(RuneGifts.Box(plan.Source) is { } rule)
        {
            var old=GetInventory(expected).SingleOrDefault(p=>p.Slot==plan.Slot);
            var left=plan.Inventory.SingleOrDefault(p=>p.Slot==plan.Slot);
            if(!rule.Allowed(expected) || plan.OpenCount is 0 or >100 || old.ItemId!=plan.Source ||
               old.Count<plan.OpenCount || old.Count-plan.OpenCount!=left.Count ||
               left.Count>0 && left.ItemId!=plan.Source || plan.Rewards.Count!=plan.OpenCount*rule.Count)return null;
            var bag=GetTalismanItems(expected);
            foreach(var r in plan.Rewards)
            {
                if(r.Kind!="growth-stone" || r.Count!=1 || RuneBook.Find(r.Item) is not { } info ||
                   rule.Own && !info.Own(expected))return null;
                var item=plan.Source==490025860 ? GrowthStone(bag,info.Item,false) : NewStone(bag,info.Item,info.Family==0);
                if(item==null)return null;
                bag.Add(item);
            }
            var root=JsonNode.Parse(state).AsObject();
            root["talisman_inventory"]=JsonSerializer.SerializeToNode(bag);
            state=root.ToJsonString();
        }
        bool rental=PcRoomRental.Box(plan.Source);
        bool relic=GrowingRelic.Box(plan.Source);
        bool trial=plan.Source==10302653;
        if(!trial && !rental && !relic && !GiftCatalog.GrowthBoundGear(plan.Source))return state;
        if(trial && (expected.Level<85 || plan.OpenCount!=1 || plan.Rewards.Count!=1 ||
            !EpicTrialGear(plan.Rewards[0].Item) || plan.Rewards[0].Upgrade!=0 || plan.Rewards[0].Forge!=0))return null;
        if(relic && !GrowingRelic.Allowed(plan.Source,expected.Job))return null;

        var occupied=GetInventory(expected).Select(i=>i.Slot).ToHashSet();
        var values=GetCraftState(expected with {StateJson=state});
        long until=relic ? DateTimeOffset.UtcNow.AddDays(30).ToUnixTimeSeconds() : 0;
        if(rental) until=PcRoomRental.Reset(DateTimeOffset.UtcNow);
        if(trial) until=DateTimeOffset.UtcNow.AddDays(1).ToUnixTimeSeconds();
        bool noExchange=trial || rental || GiftCatalog.BlockEpicExchange(plan.Source);
        var received=new List<int>();
        foreach(var reward in plan.Rewards)
        {
            if(reward.Count!=1)return null;
            if(relic && GrowingRelic.Child(plan.Source,reward.Item))
            {
                if(reward.Kind!="stackable" || reward.Upgrade!=0 || reward.Forge!=0)return null;
                continue;
            }
            if(reward.Kind!="equipment")return null;
            if(relic && (!GrowingRelic.Equipment(reward.Item) || reward.Forge!=GrowingRelic.Forge(plan.Source) ||
                         reward.Upgrade!=(reward.Forge>0 ? 10 : 0)))return null;
            if(rental && (PcRoomRental.Source(reward.Item)!=plan.Source ||
                (plan.Source==490018657 ? reward.Upgrade!=10 || reward.Forge!=3 : reward.Upgrade!=0 || reward.Forge!=0)))
                return null;
            var gear=plan.Inventory.FirstOrDefault(i=>i.ItemId==reward.Item && i.Count==1 && i.Slot is >=9 and <=64 &&
                !occupied.Contains(i.Slot));
            if(gear.ItemId==0)return null;
            occupied.Add(gear.Slot);
            received.Add(gear.Slot);
            values[gear.Slot]=new CraftState(gear.ItemId,Upgrade:reward.Upgrade,Forge:reward.Forge,
                NoDisassembly:true,NoEpicExchange:noExchange,GrowthUntil:until);
        }
        string next=WithCraftState(state,values);
        if(noExchange && !rental)
        {
            var actual=GetCraftState(expected with { StateJson=next });
            if(received.Count!=plan.Rewards.Count || received.Any(slot=>
                !actual.TryGetValue(slot,out var mark) || mark.Item!=values[slot].Item ||
                !mark.NoDisassembly || !mark.NoEpicExchange || trial && mark.GrowthUntil!=until))return null;
        }
        if (rental || relic)
        {
            var restored=GetCraftState(expected with { StateJson=next });
            if (until<=DateTimeOffset.UtcNow.ToUnixTimeSeconds() ||
                values.Any(p=>p.Value.GrowthUntil==until && (relic ? GrowingRelic.Equipment(p.Value.Item) : PcRoomRental.Source(p.Value.Item)==plan.Source) &&
                    (!restored.TryGetValue(p.Key,out var check) || check.Item!=p.Value.Item ||
                    !check.NoDisassembly || check.GrowthUntil!=until || check.Upgrade!=p.Value.Upgrade ||
                    check.Forge!=p.Value.Forge))) return null;
        }
        return next;
    }

    // 使用本版的 6 点日界线，按角色和药剂编号记录每日使用；不吞掉满疲劳、已扩满时的道具。
    internal CharRow ConsumeGrowthSupply(CharRow row,ushort slot,long item)
    {
        if(row==null || LockedInBag(row,slot))return null;
        var removed=PrepareBagRemoval(row,[(0u,slot,item,1L)],out var inv);
        if(removed==null)return null;
        string state=WithInventory(removed.ToJsonString(),inv);
        if(item is 490007908 or 490007910)
        {
            if(!AllowedBagPosition(row,item,slot) || row.Level<1)return null;
            var now=DateTimeOffset.UtcNow;
            if(PcRestProtected(row,now))return null;
            var root=JsonNode.Parse(state).AsObject();
            root.Remove("town_rest_seconds");
            root["pc_rest_guard_until"]=now.AddHours(1).ToUnixTimeMilliseconds();
            return CommitCharacterState(row,root.ToJsonString());
        }
        if(FatiguePotions.Handles(item))
        {
            if(!AllowedBagPosition(row,item,slot))return null;
            var clock=DateTimeOffset.UtcNow;
            var root=JsonNode.Parse(NormalizeFatigueState(state,clock)).AsObject();
            if(!TryRestoreFatigue(row,root,item,clock))return null;
            return CommitCharacterState(row,root.ToJsonString());
        }
        if(item is 490025819 or PassItems.Expansion)
        {
            if(item==PassItems.Expansion && (row.Level<1 || !AllowedBagPosition(row,item,slot)))return null;
            int stage=GetExpansionStage(row);
            if(stage>=3)return null;
            state=WithExpansionStage(state,stage+1);
        }
        else if(PassItems.CargoStage(item) is >0 and var target)
        {
            if(GetCargoStage(row)>=target)return null;
            state=WithCargoStage(state,target);
            if(GetCargoStage(row with {StateJson=state})!=target)return null;
        }
        else return null;
        return CommitCharacterState(row,state);
    }

    // One clock reading covers the refill, daily allowance and cooldown, even at 06:00.
    private static bool TryRestoreFatigue(CharRow row,JsonObject root,long item,DateTimeOffset clock)
    {
        int max=Math.Clamp(GetFatigueLimit(row),0,65535);
        if(root["fatigue"] is not JsonValue value || !value.TryGetValue<int>(out int left) ||
            left<0 || left>=max)return false;
        string day=FatigueDay(clock),key=item.ToString(System.Globalization.CultureInfo.InvariantCulture);
        int points;
        if(item is 490025830 or 490026027)
        {
            if((root["growth_fatigue"] ??= new JsonObject()) is not JsonObject used)return false;
            if(used[key]!=null && (used[key] is not JsonValue previous || !previous.TryGetValue<string>(out var date) ||
                string.CompareOrdinal(date,day)>=0))return false;
            used[key]=day;
            points=item==490025830?30:5;
        }
        else
        {
            if(!FatiguePotions.Available.TryGetValue(item,out var rule) ||
                row.Level<rule.MinLevel || row.Level>rule.MaxLevel ||
                (rule.Below>0 && left>=rule.Below))return false;
            if((root["fatigue_potions"] ??= new JsonObject()) is not JsonObject uses)return false;
            long now=clock.ToUnixTimeMilliseconds();
            int count=0;
            if(uses[key]!=null)
            {
                if(uses[key] is not JsonObject receipt ||
                    receipt["day"] is not JsonValue oldDay || !oldDay.TryGetValue<string>(out var stamp) ||
                    string.CompareOrdinal(stamp,day)>0 ||
                    receipt["ready"] is not JsonValue ready || !ready.TryGetValue<long>(out var time) || time>now ||
                    receipt["count"] is not JsonValue oldCount || !oldCount.TryGetValue<int>(out count) || count<0)
                    return false;
                if(stamp!=day)count=0;
            }
            if(rule.Daily>0 && count>=rule.Daily)return false;
            uses[key]=new JsonObject { ["day"]=day, ["count"]=count+1, ["ready"]=now+rule.CooldownMs };
            points=rule.Amount;
        }
        root["fatigue"]=Math.Min(max,left+points);
        return true;
    }
}

internal static partial class PcRoomRental
{
    internal static bool Box(long box) => box is >=490018657 and <=490018660;

    internal static long Reset(DateTimeOffset now)
    {
        var china=now.ToOffset(TimeSpan.FromHours(8));
        var next=china.Date.AddHours(6);
        if (next<=china.DateTime) next=next.AddDays(1);
        return new DateTimeOffset(next,china.Offset).ToUnixTimeSeconds();
    }
}
