#nullable enable
using System;
using System.Collections.Generic;
using System.Data.Common;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace FreshRoot;

public sealed partial class CharStore
{
    private const string CollectKey="collect_box";
    private sealed record PersonalBoxes(byte Selected,int[] Items);
    internal sealed record BoxView(byte Selected,IReadOnlySet<int> Items)
    {
        internal CollectBoxCN.Bonus Current => CollectBoxCN.Benefits(Selected,Items);
        internal int[] Group(byte group) => CollectBoxCN.Ordered(group,Items);
    }

    // Caller holds _gate. A selection belongs to this character. Only the
    // account-bound themes whose own CN text shares the benefit use account
    // storage. Do not migrate or return older entries just because time passed.
    private BoxView? ReadCollectBoxes(CharRow row)
    {
        var personal=new PersonalBoxes(CollectBoxCN.Default,[]);
        try
        {
            using var doc=JsonDocument.Parse(row.StateJson);
            if (doc.RootElement.TryGetProperty(CollectKey,out var data))
                personal=data.Deserialize<PersonalBoxes>();
        }
        catch (JsonException) { return null; }
        if (personal?.Items==null || !CollectBoxCN.Valid(personal.Selected)) return null;
        var items=new HashSet<int>();
        foreach (int item in personal.Items)
            if (CollectBoxCN.Group(item) is 0 or >=10 || !items.Add(item)) return null;
        if (_file.SharedCollectBoxes!=null && _file.SharedCollectBoxes.TryGetValue(row.AccountId,out var shared))
        {
            if (shared==null) return null;
            foreach (int item in shared)
                if (!CollectBoxCN.Shared(CollectBoxCN.Group(item)) || !items.Add(item)) return null;
        }
        return new(personal.Selected,items);
    }

    internal BoxView? CollectBoxes(CharRow row)
    {
        lock (_gate)
        {
            var current=_file.Characters.Find(c=>c.Id==row.Id && c.AccountId==row.AccountId);
            return current==null ? null : ReadCollectBoxes(current);
        }
    }

    internal int EquippedFame(CharRow row,out bool missing)
    {
        int equipment=AradRoster.GrowthFame(row,out missing);
        var view=CollectBoxes(row);
        if (view==null) missing=true;
        return equipment+(view?.Current.Fame ?? 0);
    }

    internal sealed record BoxChange(CharRow Row,BoxView View);
    internal BoxChange? ChangeCollectBox(CharRow expected,ushort op,byte group,int slot,int item,out string reason)
    {
        reason="收集箱状态已变化，请重新打开。";
        if (PostgresUp || !CollectBoxCN.Valid(group) || op is not (1015 or 1016 or 1017)) return null;
        lock (_gate)
        {
            int at=_file.Characters.FindIndex(c=>c.Id==expected.Id && c.AccountId==expected.AccountId);
            if (at<0 || _file.Characters[at]!=expected || ReadCollectBoxes(expected) is not {} current)
                return null;
            if (op==1015 && group==current.Selected) return new(expected,current);
            var contents=new HashSet<int>(current.Items);
            string state=expected.StateJson;
            if (op!=1015)
            {
                if (group!=current.Selected || CollectBoxCN.Group(item)!=group)
                {
                    reason="请先选中对应收集箱，并使用该格指定的宝珠或卡片。";
                    return null;
                }
                if (op==1016)
                {
                    if (!contents.Add(item)) { reason="这一格已有该物品，没有重复放入。"; return null; }
                    if (!AllowedBagPosition(expected,item,slot) || LockedInBag(expected,slot))
                    {
                        reason="原物品不在可用背包格，或已锁定，请核对后重试。";
                        return null;
                    }
                    var removed=PrepareBagRemoval(expected,[(0u,slot,(long)item,1L)],out var bag);
                    if (removed==null || bag.Select(i=>i.Slot).Distinct().Count()!=bag.Count) return null;
                    state=WithInventory(removed.ToJsonString(),bag);
                    if (!GetInventory(expected with {StateJson=state}).OrderBy(i=>i.Slot)
                        .SequenceEqual(bag.OrderBy(i=>i.Slot))) return null;
                }
                else
                {
                    if (!contents.Remove(item)) { reason="收集箱中没有这件物品，请刷新后再取。"; return null; }
                    var bag=GetInventory(expected);
                    if (!PlaceInBag(expected,bag,item,1,out _) ||
                        WriteReceivedItems(expected,state,bag) is not {} updated)
                    {
                        reason=CollectBoxCN.IsCard(group) ? "请在副职业栏留出可用位置，卡片仍在收集箱中。" :
                            "请在消耗品栏留出可用位置，宝珠仍在收集箱中。";
                        return null;
                    }
                    state=updated;
                }
            }

            var root=JsonNode.Parse(state)!.AsObject();
            if (group!=current.Selected || !CollectBoxCN.Shared(group))
                root[CollectKey]=JsonSerializer.SerializeToNode(new PersonalBoxes(group,
                    contents.Where(i=>!CollectBoxCN.Shared(CollectBoxCN.Group(i))).Order().ToArray()));
            var saved=expected with {StateJson=DropMissingSwitchItems(expected,root.ToJsonString())};
            var staged=_file.StageRoster();
            staged.Characters[at]=saved;
            if (op!=1015 && CollectBoxCN.Shared(group))
            {
                staged.SharedCollectBoxes=_file.SharedCollectBoxes==null ? new() : new(_file.SharedCollectBoxes);
                var shared=contents.Where(i=>CollectBoxCN.Shared(CollectBoxCN.Group(i))).Order().ToArray();
                if (shared.Length==0) staged.SharedCollectBoxes.Remove(expected.AccountId);
                else staged.SharedCollectBoxes[expected.AccountId]=shared;
            }
            try { SaveFile(staged); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException or DbException)
            {
                reason="本次未能保存，物品未移动，请稍后重试。";
                return null;
            }
            return new(saved,new(group,contents));
        }
    }
}
