using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;

namespace FreshRoot;

public static partial class QuestCatalog
{
    private sealed record Quest(uint Id, int Min, int Max, string Job, string Grade,
        uint[] Previous, uint[] Excluded, int Grow = -1, int Stage = -1, int Chain = 0,
        int[][] Targets = null, int[][] NonTargets = null, uint[][] OtherPrevious = null,
        uint AnswerParent = 0, int EquipSlotBit = 0, int Awakening = 0,
        bool OnAccept = false, bool AccountWide = false, ushort Event = 0,
        bool EventOnly = false, uint BookItem = 0);
    private static readonly string[] Jobs={"swordman","fighter","gunner","mage","priest","at gunner","thief","at fighter","at mage","demonic swordman","creator mage","at swordman","knight","demonic lancer","at priest","gun blader"};
    private static readonly Lazy<Quest[]> Quests=new(()=>{
        var asm=typeof(QuestCatalog).Assembly;using var input=asm.GetManifestResourceStream(asm.GetManifestResourceNames().Single(n=>n.EndsWith(".quest-catalog.json")||n=="quest-catalog.json"))!;
        var main=JsonSerializer.Deserialize<Quest[]>(input)!;
        // DIAG blade-song-quests: 合并刃影专属任务目录（blade-quest-catalog.json，
        // 12450-12461 剧情链 + 12443-12446 指引；12486-12497 无原文不进目录）。
        // 主目录已有的 ID 以主目录为准，不覆盖。
        var known=main.Select(q=>q.Id).ToHashSet();
        var blade=BladeSongRestrictions.QuestEntries.Where(e=>!known.Contains(e.Id))
            .Select(e=>new Quest(e.Id,e.Min,e.Max,e.Job,e.Grade,e.Previous,Array.Empty<uint>(),e.Grow,-1,0,Array.Empty<int[]>(),Array.Empty<int[]>()));
        var neo=NeoDimensionCN.Quests.Where(id=>!known.Contains(id))
            .Select(id=>new Quest(id,100,10000,"`[all]`","`[special]`",
                id==8891 ? [] : [id-1],[],Targets:[],NonTargets:[],AccountWide:true,Event:NeoDimensionCN.Event));
        return main.Concat(blade).Concat(neo).ToArray();
    });
    internal static void PrepareIndex() => _ = ById.Value;

    private static readonly Lazy<Dictionary<uint, Quest>> ById = new(() => Quests.Value.ToDictionary(q => q.Id));
    private static readonly Lazy<Dictionary<long, Quest>> Books = new(() => Quests.Value
        .Where(q => q.BookItem != 0).ToDictionary(q => (long)q.BookItem));
    internal static uint StoryQuest(long item, int level) =>
        Books.Value.TryGetValue(item, out var q) && level >= q.Min && level <= q.Max ? q.Id : 0;
    internal static bool IsStoryItem(long item) => Books.Value.ContainsKey(item);
    internal static bool IsStoryQuest(uint id) => ById.Value.TryGetValue(id, out var q) && q.BookItem != 0;
    // 仅用于活动的单人主线目标。物品故事、普通支线和活动任务都不作为替代图。
    internal static bool ActiveCampaign(CharRow row,IReadOnlyList<uint> accepted,uint id)
    {
        if (id==0 || !ById.Value.TryGetValue(id,out var q) || q.Event!=0 || q.EventOnly ||
            q.BookItem!=0 || row.Level<q.Min || row.Level>q.Max) return false;
        uint parent=EpicQuests.ParentOf(id);
        if (q.Grade!="`[epic]`" && !(q.Grade=="`[sub]`" && parent!=0 &&
            ById.Value.TryGetValue(parent,out var main) && main.Grade=="`[epic]`" &&
            main.Event==0 && !main.EventOnly)) return false;
        return EffectiveAccepted(row,accepted).Contains(id);
    }
    internal static bool IsAutoMission(uint id) =>
        ById.Value.GetValueOrDefault(id)?.Grade == "`[automission]`";
    internal static int EquipSlotBit(uint id) => ById.Value.GetValueOrDefault(id)?.EquipSlotBit ?? 0;
    internal static int Awakening(uint id) => ById.Value.GetValueOrDefault(id)?.Awakening ?? 0;
    internal static bool ReadyOnAccept(uint id) => ById.Value.GetValueOrDefault(id)?.OnAccept == true;
    internal static bool DailyGrade(uint id) =>
        ById.Value.GetValueOrDefault(id)?.Grade is "`[daily]`" or "`[daily mission]`" or "`[auto daily mission]`";
    internal static bool Shared(uint id) => WorldTreeStory.Handles(id) || GrowthCommand.IsQuest(id)
        || ById.Value.GetValueOrDefault(id)?.AccountWide == true;

