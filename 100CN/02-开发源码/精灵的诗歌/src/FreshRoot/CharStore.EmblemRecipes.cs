#nullable enable
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json.Nodes;

namespace FreshRoot;

public sealed partial class CharStore
{
    internal sealed record EmblemGain(int Slot,uint Item,int Count);
    internal sealed record EmblemChange(CharRow Row,List<EmblemGain> Gains);

    private EmblemChange? SaveEmblemGains(CharRow row,JsonObject root,
        List<(int Slot,long ItemId,long Count)> bag,Dictionary<uint,int> rewards,int fact,out string error)
    {
        error="请清理徽章栏和材料栏后重试。";
        var gains=new List<EmblemGain>();
        if (rewards.Count is <1 or >10) return null;
        foreach(var (item,count) in rewards)
        {
            bool emblem=item!=EmblemRecipesCN.Fragments;
            if (count<1 || !PlaceInBag(row,bag,item,count,out var result,emblem:emblem))
            {
                error=emblem ? "徽章栏空间不足，请先整理徽章栏再重试。"
                    : "材料栏空间不足，请给劣化的徽章碎片留出位置。";
                return null;
            }
            gains.Add(new(result.Slot,item,count));
        }
        error="物品已变化或保存没有完成，请重新打开窗口。";
        string? state=WriteReceivedItems(row,root.ToJsonString(),bag);
        if (state==null) return null;
        var saved=CommitWithPassFact(row,fact,1,()=>CommitCharacterState(row,state));
        return saved==null ? null : new(saved,gains);
    }

    internal EmblemChange? DisjointAvatar(CharRow row,int slot,uint item,out string error)
    {
        error="请从装扮栏重新选择一件未穿戴的永久装扮。";
        int last=LastAvatarSlot(row);
        if (slot<0 || slot>last || item==0 || item==uint.MaxValue) return null;
        var root=JsonNode.Parse(row.StateJson)!.AsObject();
        var avatars=GetAvatarInventory(row);
        if (root["avatar_inventory"] is not JsonArray data || data.Count!=avatars.Count ||
            avatars.Select(i=>i.Slot).Distinct().Count()!=avatars.Count) return null;
        int index=avatars.FindIndex(a=>a.Slot==slot);
        if (index<0 || data[index] is not JsonArray {Count:6}) return null;
        var target=avatars[index];
        if (target.ItemId!=item || target.Count!=1) return null;
        if (target.Period!=3)
        { error="有期限的装扮不能分解，请选择永久装扮。";return null; }
        if (MayRewardsCN.PandaOutfit(item))
        { error="胖萌熊猫装扮和美味竹子武器装扮不能分解。";return null; }

        if (AvatarCraftLocked(root,slot))
        { error="这件装扮已锁定，请先解锁。";return null; }
        error="这件装扮的附加属性无法核对，未进行分解。";
        if (root["avatar_emblems"]!=null || root["avatar_sockets"]!=null) return null;
        int grade=AvatarServices.DisjointGrade(row,item,target.Ability);
        if (grade==0)
        {
            error=GiftCatalog.AvatarSlot(item) is >=8 ?
                "这个独立部位没有可用的分解配方。" :
                "本件不在可分解范围，请选本职业允许分解的普通、高级或稀有装扮。";
            return null;
        }
        var tints=AvatarTints(row);
        if (tints.TryGetValue(slot,out var tint) && (tint==null || tint.Item!=item ||
            tint.Period!=target.Period || tint.Started!=target.PurchasedAt)) return null;

        var gains=new Dictionary<uint,int>();
        if (!EmblemRecipesCN.Disjoint(row.Job,grade,0,gains))
        { error="无法确定本职业的分解产物，未消耗装扮。";return null; }
        // Remove the exact selected row, retaining all other serialized fields
        // even if a different costume has extra metadata from an older build.
        data.RemoveAt(index);
        tints.Remove(slot);
        string next=WriteTints(PersistAvatarCapacity(root.ToJsonString(),last),tints);
        avatars.RemoveAt(index);
        if (!GetAvatarInventory(row with {StateJson=next}).SequenceEqual(avatars)) return null;
        var updated=JsonNode.Parse(next)!.AsObject();
        TitleBook.Advance(row,updated,6584);
        return SaveEmblemGains(row,updated,GetInventory(row),gains,42,out error);
    }

    internal EmblemChange? CompoundEmblems(CharRow row,(uint Item,int Slot)[] inputs,out string error)
    {
        error="请确认选中的徽章、堆叠数量和道具锁。";
        if (inputs.Length is <2 or >5) return null;
        var costs=new List<(uint Reason,int Slot,long TemplateId,long Count)>();
        foreach(var stack in inputs.GroupBy(i=>i.Slot))
        {
            uint item=stack.First().Item;
            // Existing deliveries can still be on the consumable tab.
            if (stack.Any(i=>i.Item!=item) || !(stack.Key is >=289 and <=344 or >=3 and <=8 ||
                stack.Key>=65 && stack.Key<=96+GetExpansionExtraSlots(row))) return null;
            costs.Add((0,stack.Key,item,stack.LongCount()));
        }
        var root=PrepareBagRemoval(row,costs,out var bag);
        if (root==null || bag.Select(i=>i.Slot).Distinct().Count()!=bag.Count) return null;
        var gains=new Dictionary<uint,int>();
        error="请选择同档可合成的常规徽章。白金或玲珑每次需要两枚。";
        if (!EmblemRecipesCN.Compound(row.Job,inputs.Select(i=>i.Item).ToArray(),gains)) return null;
        return SaveEmblemGains(row,root,bag,gains,19,out error);
    }
}
