#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json.Nodes;
using System.Threading.Tasks;

namespace FreshRoot;

public sealed partial class GameServer
{
    private async Task DeliverLandMailAsync(GameSession s)
    {
        if(!CurrentPlayer(s) || s.Selected is not {} row ||
            !row.StateJson.Contains(CharStore.LandMail,StringComparison.Ordinal)) return;
        var auction=await EnsureAuctionStateAsync();
        bool sent=false;
        await _auctionLock.WaitAsync();
        try
        {
            if(s.Selected!=row || _store.FindCharacter(row.Id)?.StateJson!=row.StateJson ||
                JsonNode.Parse(row.StateJson)?[CharStore.LandMail] is not JsonObject pending) return;
            var confirmed=new List<string>();
            foreach(var (key,data) in pending)
            {
                if(!key.StartsWith("island:",StringComparison.Ordinal) || data is not JsonArray ids ||
                    ids.Count is <1 or >6) continue;
                var items=new List<int>();
                foreach(var node in ids)
                    if(node is JsonValue v && v.TryGetValue<int>(out var id) && LostLandCN.ChestNames.ContainsKey(id))
                        items.Add(id);
                if(items.Count!=ids.Count) continue;
                var contents=items.GroupBy(i=>i).Select(g=>((long)g.Key,(long)g.Count())).ToList();
                string unique=$"{row.AccountId}/{row.Id}/{key}";
                if(auction.StoryCardDeliveries.Add(unique))
                {
                    var mail=AppendAuctionMail(auction,row.Id,row.AccountId,"乔安·费雷诺","遗忘之地宝箱",
                        "开箱时背包空间不足，宝箱内的物品已随信寄出。请腾出空间再领取。",0,0,contents,deferSave:true);
                    if(!SaveAuctionState(auction))
                    {
                        auction.Mails.Remove(mail);
                        auction.StoryCardDeliveries.Remove(unique);
                        break;
                    }
                    sent=true;
                }
                confirmed.Add(key);
            }
            // A delivery marker saved alongside the mail survives a failed
            // character write. Finish the same delivery on the next refresh.
            if(confirmed.Count!=0 && _store.CloseLandMail(row,confirmed) is {} saved)
            {
                ApplyTicketRow(s,saved);
                foreach(string key in confirmed) auction.StoryCardDeliveries.Remove($"{row.AccountId}/{row.Id}/{key}");
            }
        }
        finally { _auctionLock.Release(); }
        if(sent) await AlarmMailboxAsync(row.Id);
    }

    private async Task<bool> PayLandChestsAsync(Stream stream,GameSession s,LostLandCN.Run land)
    {
        while(land.Due.Count!=0)
        {
            var chest=land.Due[0];
            if(!CurrentPlayer(s) || s.Selected is not {} before || s.Land!=land ||
                _store.PayLandChest(before,land,chest,out bool queued) is not {} saved)
            {
                if(CurrentPlayer(s)) await ActivityFeedbackAsync(stream,s,"遗忘之地 · 宝箱奖励未能保存，换房或回城时将按本次结果重试。");
                return false;
            }
            land.Due.RemoveAt(0);
            ApplyTicketRow(s,saved);
            string destination;
            if(queued)
            {
                await DeliverLandMailAsync(s);
                string key=$"island:{land.Entry:N}:{chest.Receipt}";
                destination=s.Selected!.StateJson.Contains(key,StringComparison.Ordinal) ?
                    "背包已满，已保留寄送记录，回城或重登续寄" : "背包已满，已寄往本角色邮箱";
            }
            else
            {
                await SendQuestInventoryChangesAsync(stream,s,before,saved);
                if(s.AcceptedQuests.Contains(13613u) && chest.Items.Contains(10092844))
                    await SendAsync(stream,s,0,561,Packets.ActiveQuestList(QuestCatalog.EffectiveAccepted(saved,s.AcceptedQuests),saved),"land-chest561");
                destination="已放入本角色背包";
            }
            await ActivityFeedbackAsync(stream,s,$"遗忘之地宝箱 · {chest.Describe()}。{destination}。");
        }
        return true;
    }

    private async Task LandChestAsync(Stream stream,GameSession s,byte[] body)
    {
        if(s.Land is not {} land || !CurrentPlayer(s) || s.Selected is not {} row ||
            !CharStore.HasLandEntry(row,land) || !land.OpenChest(s,body)) return;
        await PayLandChestsAsync(stream,s,land);
    }
}
