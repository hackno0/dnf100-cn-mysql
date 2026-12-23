#nullable enable
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading.Tasks;

namespace FreshRoot;

public sealed partial class CharStore
{
    internal const string AradMailQueue = "pending_arad_conquest_mail";

    internal static bool AradAttachments(Dictionary<int,int> items) =>
        AradCampaignData.Raids.Any(raid =>
            (items.Count==3 || (items.Count==4 && AradCampaign.CanShowSoryun(raid) &&
             items.GetValueOrDefault(AradCampaign.SoryunReward)==1)) &&
            items.GetValueOrDefault(raid.Reward)==raid.Quantity &&
            items.GetValueOrDefault(raid.Ruby)==raid.Rubies &&
            items.GetValueOrDefault(raid.Box)==1);

    // Return just the plan. The caller commits the pending delivery together
    // with the account's conquest claim, including its weekly usage.
    internal static string? QueueAradMail(string player,Dictionary<int,int> items)
    {
        if (!AradAttachments(items) || JsonNode.Parse(player) is not JsonObject root) return null;
        if ((root[AradMailQueue] ??= new JsonObject()) is not JsonObject pending) return null;
        pending.Add(Guid.NewGuid().ToString("N"),JsonSerializer.SerializeToNode(items));
        return root.ToJsonString();
    }

    internal CharRow? ConfirmAradMail(CharRow row,IEnumerable<string> keys,string queue)
    {
        var root=JsonNode.Parse(row.StateJson)!.AsObject();
        if (root[queue] is not JsonObject pending) return null;
        foreach (string key in keys) pending.Remove(key);
        if (pending.Count==0) root.Remove(queue);
        return CommitCharacterState(row,root.ToJsonString());
    }
}

public sealed partial class GameServer
{
    private async Task FlushAradMailAsync(GameSession s)
    {
        await FlushAdventureQueueAsync(s,CharStore.AradMailQueue);
        await FlushAdventureQueueAsync(s,CharStore.WeeklyMailQueue);
        await FlushAdventureQueueAsync(s,TitleBook.MailQueue);
    }

    private async Task FlushAdventureQueueAsync(GameSession s,string queue)
    {
        bool weekly = queue==CharStore.WeeklyMailQueue;
        bool section = queue==TitleBook.MailQueue;
        if (!weekly && !section && queue!=CharStore.AradMailQueue) return;
        var row=s.Selected;
        if (row==null || row.AccountId!=s.Account ||
            !row.StateJson.Contains(queue,StringComparison.Ordinal)) return;
        var auction=await EnsureAuctionStateAsync();
        bool sent=false;
        await _auctionLock.WaitAsync();
        try
        {
            if (s.Selected!=row || _store.FindCharacter(row.Id)?.StateJson!=row.StateJson) return;
            if (JsonNode.Parse(row.StateJson)?[queue] is not JsonObject pending) return;
            var confirmed=new Dictionary<string,string>();
            foreach (var (key,value) in pending)
            {
                if (!Guid.TryParseExact(key,"N",out _) || value is not JsonObject attachments) continue;
                Dictionary<int,int>? items;
                try { items=attachments.Deserialize<Dictionary<int,int>>(); }
                catch (JsonException) { continue; }
                if (items==null) continue;
                var page=section ? TitleBook.PendingSection(row,key,items) : null;
                if (section && page==null) continue;
                if (weekly && (items.Count is <1 or >5 || items.Any(p=>p.Key<=0 || p.Value<=0))) continue;
                if (!section && !weekly && !CharStore.AradAttachments(items)) continue;

                // Share the existing persisted delivery ledger with story cards.
                // A failed character write can retry without creating a second mail.
                string unique=$"{(section ? "title" : weekly ? "weekly" : "arad")}/{row.AccountId}/{row.Id}/{key}";
                if (!auction.StoryCardDeliveries.Contains(unique))
                {
                    bool hidden=!section && !weekly && items.ContainsKey(AradCampaign.SoryunReward);
                    var mail=AppendAuctionMail(auction,row.Id,row.AccountId,page?.Sender ?? "冒险团",
                        page?.Subject ?? (weekly ? "地下城特殊奖励" : hidden ? "疯魔索伦讨伐奖励" : "阿拉德冒险讨伐奖励"),
                        page?.Body ?? (weekly ? "背包内没有足够的空间，请查收本次通关的特殊奖励。" : "讨伐成功！请领取本次讨伐获得的奖励。"),0,0,
                        items.Select(p=>((long)p.Key,(long)p.Value)).ToList(),deferSave:true);
                    auction.StoryCardDeliveries.Add(unique);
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
            if (confirmed.Count>0 && _store.ConfirmAradMail(row,confirmed.Keys,queue) is { } saved)
            {
                ApplyTicketRow(s,saved);
                foreach (var unique in confirmed.Values) auction.StoryCardDeliveries.Remove(unique);
            }
        }
        finally { _auctionLock.Release(); }
        if (sent) await AlarmMailboxAsync(row.Id);
    }
}
