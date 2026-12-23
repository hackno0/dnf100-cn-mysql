#nullable enable
using System;
using System.Collections.Generic;
using System.Linq;
using System.Security.Cryptography;
using System.Text.Json.Nodes;
using Outfit = (int Slot, long ItemId, int Period, long PurchasedAt, long Count, int Ability);

namespace FreshRoot;

public sealed partial class CharStore
{
    internal sealed record AvatarCraftChange(CharRow Row,int ToolSlot,long Tool,long Left,
        int[] Slots,Outfit Product,Outfit? Bonus);

    private static bool AvatarCraftLocked(JsonObject root,int slot) =>
        root["avatar_locks"] != null &&
        (root["avatar_locks"] is not JsonObject locks || locks.ContainsKey(slot.ToString()));

    private static long AvatarCraftRemaining(Outfit item,long now)
    {
        if (item.Period == 3) return 0;
        if (item.Period is not (1 or 2) || item.PurchasedAt<=0 || item.PurchasedAt>uint.MaxValue) return -1;
        long left=item.PurchasedAt+(item.Period==1 ? 7L : 30L)*86400-now;
        return left>0 && left<=int.MaxValue && now+left<uint.MaxValue ? left : -1;
    }

    // All three original dialogs use this transaction. Worn pieces must
    // be removed first. Use the selected slots only.
    internal AvatarCraftChange? CraftAvatar(CharRow row,int toolSlot,long toolItem,int[] slots,
        long[] items,int part,long outputItem,int ability,out string error)
    {
        error="物品、数量或位置有变动，请刷新后重新选择。";
        var tool=AvatarCraftCatalog.Tool(toolItem);
        if (tool==null || slots.Length!=tool.Need || slots.Length!=items.Length ||
            slots.Distinct().Count()!=slots.Length || !AllowedBagPosition(row,toolItem,toolSlot) ||
            toolSlot is <3 or >ushort.MaxValue) return null;

        var source=GetInventory(row).FirstOrDefault(i=>i.Slot==toolSlot);
        if (source.ItemId!=toolItem || source.Count is <=0 or >uint.MaxValue) return null;
        // PrepareBagRemoval validates inventory locks, duplicates, and the
        // exact item. It only edits a detached snapshot, never the save.
        var root=PrepareBagRemoval(row,new[] {(0u,toolSlot,toolItem,1L)},out var bag);
        if (root==null) { error="合成器或升级券已锁定、已过期或无法使用。";return null; }
        int last=LastAvatarSlot(row);
        var avatars=GetAvatarInventory(row);
        if (avatars.Select(i=>i.Slot).Distinct().Count()!=avatars.Count ||
            root["avatar_inventory"] is not JsonArray original || original.Count!=avatars.Count) return null;
        var tints=AvatarTints(row);
        long now=DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        var inputs=new List<(Outfit Item,AvatarCraftCatalog.Entry Entry)>();
        long remaining=0;
        for(int i=0;i<slots.Length;i++)
        {
            int slot=slots[i];
            var selected=avatars.FirstOrDefault(v=>v.Slot==slot);
            if (MayRewardsCN.PandaOutfit(selected.ItemId))
            { error="胖萌熊猫装扮和美味竹子武器装扮不能合成。";return null; }
            if (slot<0 || slot>last || selected.ItemId!=items[i] || selected.Count!=1 ||
                (ForestAvatarCards.Source(toolItem,row.Job,selected.ItemId) ??
                    (tool.Need>1 ? AvatarServices.Material(row.Job,selected.ItemId) : null)) is not {} entry ||
                selected.Ability is <0 or >ushort.MaxValue) return null;
            if (AvatarCraftLocked(root,slot))
            { error="选中的装扮已锁定。";return null; }
            if (tints.TryGetValue(slot,out var tint) && (tint==null || tint.Item!=selected.ItemId ||
                tint.Period!=selected.Period || tint.Started!=selected.PurchasedAt))
            { error="选中装扮与染色记录不一致，已保留所有物品。";return null; }
            long duration=AvatarCraftRemaining(selected,now);
            if (duration<0) { error="装扮已过期。";return null; }
            if (tool.Need!=2 && duration!=0)
            { error="此道具只能选择永久装扮。";return null; }
            if (i>0 && (duration==0)!=(remaining==0))
            { error="有期限和永久装扮不能混合合成。";return null; }
            remaining+=duration;
            inputs.Add((selected,entry));
        }
        if (remaining>int.MaxValue || now+remaining>=uint.MaxValue)
        { error="两件装扮的剩余时间之和超出可保存范围。";return null; }

        long result;
        long bonus=0;
        var first=inputs[0];
        if (tool.Need==1)
        {
            int grade=tool.Kind=="uniqueClone" ? 4 : 3;
            int productGrade=tool.Kind=="beastUpgrade" ? 4 : grade;
            // Combinable is only set on grades 1 and 2 for two-piece recipes.
            // Rare clone cards whitelist individual inputs and products below.
            part=first.Entry.Part;
            result=ForestAvatarCards.Supported(toolItem)
                ? ForestAvatarCards.Product(toolItem,first.Item.ItemId) : first.Entry.CloneItem;
            ability=first.Item.Ability;
            if (first.Entry.Grade!=grade || result==0 || AvatarCraftCatalog.Find(row.Job,result)?.Grade!=productGrade)
            { error="这张升级券不能转换所选款式。";return null; }
        }
        else
        {
            if (inputs.Any(v=>!v.Entry.Combinable))
            { error="材料必须是本职业可合成的普通或高级装扮。";return null; }
            if (tool.Need==2)
            {
                part=first.Entry.Part;
                if (part!=inputs[1].Entry.Part)
                { error="两件装扮的部位必须相同。";return null; }
            }
            else if (inputs.Any(v=>v.Entry.Grade!=2))
            { error="完美和梦想装扮合成器只能使用高级装扮。";return null; }
            if (AvatarCraftCatalog.For(row.Job,part) is not {} recipe)
            { error="请选择目标部位。";return null; }
            var choices=tool.Need==2 ? recipe.Standard : recipe.Abilities;
            if (ability==-1 && choices.Length>0) ability=choices[0];
            if (!choices.Contains(ability))
            { error="该款式不能选择这个属性。";return null; }
            if (tool.Need!=2)
            {
                result=recipe.Fixed;
                if (outputItem!=0 && outputItem!=result) return null;
            }
            else
            {
                if (outputItem!=0 && !recipe.Advanced.Any(v=>v.Item==outputItem))
                { error="请选择本职业、同部位的高级款式或随机款式。";return null; }
                result=outputItem!=0 ? outputItem : AvatarCraftCatalog.Draw(recipe.Advanced) ?? 0;
                int upper=inputs.Count(v=>v.Entry.Grade==2);
                int chance=AvatarCraftCatalog.RareChance(recipe,toolItem,upper);
                if (RandomNumberGenerator.GetInt32(10000)<chance)
                {
                    if (AvatarCraftCatalog.Draw(recipe.Rare) is not {} extra) return null;
                    bonus=extra;
                }
            }
        }

        bool Fits(long item,int grade) => AvatarCraftCatalog.Find(row.Job,item) is {} target &&
            target.Part==part && target.Grade==grade && AvatarOptionRules.CanWear(row,item,ability);
        int requiredGrade=tool.Kind=="beastUpgrade" ? 4 : tool.Need==1 ? first.Entry.Grade : tool.Need==2 ? 2 : 3;
        if (!Fits(result,requiredGrade) ||
            bonus!=0 && !Fits(bonus,3))
        { error="本职业没有对应的装扮或属性，已保留所有材料。";return null; }

        // All products occupy the now-free input positions. Even a full
        // bag can receive the base item and bonus in a two-piece recipe.
        // Model 2 is serialized everywhere as start + 30 days. Store its
        // equivalent origin so the end instant is exactly now + sum(left).
        int period=remaining==0 ? 3 : 2;
        long start=remaining==0 ? now : now+remaining-30L*86400;
        Outfit product=(slots[0],result,period,start,1,ability);
        Outfit? extraItem=bonus==0 ? null : (slots[1],bonus,period,start,1,ability);
        avatars.RemoveAll(i=>slots.Contains(i.Slot));
        foreach(int slot in slots) tints.Remove(slot);
        avatars.Add(product);
        if (extraItem is {} gift) avatars.Add(gift);
        var next=WriteReceivedItems(row,root.ToJsonString(),bag);
        if (next==null) return null;
        string state=WithAvatarInventory(PersistAvatarCapacity(next,last),avatars);
        state=WriteTints(state,tints);
        if (toolItem is 490026190 or 490026300 && SkillSwitchCN.Has(row))
        {
            var registration=SkillSwitchCN.Read(row);
            if (registration==null)
            { error="BUFF 强化登记已变化，请重新打开窗口。";return null; }
            // Only retarget this precise registered appearance. A stale
            // reference to a different occupant of the slot is not a match.
            bool Matches(SkillSwitchCN.Part p)=>p.List==1 && p.Slot==first.Item.Slot &&
                p.Item==first.Item.ItemId && p.Mark==first.Item.PurchasedAt &&
                p.Period==first.Item.Period && p.Ability==first.Item.Ability;
            if (registration.Parts.Any(Matches))
                state=SkillSwitchCN.Write(state,registration with {Parts=registration.Parts.Select(p=>
                    Matches(p) ? p with {Item=product.ItemId,Mark=product.PurchasedAt,
                        Period=product.Period,Ability=product.Ability} : p).ToArray()});
        }
        if (!GetAvatarInventory(row with {StateJson=state}).OrderBy(v=>v.Slot)
            .SequenceEqual(avatars.OrderBy(v=>v.Slot))) return null;
        // 只有实际合成多件装扮才计数。单件升级券不算装扮合成。
        var saved=CommitWithPassFact(row,41,slots.Length>=2 ? 1 : 0,()=>CommitCharacterState(row,state));
        if (saved==null) { error="角色物品状态已改变，请刷新后再操作。";return null; }
        error="";
        return new(saved,toolSlot,toolItem,source.Count-1,slots,product,extraItem);
    }
}
