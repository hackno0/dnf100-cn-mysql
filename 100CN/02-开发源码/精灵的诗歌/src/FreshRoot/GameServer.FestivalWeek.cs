#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Text.Json.Nodes;

namespace FreshRoot;

public sealed partial class CharStore
{
    // The two special-reward counters change in the same character save as
    // actual delivery. A pending flip and a login alone are not receipts.
    private const string WeeklyReceiptKey = "weekly_mission_special_rewards";
    private const string MiangWeeklyKey = "weekly_mission_miang_wins";
    private const string RaidWeeklyKey = "weekly_mission_raid_wins";
    private const string RubyWeeklyKey = "weekly_mission_ruby_week";

    private static (int Count,long Entry) RaidWeekProgress(JsonObject root,int week)
    {
        if(root[RaidWeeklyKey] is not JsonArray {Count:3} info ||
           info[0] is not JsonValue w || !w.TryGetValue<int>(out int when) ||
           info[1] is not JsonValue c || !c.TryGetValue<int>(out int count) ||
           info[2] is not JsonValue e || !e.TryGetValue<long>(out long entry))return default;
        // The last entrance also survives a late C46 after the weekly reset.
        return (when==week ? Math.Clamp(count,0,FestivalRules.WeeklyMissions[2].Goal) : 0,entry);
    }

    internal static (int Count,long Entry,bool Ruby) WeeklyCompletions(CharRow row,int week)
    {
        if(!row.StateJson.Contains(RaidWeeklyKey,StringComparison.Ordinal) &&
           !row.StateJson.Contains(RubyWeeklyKey,StringComparison.Ordinal))return default;
        var root=JsonNode.Parse(row.StateJson)!.AsObject();
        var (count,entry)=RaidWeekProgress(root,week);
        return (count,entry,root[RubyWeeklyKey] is JsonValue v && v.TryGetValue<int>(out int w) && w==week);
    }

    private bool CreditRaidWeek(GameSession s,CharRow row,JsonObject root,DateTimeOffset now,int week)
    {
        if(PostgresUp || week<=0 || week!=FestivalRules.ThursdayWeek(now) || !ActivitySwitches.Enabled(2615) ||
           s.DungeonEnteredAt==default || !GameServer.FestivalRaidCleared(s,row))return false;
        var (count,entry)=RaidWeekProgress(root,week);
        if(entry==s.DungeonEnteredAt.UtcTicks)return false;
        int total=Math.Min(count+1,FestivalRules.WeeklyMissions[2].Goal);
        root[RaidWeeklyKey]=new JsonArray(week,total,s.DungeonEnteredAt.UtcTicks);
        return true;
    }

    // A qualifying final can have no card (for example, after a reward cap).
    // Never issue loot, spend an entry, or create a stage/quest stamp here.
    internal CharRow? RecordRaidWeekWithoutCard(GameSession s,DateTimeOffset now,int week)
    {
        if(s.Selected is not {} row || row.AccountId!=s.Account || !s.SettlementStarted ||
           s.SettlementPublished || s.Phase!="Dungeon")return null;
        if(PostgresUp || !GameServer.FestivalRaidCleared(s,row))return row;
        lock(_gate)
        {
            if(!_file.Characters.Contains(row))return null;
            var root=JsonNode.Parse(row.StateJson)!.AsObject();
            AdventureAccount? booked=null;
            if(!PlanFestivalRaid(s,row,root,now,week,ref booked))return row;
            return booked==null ? CommitCharacterState(row,root.ToJsonString()) :
                CommitTeamAndCharacter(row,booked,root.ToJsonString(),row.Level);
        }
    }
    private static int MiangWeeklyTotal(JsonObject root,int week)
    {
        if (root[MiangWeeklyKey] is not JsonArray {Count:2} v ||
            v[0] is not JsonValue w || !w.TryGetValue<int>(out var stamp) || stamp!=week ||
            v[1] is not JsonValue count || !count.TryGetValue<int>(out var wins)) return 0;
        return Math.Clamp(wins,0,FestivalRules.WeeklyMissions[5].Goal);
    }

    internal static int MiangWeeklyTotal(CharRow row,int week) =>
        row.StateJson.Contains(MiangWeeklyKey,StringComparison.Ordinal)
        ? MiangWeeklyTotal(JsonNode.Parse(row.StateJson)!.AsObject(),week) : 0;

