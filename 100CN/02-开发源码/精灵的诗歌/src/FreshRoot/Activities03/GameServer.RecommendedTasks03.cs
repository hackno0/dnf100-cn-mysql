#nullable enable
using System;
using System.Collections.Generic;
using System.Linq;

namespace FreshRoot;

public sealed partial class GameServer
{
    // This is called only once per saved sequence. A login may be on another
    // character, day or week, so never consult the current dungeon or GM flags.
    private static Festival ApplyRecommendedTasks03(Festival f,CharStore.RecommendedWin03 win,int day)
    {
        bool today=day==win.Day;
        int week=(day-3)/7;
        bool sameWeek=week==(win.Day-3)/7;
        if(win.Tree && f.Tree.Day<=day)
        {
            var p=f.Tree.At(day);
            if(p.ProperAll is >=0 and <int.MaxValue && p.ProperToday is >=0 and <int.MaxValue)
                f=f with {Tree=p with {ProperAll=p.ProperAll+1,ProperToday=p.ProperToday+(today?1:0)}};
            // LastClearChar and LastClearEntry belong to the live ring path.
        }
        if(win.Journey && ReadableJourney(f.Journey,day))
        {
            var j=f.Journey.At(day);
            bool air=DanjinJourneyTable.AirRoute.Contains(win.Dungeon);
            bool growth=DanjinJourneyTable.Growth.Contains(win.Dungeon);
            long[] p=[..j.Progress];
            if(p[2]<long.MaxValue) p[2]++;
            if(air && p[4]<long.MaxValue) p[4]++;
            if(growth && p[8]<long.MaxValue) p[8]++;
            f=f with {Journey=j with
            {
                Progress=p, Version=j.Version+1,
                TodayProper=today && j.TodayProper<int.MaxValue ? j.TodayProper+1 : j.TodayProper,
                WeekProper=sameWeek && j.WeekProper<int.MaxValue ? j.WeekProper+1 : j.WeekProper,
                WeekGrowth=sameWeek && growth && j.WeekGrowth<int.MaxValue ? j.WeekGrowth+1 : j.WeekGrowth
            }};
        }
        // Weekly 1/2 require actual reward delivery, not a dungeon clear.
        // 4 is any proper clear, 5 has a separate seven-map whitelist.
        if(win.Weekly && sameWeek && f.Weekly.Week<=week)
        {
            var book=f.Weekly.Week==week ? f.Weekly : new WeeklyFacts {Week=week};
            if(book.Counts is not {Length:8} || book.LastClear==null ||
                book.LastClear.GetValueOrDefault(win.Character)>=win.Entry)return f;
            int[] counts=[..book.Counts];
            foreach(var q in FestivalRules.WeeklyMissions)
            {
                if(q.Id!=4 && !(q.Id==5 && q.Ids.Contains(win.Dungeon)))continue;
                if(counts[q.Id-1]>=0 && counts[q.Id-1]<q.Goal)counts[q.Id-1]++;
            }
            f=f with {Weekly=book with {Counts=counts,LastClear=new(book.LastClear){[win.Character]=win.Entry}}};
        }
        return f;
    }
}
