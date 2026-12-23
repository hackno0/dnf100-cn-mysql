using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;

namespace FreshRoot;

internal static partial class LevelStory
{
    // CN100 proximity around the target NPC includes 40 extra units
    // on each axis. Floor rectangles have their own edge convention.
    private const int NpcPadding = 40;
    internal static bool AtDestination(GameSession s, uint quest) =>
        Destinations.Any(d => d.Quest == quest && d.Town == s.Town && d.Area == s.Area
            && Math.Abs((int)s.X - d.X) <= d.XRange + NpcPadding
            && Math.Abs((int)s.Y - d.Y) <= d.YRange + NpcPadding);

    // The past-quest button skips rewards. Keep only the quest-only tokens
    // still owed to a later step. Never issue ordinary gear, gold or XP here.
    internal static List<(long Item, long Count)> CarryForward(CharRow row,
        HashSet<uint> after, HashSet<uint> skipped)
    {
        var result = new List<(long,long)>();
        var bag = CharStore.GetInventory(row);
        foreach (var token in Transfers.GroupBy(x=>x.Item))
        {
            int earned = token.Where(x => skipped.Contains(x.Quest)).Sum(x => x.Amount);
            if (earned <= 0) continue;
            int due = token.Where(x=>after.Contains(x.Quest)).Sum(x=>x.Amount);
            long held = bag.Where(i=>i.ItemId==token.Key).Sum(i=>i.Count);
            long add = Math.Min(earned,due-held);
            if (add > 0) result.Add((token.Key,add));
        }
        // 12121 unlocks the permanent boarding item. 12122 and subsequent
        // access to the airship both rely on it. Skipping cannot give a second.
        if (skipped.Contains(12121u) && !bag.Any(i=>i.ItemId==CharStore.AirshipItem))
            result.Add((CharStore.AirshipItem,1));
        return result;
    }
}

public sealed partial class GameServer
{
    // Retry one already-earned child when the player revisits its parent.
    // Do not synthesize conversations, quest materials, cinematics or kills.
    private async Task<bool> ResumeStoryEventAsync(Stream stream,GameSession s,uint parent,bool refresh=true)
    {
        if (s.Phase!="Town" || !CurrentPlayer(s) || !s.AcceptedQuests.Contains(parent) ||
            !EpicQuests.NeedsAllSteps(parent) || s.Selected is not {} row) return false;
        var done=CharStore.GetCompletedQuests(row);
        uint step=EpicQuests.NextStep(parent,done);
        if (!LevelStory.EventStep(step) || EpicQuests.ParentOf(step)!=parent ||
            !s.AcceptedQuests.Contains(step) || done.Contains(parent) ||
            !QuestCatalog.CharacterEligible(row,parent) || !QuestCatalog.RequirementsMet(row,parent) ||
            !QuestCatalog.CharacterEligible(row,step) || CharStore.QuestRemaining(row,step)!=0)
            return false;
        if (!await FinishStoryEventAsync(stream,s,step)) return false;
        if (refresh) await SendAsync(stream,s,0,561,Packets.ActiveQuestList(
            QuestCatalog.EffectiveAccepted(s.Selected,s.AcceptedQuests),s.Selected),"story-resumed561");
        return true;
    }

    // The client has no turn-in NPC for these substeps. Require a finished
    // objective first. A missing token or full bag keeps the step active.
    private async Task<bool> FinishStoryEventAsync(Stream stream,GameSession s,uint step)
    {
        if (!LevelStory.EventStep(step) || s.Selected == null || !s.AcceptedQuests.Contains(step)
            || !s.AcceptedQuests.Contains(EpicQuests.ParentOf(step))
            || CharStore.QuestRemaining(s.Selected,step) != 0) return false;
        var before = s.Selected;
        var done = _store.FinishRegularQuest(before,step,ushort.MaxValue);
        if (done == null)
        {
            if (CurrentPlayer(s) && s.Selected==before)
                await ActivityFeedbackAsync(stream,s,"剧情步骤尚未保存，请检查背包空位和材料锁定，再回城重新提交本段任务。");
            return false;
        }
        ApplyTicketRow(s,done.Row);
        await SendQuestInventoryChangesAsync(stream,s,before,done.Row);
        await SendAsync(stream,s,0,342,QuestCatalog.Completed(done.Row),"story-event342",compressed:true);
        await SendAsync(stream,s,0,21,Packets.QuestList(done.Row.Level,QuestCatalog.Available(done.Row,Activities)),"story-event21");
        return true;
    }
}