    private static void CreditMiangWeek(JsonObject root,int week)
    {
        int wins=MiangWeeklyTotal(root,week);
        if (wins<FestivalRules.WeeklyMissions[5].Goal)
            root[MiangWeeklyKey]=new JsonArray(week,wins+1);
    }
    internal static (int Daily, int Weekly) WeeklyReceipts(CharRow row, int week)
    {
        if (!row.StateJson.Contains(WeeklyReceiptKey, StringComparison.Ordinal)) return default;
        return WeeklyReceipts(JsonNode.Parse(row.StateJson)!.AsObject(), week);
    }

    private static (int Daily, int Weekly) WeeklyReceipts(JsonObject root, int week)
    {
        if (root[WeeklyReceiptKey] is not JsonArray {Count:3} v ||
            v[0] is not JsonValue w || !w.TryGetValue<int>(out var stamp) || stamp != week ||
            v[1] is not JsonValue a || !a.TryGetValue<int>(out var d) ||
            v[2] is not JsonValue b || !b.TryGetValue<int>(out var k) || d < 0 || k < 0) return default;
        return (Math.Min(d, FestivalRules.WeeklyMissions[0].Goal), Math.Min(k, FestivalRules.WeeklyMissions[1].Goal));
    }

    private static void CreditWeeklyReceipt(JsonObject root, uint dungeon, int week)
    {
        if (week <= 0 || week != FestivalRules.ThursdayWeek(DateTimeOffset.UtcNow)) return;
        int kind = FestivalRules.WeeklyRewardType(dungeon);
        if (kind == 0) return;
        var (daily, weekly) = WeeklyReceipts(root, week);
        if (kind == 1 && daily < FestivalRules.WeeklyMissions[0].Goal) ++daily;
        if (kind == 2 && weekly < FestivalRules.WeeklyMissions[1].Goal) ++weekly;
        root[WeeklyReceiptKey] = new JsonArray(week, daily, weekly);
    }
}

public sealed partial class GameServer
{
    private sealed partial record Festival
    {
        public WeeklyFacts Weekly { get; init; } = new();
        public SeasonLogin Privilege { get; init; } = new();
    }

    private sealed record WeeklyFacts
    {
        public int Week { get; init; } = -1;
        public int LastLogin { get; init; } = -1;
        public int[] Counts { get; init; } = new int[8];
        public Dictionary<int,uint> Claimed { get; init; } = new();
        public Dictionary<int,string> ClaimNames { get; init; } = new();
        public Dictionary<int,int[]> Receipts { get; init; } = new();
        public Dictionary<int,int> MiangReceipts { get; init; } = new();
        public Dictionary<int,int> RaidReceipts { get; init; } = new();
        public Dictionary<int,long> LastClear { get; init; } = new();

        internal int Points => Math.Min(FestivalRules.WeeklyPointCap,
            FestivalRules.WeeklyMissions.Where(q=>Counts[q.Id-1]>=q.Goal).Sum(q=>q.Points));
    }

    private enum WeekEvent { Login, Clear, Receipt }

    private int ActiveMissionWeek() => VisibleTogether(2615)
        ? FestivalRules.ThursdayWeek(DateTimeOffset.UtcNow) : 0;

