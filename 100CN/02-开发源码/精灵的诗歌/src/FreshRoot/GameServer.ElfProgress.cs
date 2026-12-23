#nullable enable
using System;
using System.Collections.Generic;
using System.Linq;

namespace FreshRoot;

public sealed partial class GameServer
{
    // 来自 event.chn.str 的 vandrasil_mission_*，只存事实，未确认的 2163 字节位置不写。
    private sealed partial record TreeFacts
    {
        public int Day { get; init; } = -1;
        public int Week { get; init; } = -1;
        public int ForestToday { get; init; }
        public int ForestWeek { get; init; }
        public int ForestAll { get; init; }
        public bool FinalStage { get; init; }
        public int CraftToday { get; init; }
        public int CraftWeek { get; init; }
        public int CraftAll { get; init; }
        public ulong Sets { get; init; }
        public int SongToday { get; init; }
        public int SongDays { get; init; }
        public int Round30Week { get; init; }
        public int Round30All { get; init; }
        public int Bosses { get; init; }
        public int LastLogin { get; init; } = -1;
        public int LoginWeek { get; init; }
        public int LoginAll { get; init; }
        public int ProperToday { get; init; }
        public int ProperAll { get; init; }
        public int RaidWeek { get; init; }
        public int RaidAll { get; init; }
        public int Points { get; init; }
        public uint DailyMask { get; init; }
        public uint WeeklyMask { get; init; }
        public uint ChallengeMask { get; init; }
        public uint PointMask { get; init; }

        internal TreeFacts At(int day)
        {
            // DateOnly 的第 0 天是周一，周四为第 3 天。周四早 6 点换周。
            int week = (day - 3) / 7;
            var facts = Week < week ? this with { Week=week, ForestWeek=0, CraftWeek=0,
                Round30Week=0, WeeklyMask=0, RaidWeek=0, LoginWeek=0 } : this;
            return facts.Day < day ? facts with { Day=day, ForestToday=0, CraftToday=0,
                SongToday=0, DailyMask=0, ProperToday=0 } : facts;
        }

        internal TreeFacts Forest(bool reward, bool final) => this with
        {
            FinalStage = FinalStage || final,
            ForestToday = ForestToday + (reward ? 1 : 0),
            ForestWeek = ForestWeek + (reward ? 1 : 0),
            ForestAll = ForestAll + (reward ? 1 : 0)
        };
    }

    private sealed record ForestProgress
    {
        public long Revision { get; init; }
        public Guid LastRun { get; init; }
        public int Day { get; init; } = -1;
        public int Chances { get; init; }
        public uint Cleared { get; init; }
        public uint FirstSent { get; init; }

        // Each known day adds one chance, up to three. No retroactive grants on first visit.
        internal int Available(int day) => Day < 0 ? ElfForest.Daily :
            Math.Min(ElfForest.Capacity, Chances + Math.Max(0,day - Day) * ElfForest.Daily);
    }

    private sealed partial record Festival
    {
        public ForestProgress Forest { get; init; } = new();
        public TreeFacts Tree { get; init; } = new();
        public long LastClearChar { get; init; }
        public long LastClearEntry { get; init; }

        // Compute both parts of one durable write. No mutation of the snapshot:
        // an interrupted save must not spend a chance.
        internal (Festival Next,uint Box)? FinishForest(ElfForest.Run run,int day,bool trackTree)
        {
            var old=Forest;
            var stage=run.Stage;
            if (!run.Won || run.Id==old.LastRun || run.Revision!=old.Revision ||
                old.Day>day || !stage.Unlocked(old.Cleared)) return null;
            uint bit=1u<<stage.Index;
            int left=old.Available(day);
            uint box=left<=0 ? 0 : (old.FirstSent&bit)==0 ? stage.FirstBox : stage.RepeatBox;
            var after=old with
            {
                Day=day, LastRun=run.Id, Revision=checked(old.Revision+1),
                Cleared=old.Cleared|bit, Chances=left-(box>0 ? 1 : 0),
                FirstSent=box>0 ? old.FirstSent|bit : old.FirstSent
            };
            var tree=trackTree && day>=Tree.Day
                ? Tree.At(day).Forest(box>0,stage.Index==19) : Tree;
            return (this with { Forest=after, Tree=tree },box);
        }
    }

    private static int FestivalDay(DateTimeOffset now) =>
        DateOnly.FromDateTime(now.ToOffset(TimeSpan.FromHours(8)).DateTime.AddHours(-6)).DayNumber;

    private static Festival ReadFestival(AuctionState state, string account) =>
        state.Festivals.GetValueOrDefault(account) ?? new Festival();

    private static bool InElfTown(GameSession s) => s.Phase == "Town" &&
        s.Town == WorldTreeStory.Town && s.Area == WorldTreeStory.Area;

    private bool VisibleTogether(params ushort[] ids)
    {
        var visible = Activities.VisibleEventIds();
        return ids.All(id => visible.Contains(id));
    }
}
