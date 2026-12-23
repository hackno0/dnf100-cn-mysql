#nullable enable
using System;
using System.IO;
using System.Linq;
using System.Text.Json.Nodes;
using System.Threading.Tasks;

namespace FreshRoot;

public sealed partial class CharStore
{
    // 9650 is group zero's own per-character allowance of five. Keep the
    // 28 visible N706 columns and the old Gent counter byte-for-byte compatible.
    private const string DarkReceipt="dark_trace_special_reward";
    internal const int TraceRewards=5;

    private static int DarkUsed(CharRow row,int day)
    {
        if (!row.StateJson.Contains(DarkReceipt,StringComparison.Ordinal))return 0;
        var root=JsonNode.Parse(row.StateJson);
        if (root?[DarkReceipt] is not JsonArray {Count:2} pair ||
            pair[0] is not JsonValue stamp || !stamp.TryGetValue<int>(out var when) || when>day ||
            pair[1] is not JsonValue value || !value.TryGetValue<int>(out var count) ||
            count is <0 or >TraceRewards) return TraceRewards;
        return day==when ? count : 0;
    }

    private static byte TraceRemaining(CharRow row,DateTimeOffset now)
    {
        int day=DateOnly.FromDateTime(now.ToOffset(TimeSpan.FromHours(8)).DateTime.AddHours(-6)).DayNumber;
        return (byte)(TraceRewards-DarkUsed(row,day));
    }

    internal static AuctionEdit? PlanTraceReward(CharRow row,int day,int historyCount,int missionWeek,PrivilegeCard? privilege,
        Action<GiftCatalog.Reward[],bool> receipt)
    {
        int used=Math.Max(DarkUsed(row,day),Math.Min(historyCount,TraceRewards));
        if (used>=TraceRewards) return new(row,row);
        // CN dungeonspecialreward.etc: 9650 0 5 0, 490017326 0 1 10000 0 1.
        // 同一份特殊奖励次数，第 4 组礼遇材料与主奖励一起入包或进入待寄信队列。
        var root=PrepareWeeklyReward(row,490017326,privilege:privilege,receipt:receipt);
        if (root==null)return null;
        root[DarkReceipt]=new JsonArray(day,used+1);
        CreditWeeklyReceipt(root,DarkDimensionCN.Trace,missionWeek);
        return new(row,row with { StateJson=root.ToJsonString() });
    }
}

public sealed partial class GameServer
{
    private async Task PublishDarkResultAsync(Stream stream,GameSession s,CharRow previous)
    {
        if (s.DarkRun is not {} run || s.Selected is not {} row ||
            !s.SettlementPublished || row.Id!=run.Character || previous.Id!=row.Id) return;
        await PublishDarkWorldAsync(stream,s);
        if (run.Floor!=0)
        {
            if (run.StageMailed || run.VictoryMailed)
            {
                await AlarmMailboxAsync(row.Id);
                string boxes=run.StageMailed ? "阶段突破奖励礼盒 ×1" : "";
                if (run.VictoryMailed) boxes+=(boxes.Length>0 ? "、" : "")+"黑色魔物阻截成功礼盒 ×1";
                await ActivityFeedbackAsync(stream,s,$"庭院第{run.Floor}层 · {boxes} 已寄到邮箱");
            }
            else await ActivityTextAsync(stream,s,$"庭院第{run.Floor}层 · 已计入贡献，本周本层礼盒已寄过");
            return;
        }
        if (run.ChallengeNotice is {} notice)
            await ActivityTextAsync(stream,s,notice);
        else if (run.EliteClear(s))
            await ActivityTextAsync(stream,s,run.Fallen ? "本次队长曾倒下，无死亡挑战未计入。"
                : "精锐挑战要求队长不倒下并清完上下两路，已完成的档位不重复累计。");
        if (row!=previous)
        {
            await SendQuestInventoryChangesAsync(stream,s,previous,row);
            if (s.AcceptedQuests.Contains(6540u) &&
                CharStore.QuestRemaining(previous,6540)!=CharStore.QuestRemaining(row,6540))
                await SendAsync(stream,s,0,561,Packets.ActiveQuestList(s.AcceptedQuests,row),"elite-rescue-title561");
            if (row.StateJson.Contains(CharStore.WeeklyMailQueue,StringComparison.Ordinal))
                await FlushAradMailAsync(s);
            if (s.SpecialRewardEntry==s.DungeonEnteredAt && run.TraceReceipt is {} receipt &&
                s.Selected?.Id==row.Id && CurrentPlayer(s))
            {
                string where=!receipt.Queued ? "已放入材料栏" :
                    s.Selected.StateJson.Contains(CharStore.WeeklyMailQueue,StringComparison.Ordinal)
                    ? "背包不足，已保留待寄送" : "背包不足，已寄到邮箱";
                string items=string.Join("、",receipt.Items.GroupBy(i=>i.Item)
                    .Select(g=>$"{FestivalName(g.Key)} ×{g.Sum(i=>i.Count)}"));
                await ActivityFeedbackAsync(stream,s,$"黑色魔物的痕迹 · {items} {where}");
            }
            if (s.SpecialRewardEntry==s.DungeonEnteredAt && s.TracePrivilege==s.DungeonEnteredAt)
            {
                s.TracePrivilege=default;
                await PrivilegeRewardNoticeAsync(stream,s,PrivilegeCard.From(490707023),previous,row);
            }
        }
        else if (CurrentPlayer(s) && s.Selected?.Id==row.Id)
            await ActivityTextAsync(stream,s,$"黑色魔物的痕迹 · 本角色今日 {CharStore.TraceRewards} 次特殊奖励已用完，本次通关消耗 5 点御魔值。");
        if (s.Selected is {} current && current.Id==row.Id)
            await SendAsync(stream,s,0,1734,RewardCountsFor(current),"dark-special-remaining1734");
    }
}
