#nullable enable
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json.Nodes;

namespace FreshRoot;

public sealed partial class CharStore
{
    private static string? SpendExpeditionInputs(CharRow row,(int Item,int Count)[] required,out string reason)
    {
        var root=JsonNode.Parse(row.StateJson)!.AsObject();
        var bag=GetInventory(row);
        var lines=new List<(uint,int,long,long)>();
        foreach(var (item,count) in required)
        {
            bool gear=EquipmentMetadata.WornSlot(item)>=0;
            int left=count;
            foreach(var cost in bag.Where(i=>i.ItemId==item && i.Count>0).OrderBy(i=>i.Slot))
            {
                int slot=cost.Slot;
                if(!AllowedBagPosition(row,item,slot) || LockedForCraft(root,slot)) continue;
                // C1861 has no user-selected equipment slot. Never choose an
                // enhanced, enchanted, adjusted, unsealed or locked copy for them.
                if(gear && (cost.Count!=1 || GetCraftState(row).ContainsKey(slot) ||
                    GetUnsealed(row).ContainsKey(slot) || GetChangeAbility(row).ContainsKey(slot))) continue;
                int take=(int)Math.Min(cost.Count,left);
                lines.Add((0,slot,item,take));
                left-=take;
                if(left==0) break;
            }
            if(left<=0) continue;
            reason=gear ? $"需要背包中未上锁、未经改造的{AeternaCN.CraftName(item)}" :
                $"还缺 {left} 个可用的{AeternaCN.CraftName(item)}，请检查背包数量和道具锁";
            return null;
        }
        reason="材料状态已变化，请重新打开制作窗口";
        var removed=PrepareBagRemoval(row,lines,out var remaining);
        return removed==null ? null : WriteReceivedItems(row,removed.ToJsonString(),remaining);
    }

    internal CharRow? MakeExpeditionProduct(CharRow row,int action,int slot,int value,DateTimeOffset now,
        out AeternaCN.Product? prize,out string reason)
    {
        lock(_gate)
        {
            prize=null;
            reason="制作记录已变化，请重新打开";
            if(!ExpeditionCurrent(row) || slot is <0 or >3 || value<=0) return null;
            var team=AdventureData(row.AccountId);
            var progress=team.Expedition ?? new AeternaProgress();
            if(!progress.Valid || AeternaWorkshop.Current(progress,now) is not {} work) return null;
            int level=AeternaWorkshop.Level(slot);
            if(progress.Level<level)
            { reason=$"这个制作槽需要探险等级 {level} 级"; return null; }
            long instant=now.ToUnixTimeSeconds();
            var job=work.Slots[slot];
            string? state;
            switch(action)
            {
                case 0:
                {
                    if(job!=null) { reason="这个制作槽正在使用，已投入的材料会保留"; return null; }
                    if(!AeternaCN.Recipes.TryGetValue(value,out var recipe))
                    { reason="没有找到这项制作"; return null; }
                    if(progress.Level<recipe.Level)
                    { reason=$"这项制作需要探险等级 {recipe.Level} 级"; return null; }
                    int used=work.Counts.GetValueOrDefault(recipe.Id);
                    if(recipe.Limit>0 && used>=recipe.Limit)
                    { reason="本周该配方的制作次数已用完"; return null; }
                    if(instant+recipe.Seconds>int.MaxValue || recipe.Roll() is not {} selected) return null;
                    state=SpendExpeditionInputs(row,recipe.Ingredients,out reason);
                    if(state==null) return null;
                    work.Slots[slot]=new(recipe.Id,(int)(instant+recipe.Seconds),selected.Line);
                    if(recipe.Limit>0) work.Counts[recipe.Id]=used+1;
                    break;
                }
                case 1:
                {
                    if(job==null || job.Recipe!=value || !AeternaCN.Recipes.TryGetValue(value,out var recipe))
                    { reason="制作槽内没有对应的成品"; return null; }
                    if(instant<job.Finish) { reason=$"制作尚未完成，还需 {job.Finish-instant} 秒"; return null; }
                    var result=Array.Find(recipe.Products,p=>p.Line==job.Line);
                    if(result==null) return null;
                    var bag=GetInventory(row);
                    bool gear=EquipmentMetadata.WornSlot(result.Item)>=0;
                    if(!PlaceInBag(row,bag,result.Item,result.Count,out _,gear:gear))
                    {
                        reason=$"{AeternaCN.CraftName(result.Item)}暂时无法放入背包，成品已保留，请整理后重试";
                        return null;
                    }
                    state=WriteReceivedItems(row,row.StateJson,bag);
                    if(state==null) return null;
                    if(progress.Level>=AeternaDaily.Unlock)
                    {
                        if(AeternaDaily.For(progress,AdventureServiceDay()) is not {} daily) return null;
                        progress=progress with {Daily=daily.Manufacture()};
                    }
                    if(gear)
                    {
                        var book=progress.Book ?? new AeternaCollection();
                        progress=progress with {Book=book.Register([result.Item])};
                    }
                    work.Slots[slot]=null;
                    prize=result;
                    break;
                }
                case 2:
                {
                    if(job==null || instant>=job.Finish)
                    { reason="没有正在制作的物品，未扣复苏金"; return null; }
                    long left=job.Finish-instant;
                    if(value>left/AeternaWorkshop.SecondsPerUnit+1)
                    { reason="加速数量超出原窗口范围，请重新选择"; return null; }
                    state=SpendExpeditionInputs(row,[(AeternaWorkshop.Catalyst,value)],out reason);
                    if(state==null) return null;
                    work.Slots[slot]=job with {Finish=(int)Math.Max(instant,
                        job.Finish-(long)value*AeternaWorkshop.SecondsPerUnit)};
                    break;
                }
                default: return null;
            }
            reason="本次制作操作未保存，材料和制作槽保持原状，请重试";
            var next=team with {Expedition=progress with {Workshop=work}};
            var saved=CommitTeamAndCharacter(row,next,state,row.Level);
            if(saved==null) prize=null;
            return saved;
        }
    }

    // Register only what was actually acquired, never the grant of an unopened box.
    private CharRow? CommitExpeditionGear(CharRow row,string state,IEnumerable<int> items)
    {
        lock(_gate)
        {
            if(PostgresUp) return CommitCharacterState(row,state);
            var team=AdventureData(row.AccountId);
            var progress=team.Expedition ?? new AeternaProgress();
            if(!progress.Valid) return null;
            var book=(progress.Book ?? new AeternaCollection()).Register(items);
            return CommitTeamAndCharacter(row,team with {Expedition=progress with {Book=book}},state,row.Level);
        }
    }
}