    // Channel eligibility and a quest receipt are different things. Neither
    // level 95 (8672/8935) nor level 100 (12312/12422) completes dialogue.
    public static List<uint> EffectiveCompleted(CharRow row)
    {
        var list = CharStore.GetCompletedQuests(row);
        // Older saves predate [casecade clear]. Only the invisible scene
        // switches follow the completed main quest, without another payout.
        foreach (uint id in new uint[] { 6211, 6308, 6352 })
        {
            uint flag = LevelStory.SceneFlag(id);
            if (list.Contains(id) && flag != 0 && !list.Contains(flag)) list.Add(flag);
        }
        IncludeLucilleClosures(list);
        return list;
    }

    // CN100 [casecade clear] in the two Black Purgatory branches.
    // 12372 and 12373 have no item reward. Leave the direct 12374
    // conversation (unique item 10318029) intact pending its payout rule.
    internal static void IncludeLucilleClosures(List<uint> completed)
    {
        bool ordinary = completed.Contains(12384u);
        if (!ordinary && !completed.Contains(12401u)) return;
        if (!completed.Contains(12372u)) completed.Add(12372u);
        if (ordinary && !completed.Contains(12373u)) completed.Add(12373u);
    }

    // Effective accepted quest ids for SENDING to the client.
    public static IReadOnlyList<uint> EffectiveAccepted(CharRow? row, IReadOnlyList<uint> accepted,
        bool retainUnequippedPet = false)
    {
        var completed=row==null?new HashSet<uint>():EffectiveCompleted(row).ToHashSet();
        var active=accepted.ToHashSet();
        return accepted.Where(id=>!completed.Contains(id) && EpicQuests.CanUseStep(id,active,completed)
            && (row==null || (retainUnequippedPet && PetProgress.Steps.ContainsKey(id)) ||
                CharacterEligible(row,id))).Distinct().ToArray();
    }
    public static bool CharacterEligible(CharRow row,uint id)
    {
        // DIAG blade-song-quests: 专属任务只有活动角色可接；12486-12497 无 PVF 原文，
        // 条件没查到，一律不可接（不猜等级/前置）。
        if(BladeSongRestrictions.IsUnmappedBladeQuest(id))return false;
        if(BladeSongRestrictions.IsBladeQuest(id)&&!BladeSongRestrictions.IsBladeSongChar(row))return false;
        return !ById.Value.TryGetValue(id, out var q) || CharacterEligible(row, q, CharStore.GetGrowType(row));
    }
    // CN100 Northmyre episode 28: all 79 alternatives follow 3356, end
    // at room 53546 of dungeon 7123 and lead to 3427. None are a ticket.
    internal static bool NorthmyreChoice(uint id) => id is >=3357 and <=3424
        or >=6875 and <=6879 or 7102 or 7103 or 12462 or 12463 or 12498 or 12499;