    // Frame 11 says "获得特殊奖励" for BOTH of the first two missions.
    // Frame 13 binds the current character only when a claim succeeds.
    private async Task RecordWeeklyActionAsync(GameSession s, WeekEvent action,bool recommendedBooked=false)
    {
        if (_store.PostgresUp || !CurrentPlayer(s) || s.Selected is not {} row ||
            s.Account != row.AccountId || !VisibleTogether(2615)) return;
        bool clear = action == WeekEvent.Clear;
        long entered = s.DungeonEnteredAt.UtcTicks;
        if (clear && (!s.SettlementPublished || s.ForestRun != null || entered <= 0)) return;
        bool proper = clear && !recommendedBooked && ActivityRecommended(s,row,clear:true);
        bool raid = clear && FestivalRaidCleared(s,row);
        var state = await EnsureAuctionStateAsync();
        await _auctionLock.WaitAsync();
        try
        {
            if (!CurrentPlayer(s) || s.Selected is not {} active || active.Id != row.Id ||
                active.AccountId != row.AccountId || !VisibleTogether(2615) ||
                clear && s.DungeonEnteredAt.UtcTicks != entered) return;
            var old = ReadFestival(state,row.AccountId);
            int day = FestivalDay(DateTimeOffset.UtcNow), week = (day-3)/7;
            var previous = old.Weekly;
            if (previous.Week > week) return;
            var book = week == previous.Week ? previous : new WeeklyFacts { Week=week };
            if (book.Counts is not {Length:8} || book.Receipts == null || book.LastClear == null) return;
            int[] counts = [..book.Counts];
            bool changed = false;

            // Reconcile increasing totals instead of replaying a callback.
            // Login recovers an award committed just before disconnection.
            var (d,k) = CharStore.WeeklyReceipts(active,week);
            var known = book.Receipts.GetValueOrDefault(row.Id) ?? [0,0];
            if (known.Length != 2 || known[0] < 0 || known[1] < 0) return;
            if (d > known[0] || k > known[1])
            {
                counts[0] = Math.Min(FestivalRules.WeeklyMissions[0].Goal,counts[0]+Math.Max(0,d-known[0]));
                counts[1] = Math.Min(FestivalRules.WeeklyMissions[1].Goal,counts[1]+Math.Max(0,k-known[1]));
                book = book with { Receipts = new(book.Receipts)
                    { [row.Id] = [Math.Max(d,known[0]),Math.Max(k,known[1])] } };
                changed = true;
            }
            // The final Miang kill is durable before C46. Both login and C46
            // consume only the difference for this character and this week.
            int wins=CharStore.MiangWeeklyTotal(active,week);
            int seen=book.MiangReceipts?.GetValueOrDefault(row.Id)??0;
            if (seen>=0 && wins>seen)
            {
                counts[5]=Math.Min(FestivalRules.WeeklyMissions[5].Goal,counts[5]+wins-seen);
                book=book with { MiangReceipts=new Dictionary<int,int>(book.MiangReceipts??new())
                    { [row.Id]=wins } };
                changed=true;
            }
            var (raidWins,raidEntry,ruby)=CharStore.WeeklyCompletions(active,week);
            int raidSeen=book.RaidReceipts?.GetValueOrDefault(row.Id)??0;
            if(raidSeen>=0 && raidWins>raidSeen)
            {
                counts[2]=Math.Min(FestivalRules.WeeklyMissions[2].Goal,counts[2]+raidWins-raidSeen);
                book=book with {RaidReceipts=new Dictionary<int,int>(book.RaidReceipts??new())
                    { [row.Id]=raidWins }};
                changed=true;
            }
            if(ruby && counts[6]<FestivalRules.WeeklyMissions[6].Goal)
            {
                // The native Ruby mission requires a single real floor, regardless of character.
                counts[6]=1;
                changed=true;
            }
            bool newLogin = action==WeekEvent.Login && book.LastLogin<day;
            bool newClear = clear && book.LastClear.GetValueOrDefault(row.Id)<entered;
            foreach (var q in FestivalRules.WeeklyMissions)
            {
                if (counts[q.Id-1] >= q.Goal) continue;
                bool eligible = q.Id switch
                {
                    3 => newClear && raid && raidEntry!=entered && !CharStore.RaidProgressSaved(s),
                    4 => newClear && proper,
                    5 => newClear && !recommendedBooked && q.Ids.Contains(s.DungeonId),
                    6 or 7 => false, // reconciled above, including recovery after a disconnect
                    8 => newLogin, _ => false
                };
                if (!eligible) continue;
                counts[q.Id-1]++;
                changed = true;
            }
            if (changed)
            {
                if (newLogin) book = book with {LastLogin=day};
                if (newClear) book = book with {LastClear=new(book.LastClear){[row.Id]=entered}};
                var change = BeginAuctionChange(state);
                change.Added.Festivals[row.AccountId] = old with {Weekly=book with {Counts=counts}};
                if (!CommitAuctionChange(state,change))
                    _log.Write($"weekly-mission-save-failed char={row.Id} action={action}");
            }
            else if (action!=WeekEvent.Login) return;
        }
        finally { _auctionLock.Release(); }
        if (s.Stream is {} stream) await PublishWeeklyAsync(stream,s);
    }

    // 1919/1920 mail strings are separate from the command number. Use
    // the original CN item names while their localized text is unavailable.
    private static readonly string[] WeeklyItemNames =
        ["时间引导石礼盒 (50个)","时间引导石礼盒 (100个)","普通材料自选礼盒",
         "时间引导石礼盒 (150个)","高级材料自选礼盒"];

