#nullable enable
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json.Nodes;
using System.Threading.Tasks;

namespace FreshRoot;

public sealed partial class CharStore
{
    internal const string StoryMailQueue = "pending_story_card_mail";

    // Story and Hope equipment retain their scalar format. A Daybreak stack
    // keeps the exact original count, never a newly rolled quantity.
    internal CharRow? ReserveStoryCardMail(CharRow row, string key, uint item, int gold, uint count = 1)
    {
        bool hope = OperationHope.IsFragmentReward(item,count);
        bool stacked = hope || DaybreakCard.Valid(item,count);
        if (!key.StartsWith("card:",StringComparison.Ordinal) ||
            (!stacked && (count != 1 || EquipmentMetadata.WornSlot(item) is < 11 or > 23)) ||
            gold < 0 || gold > int.MaxValue-GetGold(row)) return null;
        var root = JsonNode.Parse(row.StateJson)!.AsObject();
        var privilege=hope ? HopePrivilege(root,key) : null;
        var inv = GetInventory(row);
        var used = inv.Select(i=>i.Slot).ToHashSet();
        if (used.Count != inv.Count) return null;
        if (stacked)
        {
            // Check the actual material or consumable tab, including partially
            // filled stacks. PlaceInBag only builds a local inventory plan.
            if (PlaceInBag(row,inv,item,count,out _) && (privilege==null ||
                PlaceInBag(row,inv,privilege.Item,privilege.Count,out _))) return null;
        }
        else
        {
            for (int slot=9; slot<=40+GetExpansionExtraSlots(row); ++slot)
                if (!used.Contains(slot) && !LockedForCraft(root,slot)) return null;
        }
        var done = (root["dungeon_reward_receipts"] ??= new JsonObject()).AsObject();
        if (done.ContainsKey(key)) return null;
        var pending = (root[StoryMailQueue] ??= new JsonObject()).AsObject();
        if (pending.ContainsKey(key) || !ConsumeHopeCard(root,key,item,gold,count) ||
            !ConsumeStoryCard(root,key,item,gold,count)) return null;
        done[key] = true;
        if (hope)
        {
            var contents=OperationHope.FragmentMail(count);
            if (privilege!=null) contents["privilege"]=true;
            pending[key]=contents;
        }
        else if (stacked) pending[key] = DaybreakCard.Stack(item,count);
        else pending[key] = item;
        root["gold"] = GetGold(row)+gold;
        return CommitDungeonGold(row,root.ToJsonString(),gold);
    }

    internal CharRow? ConfirmStoryCardMail(CharRow row, IEnumerable<string> keys)
    {
        var root = JsonNode.Parse(row.StateJson)!.AsObject();
        if (root[StoryMailQueue] is not JsonObject pending) return null;
        foreach (string key in keys) pending.Remove(key);
        if (pending.Count == 0) root.Remove(StoryMailQueue);
        return CommitCharacterState(row,root.ToJsonString());
    }
}

public sealed partial class GameServer
{
    private async Task DeliverStoryCardMailAsync(GameSession s)
    {
        var row=s.Selected;
        if (row==null || row.AccountId!=s.Account ||
            !row.StateJson.Contains(CharStore.StoryMailQueue,StringComparison.Ordinal)) return;
        var auction=await EnsureAuctionStateAsync();
        bool sent=false;
        await _auctionLock.WaitAsync();
        try
        {
            // A second notification may see an older session snapshot.
            if (s.Selected!=row || _store.FindCharacter(row.Id)?.StateJson!=row.StateJson) return;
            var root=JsonNode.Parse(row.StateJson)!;
            if (root[CharStore.StoryMailQueue] is not JsonObject pending) return;
            var confirmed=new Dictionary<string,string>();
            foreach (var (key,value) in pending)
            {
                if (!key.StartsWith("card:",StringComparison.Ordinal) ||
                    root["dungeon_reward_receipts"]?[key]?.GetValue<bool>()!=true) continue;
                bool stacked = DaybreakCard.Read(value,out var item,out var count);
                bool hope = !stacked && OperationHope.ReadFragmentMail(value,out item,out count);
                bool luke=key.StartsWith("card:luke:",StringComparison.Ordinal) &&
                    value is JsonObject entryBox && entryBox["luke_box"] is JsonValue box &&
                    box.TryGetValue(out item) && LukeNormal.Box(item);
                if (luke) count=1;
                if (!stacked && !hope && !luke)
                {
                    if (value is not JsonValue entry || !entry.TryGetValue(out item) ||
                        EquipmentMetadata.WornSlot(item) is < 11 or > 23) continue;
                    count = 1;
                }
                string unique=$"{row.AccountId}/{row.Id}/{key}";
                if (auction.StoryCardDeliveries.Add(unique))
                {
                    var contents=new List<(long,long)>{(item,count)};
                    if (hope && value?["privilege"] is JsonValue flag && flag.TryGetValue<bool>(out var extra) && extra)
                        contents.Add((10307438,10));
                    var mail=AppendAuctionMail(auction,row.Id,row.AccountId,"赛丽亚","地下城通关奖励",
                        contents.Count==2 ? "代号希望的翻牌奖励和优享礼遇额外奖励黑暗之眼灵能碎片 10 个已一起寄到邮箱。" :
                        hope ? "背包空间不足，代号希望的明亮的黑暗之眼碎片已寄到邮箱。请腾出空间后领取。" :
                        luke ? "背包空间不足，卢克讨伐战的通关礼盒已寄到邮箱。请腾出空间后领取。" :
                        stacked ? "背包空间不足，黎明裂缝的翻牌奖励已寄到邮箱。请腾出空间后领取。" :
                        "装备栏已满，通关翻牌获得的装备已寄到邮箱。请腾出空间后领取。",
                        0,0,contents,deferSave:true);
                    if (!SaveAuctionState(auction))
                    {
                        auction.Mails.Remove(mail);
                        auction.StoryCardDeliveries.Remove(unique);
                        break;
                    }
                    sent=true;
                }
                confirmed[key]=unique;
            }
            // A failed character write leaves the marker in the same file
            // as the mail. The next town visit can finish without mailing twice.
            if (confirmed.Count>0 && _store.ConfirmStoryCardMail(row,confirmed.Keys) is {} saved)
            {
                ApplyTicketRow(s,saved);
                foreach (var unique in confirmed.Values) auction.StoryCardDeliveries.Remove(unique);
            }
        }
        finally { _auctionLock.Release(); }
        if (sent) await AlarmMailboxAsync(row.Id);
    }
}