    private static bool NorthmyreEligible(CharRow row, Quest q, int branch, int stage, string job)
    {
        if (q.Grow >= 0 && q.Grow != branch || q.Job != "" && q.Job != job) return false;
        if (q.Chain == 2)
        {
            // Keep the exact map objective already accepted before a ticket.
            // The two late fifth branches have a visible script and a hidden
            // duplicate, and no stage-one target in their class-wide script.
            if (q.Id is 12462 or 12499) return true;
            if (stage == 0 && q.Id is not (12463 or 12498)) return true;
            return CharStore.GetAcceptedQuests(row).Contains(q.Id);
        }
        // Class-wide post-awakening scripts explicitly list stage 1. Later
        // awakenings retain it. Independent jobs use wildcard stage instead.
        return q.Targets.Any(t => t.Length == 3 && t[0] == row.Job &&
            (t[1] == branch && (t[2] == -1 || t[2] == Math.Min(1,stage))
             || t[1] == 0 && t[2] == -1 && CharStore.GetAcceptedQuests(row).Contains(q.Id)));
    }

    private static bool CharacterEligible(CharRow row, Quest q, int grow)
    {
        int branch=grow&15,stage=grow>>4;
        string job=row.Job>=0&&row.Job<Jobs.Length?"`["+Jobs[row.Job]+"]`":"";
        // The nine OP Hope objectives have no individual [pre required quest].
        // They belong to the 8523 area list unlocked by Operation_open (6170).
        if(q.Id is >=6171 and <=6179 && !CharStore.HopeUnlocked(row))return false;
        // Same local Lv35 duel roster as the playable NPC match (4742).
        if (q.Id is >=6592 and <=6594 && !CharacterEligible(row,4742)) return false;
        if (NorthmyreChoice(q.Id)) return NorthmyreEligible(row,q,branch,stage,job);
        bool Target(int[] t)=>t.Length==3&&(t[0]<0||t[0]==row.Job)&&(t[1]<0||t[1]==branch)&&(t[2]<0||t[2]==stage);
        return (q.Job==""||q.Job=="`[all]`"||q.Job==job)&&(q.Grow<0||q.Grow==branch)
            &&(q.Chain switch {
                10 => PetProgress.Eligible(row,q.Id),
                20 => ExpertJobs.Eligible(row,q.Id),
                _ => q.Chain<2 || q.Chain-2==stage
            })
            &&(q.Targets==null||q.Targets.Length==0||q.Targets.Any(Target))
            &&!(q.NonTargets??Array.Empty<int[]>()).Any(Target);
    }

    // Each CN100 [pre required quest] block is one complete route. IDs inside
    // a block are required together. Mixing parts from two routes is invalid.
    private static bool RequirementsMet(Quest q, HashSet<uint> completed)
    {
        if (q.Grade == "`[title]`" && !TitleBook.HistoryAllows(q.Id,completed)) return false;
        // CN100 Elvengard: [condition quest hide] 3156 on 4873 and 4875.
        // Only gates new offers. Existing accepted entries keep their progress.
        if (q.Id is 4873 or 4875 && completed.Contains(3156u)) return false;
        if (q.AnswerParent != 0 && !completed.Contains(q.AnswerParent)) return false;
        if (q.Excluded.Any(completed.Contains) ||
            (NorthmyreChoice(q.Id) && completed.Any(NorthmyreChoice))) return false;
        return q.Previous.All(completed.Contains)
            || (q.OtherPrevious?.Any(group => group.Length != 0 && group.All(completed.Contains)) ?? false);
    }

    internal static bool RequirementsMet(CharRow row, uint id) =>
        !ById.Value.TryGetValue(id, out var q) || RequirementsMet(q, EffectiveCompleted(row).ToHashSet());