    private Task<bool> ClaimWeeklyAsync(Stream stream,GameSession s,int shownWeek,int tier,
        int character,long revision) =>
        FestivalOperationAsync(stream,s,2615,(row,old,day)=>
        {
            if (tier<0 || tier>=FestivalRules.WeeklyPoints.Length || row.Id!=character ||
                Activities.Read().Revision!=revision) return null;
            var log=old.Weekly;
            uint bit=1u<<tier;
            var reward=FestivalRules.WeeklyPoints[tier];
            if (shownWeek!=(day-3)/7 || log.Week!=shownWeek || log.Counts is not {Length:8} ||
                log.Claimed==null || log.Points<reward.Threshold) return null;
            uint mask=log.Claimed.GetValueOrDefault(row.Id);
            if ((mask&bit)!=0 || (!log.Claimed.ContainsKey(row.Id) &&
                log.Claimed.Count>=FestivalRules.WeeklyCharacterCap)) return null;
            var claimed=new Dictionary<int,uint>(log.Claimed){[row.Id]=mask|bit};
            var names=new Dictionary<int,string>(log.ClaimNames ?? new()){[row.Id]=row.Name};
            // The 210914 table ends at 100 points. Completing a dungeon or
            // taking an earlier tier is not a final-reward claim.
            var claim=reward.Threshold==FestivalRules.WeeklyPointCap && tier==FestivalRules.WeeklyPoints.Length-1
                ? new CharStore.AuctionEdit(row,row){WeeklyFinal=true} : null;
            return new(old with {Weekly=log with {Claimed=claimed,ClaimNames=names}},claim,
                [new("赛丽亚","每周任务",WeeklyItemNames[tier],reward.Item,reward.Count)]);
        });

    // 优享礼遇只接受服务端有效期记录。活动开关、客户端自报日期和背包里孤立的合同均不授予权益。
    private sealed record SeasonLogin(int Season=0,int LastDay=-1,int Days=0,int DailyClaim=-1,
        uint Claimed=0,int RentalDay=-1,int RentalCharacter=0,int MainOption=-1,int BuffOption=-1)
    {
        internal SeasonLogin Enter(int day) => Season!=FestivalRules.Season ?
            new(FestivalRules.Season,day,1) :
            LastDay<day ? this with {LastDay=day,Days=Days+1} : this;

        internal SeasonLogin? ReserveRental(int day,int character) =>
            character<=0 || RentalDay>day || (RentalDay==day && RentalCharacter!=character)
                ? null : RentalDay==day ? this :
                    this with {RentalDay=day,RentalCharacter=character,MainOption=-1,BuffOption=-1};
    }

    // 在领取时再检查一次服务端合约和日期，登录礼包与进度一起写入。
    // 如果存储端无法标记期限，拒绝领取，保留次数。
    private Task<bool> ClaimSeasonAsync(Stream stream,GameSession s,int shownDay,DateTimeOffset shownStart,int tier,
        Action<string> report,Action<int> placed) =>
        FestivalOperationAsync(stream,s,2484,(row,old,day)=>
        {
            var now=DateTimeOffset.UtcNow;
            if (day!=shownDay || day!=FestivalDay(now) || old.PrivilegeStart!=shownStart) return null;
            report("需要本季有效合约，未领取奖励");
            if (!old.HasPrivilege(now) || old.Privilege.Season!=FestivalRules.Season ||
                row.AccountId!=s.PrivilegeAccount || !FestivalDiscount(s)) return null;
            report("登录日期已变化，请刷新后重试");
            var log=old.Privilege.Enter(day);
            if (log.LastDay!=day) return null;
            FestivalRules.Award grant;
            DateTimeOffset expires;
            if (tier==-1)
            {
                report("今天的礼盒已领过，每个账号每天一次");
                if (log.DailyClaim>=day) return null;
                grant=FestivalRules.PrivilegeDay;
                var cn=now.ToOffset(TimeSpan.FromHours(8));
                expires=new DateTimeOffset(cn.AddHours(-6).Date.AddDays(1).AddHours(6),cn.Offset);
                log=log with {DailyClaim=day};
            }
            else
            {
                report("该档奖励已领过，每季每个账号一次");
                if (tier<0 || tier>=FestivalRules.PrivilegeRewards.Length || (log.Claimed&(1u<<tier))!=0)
                    return null;
                grant=FestivalRules.PrivilegeRewards[tier];
                report($"已累计登录 {log.Days} 天，满 {grant.Threshold} 天才能领取");
                if (log.Days<grant.Threshold) return null;
                expires=now.AddDays(15);
                log=log with {Claimed=log.Claimed|(1u<<tier)};
            }
            report("未能放入礼盒，请清理消耗品栏后重试，领取次数保留");
            var edit=CharStore.ReceivePrivilegeBox(row,grant.Item,grant.Count,expires,out int slot);
            if (edit==null) return null;
            placed(slot);
            report("奖励未能保存，领取次数保留，请稍后重试");
            return new(old with {Privilege=log},edit,[]);
        });
}
