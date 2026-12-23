using System.Linq;

namespace FreshRoot;

internal static partial class LevelStory
{
    // These three [sub] tasks have no separate turn-in NPC. Combat saves
    // their kill counts before it commits the item and the next step.
    internal static uint PendingHunt(CharRow row, uint parent)
    {
        uint step = parent switch { 3458 => 3472u, 3640 => 3687u, 3748 => 3767u, _ => 0u };
        if (step == 0 || row == null || !EventStep(step) || !EpicQuests.IsHunt(step)
            || EpicQuests.ParentOf(step) != parent) return 0;

        var active = CharStore.GetAcceptedQuests(row);
        if (!active.Contains(parent) || !active.Contains(step)) return 0;
        var done = CharStore.GetCompletedQuests(row);
        if (done.Contains(parent) || done.Contains(step) || EpicQuests.NextStep(parent,done) != step
            || !QuestCatalog.CharacterEligible(row,parent) || !QuestCatalog.RequirementsMet(row,parent)
            || !QuestCatalog.CharacterEligible(row,step)) return 0;

        return EpicQuests.HuntRemaining(row,step) == 0 ? step : 0;
    }
}

public sealed partial class CharStore
{
    // Retry only an already earned event. Never infer kills from the room,
    // the presence of a quest item or the level of a returning character.
    internal CharRow ResumeStoryHuntEvents(CharRow row)
    {
        foreach (uint parent in GetAcceptedQuests(row).Distinct())
        {
            uint step = LevelStory.PendingHunt(row,parent);
            if (step == 0) continue;
            var result = FinishRegularQuest(row,step,ushort.MaxValue);
            // No space, or a stale revision. Keep the saved counts intact.
            if (result == null) break;
            row = result.Row;
        }
        return row;
    }
}