    // This gate only controls new offers. Expiration must not erase a quest
    // that the player had accepted, or add it to their completed list.
    private static bool OpenForOffer(Quest q, IReadOnlySet<ushort> events,
        IReadOnlySet<uint> books, bool dungeonEntry)
    {
        // 3879 and 3880 point to [main quest] 3878, absent in CN100.
        // No orphaned [sub] can be a standalone offer. Retain old progress.
        if (q.Grade == "`[sub]`" && EpicQuests.ParentOf(q.Id) == 0) return false;
        // FIX-0011. The CN100 title book marks the general page as
        // unreachable and the Tower of Despair page as historical.
        // Restrict only the 74 remaining new offers. Existing accepted
        // rows, earned items, completion flags and pending mail stay intact.
        if (q.Grade == "`[title]`" && q.Id is
            >=6600 and <=6648 or                 // Tower of Despair
            >=6546 and <=6548 or                 // Tower of Death
            >=6555 and <=6562 or 6649 or 6650 or // Otherverse
            >=6754 and <=6759 or                 // Luke raid
            >=8907 and <=8912) return false;     // original Fiend War
        // 6741..6747 explicitly carry [impossible achievement quest].
        // CN100 titlebook.etc has no zombie event slots and hides the
        // event page. Its 12 obsolete script records must not become
        // level-only offers. Existing accepted and completed records stay.
        if (q.Grade=="`[title]`" && (q.Id is >=6713 and <=6718 or >=6741 and <=6753 ||
            TitleBook.PostalOnly(q.Id))) return false;
        if (q.EventOnly || (q.Event != 0 && !events.Contains(q.Event))) return false;
        if (q.BookItem != 0 && !books.Contains(q.Id)) return false;
        if (!dungeonEntry && (q.Grade is "`[automission]`" or "`[auto daily mission]`" ||
            EpicQuests.AssignedOnEntry(q.Id))) return false;
        return true;
    }

    // FIX-0001. The normal solo story can open a district after its last
    // auto-mission level. Keep the original range, allowing a late start
    // only while the character is still in that part of the campaign.
    private static bool InOfferRange(int level, Quest q, HashSet<uint> completed, bool dungeonEntry)
    {
        if (level < q.Min) return false;
        if (level <= q.Max) return true;
        // A single Lv86 side quest requires 3944, normally finished at 89.
        if (q.Id == 6250) return completed.Contains(3944) && !completed.Contains(3989);
        if (!dungeonEntry || q.Grade != "`[auto daily mission]`") return false;
        (uint open, uint next) = q.Id switch
        {
            13031 => (3280u, 3332u),
            13033 => (3332u, 3428u),
            13036 => (3428u, 3449u),
            13037 => (3449u, 3478u),
            13040 => (3478u, 3515u),
            13044 => (3554u, 3622u),
            13047 => (3622u, 3697u),
            13050 => (3697u, 3757u),
            13053 => (3779u, 3944u),
            _ => (0u, 0u)
        };
        return open != 0 && completed.Contains(open) && !completed.Contains(next);
    }

