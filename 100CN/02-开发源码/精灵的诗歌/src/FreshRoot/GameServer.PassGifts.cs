#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;

namespace FreshRoot;

public sealed partial class GameServer
{
    // Only the current season's actual boxes. A prepared item in the bag
    // remains usable even when the GM later hides the pass.
    private static readonly Lazy<HashSet<long>> PassGiftSources=new(()=>
        BattlePassCatalog.Value.Rewards.Values.SelectMany(r=>r).Select(r=>(long)r.Item)
            .Append(490710351L).ToHashSet());
    private static bool IsPassGift(long item)=>PassGiftSources.Value.Contains(item) && GiftCatalog.Contains(item);

    private Task ExplainCargoToolFailureAsync(Stream stream,GameSession s,long source)
    {
        int stage=PassItems.CargoStage(source);
        if(stage==0 || !CurrentPlayer(s) || s.Selected is not {} row)return Task.CompletedTask;
        string reason=CharStore.GetCargoStage(row)>=stage
            ? $"金库已有 {CharStore.GetCargoCapacity(row)} 格，无需扩展。"
            : "金库未扩展，请在城镇检查道具锁和道具所在格后重试。";
        return ActivityFeedbackAsync(stream,s,reason+"扩展工具已保留。");
    }

    private Task ExplainPassGiftFailureAsync(Stream stream,GameSession s,string error)
    {
        string reason=error switch
        {
            "Avatar inventory is full" => "装扮栏空间不足。",
            "Pet inventory is full" => "宠物栏空间不足。",
            "Pet artifact inventory is full" => "宠物装备栏空间不足。",
            "Pet food inventory is full" or "Pet food stack capacity exceeded" => "宠物消耗品栏放不下。",
            "Gift cannot fit in unlocked inventory slots" => "请整理背包，留出对应栏位。",
            "Incomplete gift selection" or "Gift category or color is not in the resource"
                => "请在原礼盒中重新选择奖励。",
            "当前金库已达到扩展券的容量。" or "金库扩展券请一次只使用一个。" or
            "礼盒所在格已锁定。" or "礼盒数量不足。" or "请回到城镇后再打开礼盒。" => error,
            _ => "请检查当前职业、等级、道具状态和选择项后重试。"
        };
        return ActivityFeedbackAsync(stream,s,"探险记 · "+reason+"本次未扣礼盒。");
    }

    private static string PassGrantName(long id)=>id switch
    {
        1 => "复活币", 24 => "宠物饲料", 10317419 => "黑夜残息", 10319615 => "绝望矿石",
        _ => AttendanceNamesCN.Name(id) ?? GrowthName(id)
    };

    private static long PassSpecialCount(CharRow row,string kind,long id)=>kind switch
    {
        "creature" => PetInventory.Read(row).LongCount(p=>p.Item==id && PetInventory.IsCreatureSlot(p.Slot)),
        "creature_artifact" => PetInventory.Read(row).LongCount(p=>p.Item==id && PetInventory.IsArtifactSlot(p.Slot)),
        "creature_food" => PetInventory.Read(row).Where(p=>p.Item==id && PetInventory.IsFoodSlot(p.Slot))
            .Sum(p=>(long)p.Serial),
        "avatar" => CharStore.GetAvatarInventory(row).LongCount(a=>a.ItemId==id),
        "growth-medal" => CharStore.GetMedals(row).Where(m=>m.Item==id).Sum(m=>m.Count),
        "growth-stone" => CharStore.GetTalismanItems(row).LongCount(t=>t.Item==id),
        _ => 0
    };

    private async Task PassGiftReceiptAsync(Stream stream,GameSession s,CharRow prior,CharRow saved,GiftCatalog.Plan plan)
    {
        if (!CurrentPlayer(s) || s.Selected?.Id!=saved.Id || s.Account!=saved.AccountId)return;
        string origin=$"探险记 · {saved.Name} 开盒";
        if (CharStore.GetCargoCapacity(saved)>CharStore.GetCargoCapacity(prior))
            await ActivityFeedbackAsync(stream,s,$"{origin} · 金库已扩展到 {CharStore.GetCargoCapacity(saved)} 格。");
        var details=new List<string>();
        foreach(var g in plan.Rewards.GroupBy(r=>(r.Kind,r.Item)))
        {
            var (kind,item)=g.Key;
            if(kind=="premium" && PremiumContracts.Rules.TryGetValue(item,out var rule))
            {
                string name=rule.Type switch
                {
                    22=>"霸王契约",27=>"达人契约",84=>"成长契约",97=>"晶之契约",_=>PassGrantName(item)
                };
                long seconds=rule.Seconds*g.Sum(r=>r.Count);
                details.Add($"账号{name}增加 {seconds/86400} 天");
                continue;
            }
            string? tab=kind switch
            {
                "creature"=>"宠物栏", "creature_artifact"=>"宠物装备栏", "creature_food"=>"宠物消耗品栏",
                "avatar"=>"装扮栏", "growth-medal"=>"勋章栏", "growth-stone"=>"护石与符文栏", _=>null
            };
            if (tab==null)continue;
            long gain=PassSpecialCount(saved,kind,item)-PassSpecialCount(prior,kind,item);
            if(gain>0)details.Add($"{PassGrantName(item)} ×{gain} 已放入{tab}");
        }
        foreach(string line in details)await ActivityTextAsync(stream,s,$"{origin} · {line}。");
        if(details.Count!=0)
            await ActivityTextAsync(stream,s,details.Count==1 ? $"{origin} · {details[0]}。"
                : $"{origin} · {details.Count} 项奖励已到账，明细见消息栏。",true);
        await PublishBagReceiptAsync(stream,s,origin,prior,saved,id=>PassGrantName(id));
    }
}