    public static bool CanAccept(CharRow row, uint id, ActivityControl activities, bool dungeonEntry = false)
    {
        if (row == null || !CharacterEligible(row, id) || !FactionQuests.Visible(row, id)) return false;
        if (Sanctuary.Quest(id) && !Sanctuary.Unlocked(id,activities.MayWeek(Sanctuary.Event,DateTimeOffset.UtcNow))) return false;
        if (!ById.Value.TryGetValue(id, out var q)) return CharStore.GetAcceptedQuests(row).Contains(id);
        var completed = EffectiveCompleted(row).ToHashSet();
        if (completed.Contains(id) || EpicQuests.IsSubOfCompletedParent(id, completed)) return false;
        var active = CharStore.GetAcceptedQuests(row);
        if (!active.Contains(id) && (q.Excluded.Any(active.Contains) || (NorthmyreChoice(id) && active.Any(NorthmyreChoice)) ||
            !OpenForOffer(q, activities.VisibleEventIds().ToHashSet(), CharStore.UnlockedStoryBooks(row), dungeonEntry))) return false;
        return EpicQuests.CanUseStep(id,active,completed) && EpicQuests.DailyAvailable(id,active,completed)
            && (active.Contains(id)
            || (InOfferRange(row.Level, q, completed, dungeonEntry) && RequirementsMet(q, completed)));
    }
    public static byte[] Completed(CharRow row)
    {
        var bytes=new byte[30004];BitConverter.GetBytes(30000u).CopyTo(bytes,0);
        if(row!=null)foreach(uint id in EffectiveCompleted(row))if(id>0&&id<30000)bytes[4+id]=1;
        return Wire.ZlibCompress(bytes);
    }
    public static IReadOnlyList<uint> Available(CharRow row, ActivityControl activities)
    {
        var complete=EffectiveCompleted(row).ToHashSet();var accepted=CharStore.GetAcceptedQuests(row).ToHashSet();
        // DIAG blade-song-quests: 限制中的活动角色可接列表只剩 etc [acceptable quest list]；
        // 非活动角色看不到专属任务。活动结束的转换在角色列表阶段已落标记，这里不用再判结束。
        int grow = CharStore.GetGrowType(row);
        var events = activities.VisibleEventIds().ToHashSet();
        int sanctuaryWeek=events.Contains(Sanctuary.Event) ? activities.MayWeek(Sanctuary.Event,DateTimeOffset.UtcNow) : -1;
        var books = CharStore.UnlockedStoryBooks(row);
        var blade = BladeSongRestrictions.Parse(row);
        return Quests.Value.Where(q => !complete.Contains(q.Id) && !EpicQuests.IsSubOfCompletedParent(q.Id,complete)
            && (!Sanctuary.Quest(q.Id) || Sanctuary.Unlocked(q.Id,sanctuaryWeek))
            && EpicQuests.CanUseStep(q.Id,accepted,complete)
            && EpicQuests.DailyAvailable(q.Id,accepted,complete)
            && (accepted.Contains(q.Id) || (InOfferRange(row.Level, q, complete, false)
                && OpenForOffer(q, events, books, false) && !q.Excluded.Any(accepted.Contains)
                && !(NorthmyreChoice(q.Id) && accepted.Any(NorthmyreChoice))
                && q.Grade != "`[invisible]`" && q.Grade != "`[system]`" && RequirementsMet(q, complete)))
            && CharacterEligible(row, q, grow) && FactionQuests.Visible(row, q.Id)
            && BladeSongRestrictions.AllowsQuest(blade,row.Level,q.Id))
            .Select(q=>q.Id).Distinct().Order().ToArray();
    }
    // The existing solo campaign boost belongs to a completed episode.
    // Only a direct successor in a satisfied route can set the level floor.
    internal static int NextStoryLevel(CharRow row, uint finished)
    {
        if (row.Level >= 100 || !ById.Value.TryGetValue(finished,out var source)
            || source.Grade != "`[epic]`" || LevelStory.ExcludedFromSkip(finished)) return 0;
        var done = CharStore.GetCompletedQuests(row).ToHashSet();
        if (!done.Contains(finished)) return 0;
        var active = CharStore.GetAcceptedQuests(row);
        int grow = CharStore.GetGrowType(row);
        int best = int.MaxValue;
        bool Follows(uint[] group) => group.Contains(finished) && group.All(done.Contains);
        foreach (var q in Quests.Value)
        {
            if (q.Grade != "`[epic]`" || q.Min > 100 || LevelStory.ExcludedFromSkip(q.Id)
                || done.Contains(q.Id) || q.Max < row.Level || q.Min > row.Level + 5
                || (!Follows(q.Previous) && q.OtherPrevious?.Any(Follows) != true)
                || !RequirementsMet(q,done) || q.Excluded.Any(active.Contains)
                || !CharacterEligible(row,q,grow) || !FactionQuests.Visible(row,q.Id)
                || !BladeSongRestrictions.CanAcceptQuest(row,q.Id)) continue;
            // The 95 quest points at a permanent item with [minimum level] 96.
            // Retain the solo rule only on hand-in. These CN100 main quests
            // name a single dungeon with a higher [minimum required level].
            // Neither a login nor merely accepting a quest grants experience.
            int threshold = q.Id switch
            {
                CharStore.BoardAirshipQuest => Math.Max(96, q.Min),
                3188 => Math.Max(23, q.Min), // 15
                3524 => Math.Max(65, q.Min), // 82
                3851 or 3858 or 3859 or 3861 or 3864 or 3875 or 3876 or 3877 or 3881
                    => Math.Max(86, q.Min), // 193, 194, 195
                _ => q.Min
            };
            best = Math.Min(best,threshold);
        }
        return best > row.Level && best <= 100 ? best : 0;
    }
}
