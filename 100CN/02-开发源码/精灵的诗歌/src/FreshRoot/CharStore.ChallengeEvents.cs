#nullable enable
using System;
using System.Collections.Generic;
using System.Linq;

namespace FreshRoot;

public sealed partial class CharStore
{
    // Collection progress is based on owned mercenary types, not rolls,
    // copies, the player's own characters, or a special-grade lookalike.
    private static void ObserveRecruits(ChallengeLedger state, ChallengeRule rule, IEnumerable<AradUnit> recruits)
    {
        foreach (var unit in recruits)
        {
            if (unit == null || unit.Id <= 0 || unit.Grade != rule.Main+1 ||
                unit.Grade is <1 or >3 || AradRoster.Template(unit) is not { } actor) continue;
            state.Remember(rule, actor.Job * 16 + actor.Grow);
        }
    }

    // 30008/30009, 30010/30011 and 30012/30013 can each finish in
    // either order. Replay the settled ids in challenge prerequisite order.
    // No clicks, hidden monsters, weekly uses or prizes are inferred.
    private static void ObserveAradRecords(ChallengeLedger state, AradCampaignState campaign)
    {
        bool Settled(int id) => campaign.SettledConquests.Contains(id) || campaign.Cleared.Contains(id);
        foreach (var rule in ChallengeCatalog.Rules)
        {
            if (state.Finished.ContainsKey(rule.Id)) continue;
            if (rule.Category == 3014 && rule.Kind == "arad adventure multi conquer clear")
            {
                foreach (int id in rule.Conditions)
                    if (Settled(id)) state.Remember(rule,id);
            }
            else if (rule.Category is 3014 or 3017 && rule.Kind == "arad adventure conquer clear"
                && rule.Goal == 1 && Settled(rule.Main))
                state.Observe(rule,1);
            else if (rule.Kind == "arad adventure dungeon clear" && rule.Goal == 1 &&
                rule.Conditions is [int area, int floor, int mode] && mode is 0 or 1)
            {
                int best = AradCampaign.Best(campaign,area,mode==1);
                if (floor > 0 && best >= floor && AradCampaign.Dungeon(area,mode,best) != 0)
                    state.Observe(rule,1);
            }
        }
    }

    // The caller has already verified one successful settlement. Arad
    // adventure progress rides that account write, without a second grant.
    private static AdventureAccount WithAradChallenges(AdventureAccount data, int area = 0, int stage = 0,
        int difficulty = 0, bool daily = false, AradRaid? settledRaid = null, bool hidden = false,
        IEnumerable<AradUnit>? mercenaries = null, AradCampaignState? campaign = null)
    {
        int dungeon=settledRaid?.Id ?? 0;
        // The main panel needs the local boss defeat before it can collect.
        // C1835 carries no click flag. Count only a freshly settled ordinary
        // boss whose mail was queued in this transaction. A past clear, a
        // request, or reaching Ready must never increment the repeat tiers.
        int group=hidden ? 0 : settledRaid switch
        {
            { Area:1, Id:30007, Monster:50008, Scene:2 } => 3015,
            { Area:2, Id:30014, Monster:50014, Scene:2 } => 3018,
            _ => 0
        };
        var state = ChallengeLedger.Read(data.ChallengeState);
        if (daily) state.DailyClear(AdventureServiceDay());
        if (campaign != null) ObserveAradRecords(state,campaign);
        foreach (var rule in ChallengeCatalog.Rules)
        {
            switch (rule.Kind)
            {
                case "arad adventure dungeon clear" when area > 0 && stage > 0:
                    if (rule.Conditions is [int map, int target, int mode] &&
                        area == map && stage == target && difficulty == mode)
                        state.Add(rule);
                    break;
                case "arad adventure continuous limit dungeon clear" when daily:
                    state.Observe(rule, state.DailyStreak);
                    break;
                case "arad adventure mercenary pick" when mercenaries != null:
                    ObserveRecruits(state,rule,mercenaries);
                    break;
                case "arad adventure multi conquer clear" when dungeon > 0:
                    if (rule.Conditions.Contains(dungeon)) state.Remember(rule, dungeon);
                    break;
                case "arad adventure conquer clear" when dungeon > 0 && dungeon == rule.Main:
                    if (rule.Category is not (3015 or 3018) || rule.Category==group) state.Add(rule);
                    break;
                case "arad adventure conquer hidden clear" when hidden:
                    state.Add(rule);
                    break;
            }
        }
        return WithLedger(data, state);
    }

    private CharRow? CommitDungeonGold(CharRow row, string state, int gold, int songs=0, int booked=0)
    {
        if ((gold<=0 && songs==0) || PostgresUp) return CommitCharacterState(row,state);
        lock (_gate)
        {
            var data=AdventureData(row.AccountId);
            if (songs>0)
            {
                if (booked==0)
                {
                    var root=System.Text.Json.Nodes.JsonNode.Parse(state)!.AsObject();
                    var week=DungeonCountsWeek(DateTimeOffset.UtcNow);
                    songs=SongAmount(row,root,data,week,songs);
                    data=BookSongs(data,root,week,songs);
                    state=root.ToJsonString();
                }
                if (songs>AccountSongCap-data.Materials.Undying) return null;
                data=data with { Materials=data.Materials with { Undying=data.Materials.Undying+songs } };
            }
            if (gold>0)
            {
                var ledger=ChallengeLedger.Read(data.ChallengeState);
                foreach (var rule in ChallengeCatalog.Rules)
                    if (rule.Kind=="gain gold") ledger.Add(rule,gold);
                data=WithLedger(data,ledger);
            }
            // 仅计入本次实际进账号钱包的数量，不使用预留额度或翻牌显示数。
            return CommitWithPassFact(row,43,songs,()=>CommitTeamAndCharacter(row,data,state,row.Level));
        }
    }

    internal void AdventureMonsterDefeated(CharRow row, uint dungeon, uint monster)
    {
        if (monster != 109010633 || dungeon != 100000151) return;
        lock (_gate)
        {
            var data = AdventureData(row.AccountId);
            var ledger = ChallengeLedger.Read(data.ChallengeState);
            foreach (var rule in ChallengeCatalog.Rules)
                if (rule.Kind == "monster kill" && rule.Main == monster) ledger.Add(rule);
            if (ledger.Dirty) SaveAdventureData(row.AccountId, WithLedger(data, ledger));
        }
    }

    internal bool RecordAdventureDungeon(GameSession s,RecommendedWin03? recommended=null)
    {
        var row = s.Selected;
        if (row == null || row.AccountId != s.Account || !s.SettlementStarted || !s.SettlementPublished) return false;
        // FinishDarkAsync has already booked 9650 with the same key as the character reward.
        if (s.DungeonId==DarkDimensionCN.Trace && s.DarkRun is { Floor:0 }) return false;
        if (RaidProgressSaved(s)) return false;
        lock (_gate)
        {
            var data=AdventureData(row.AccountId);
            var next=PlanAdventureDungeon(s,row,data);
            if(recommended!=null)next=PlanRecommendedWin03(s,row,next,recommended);
            if (!ReferenceEquals(next,data) || recommended?.PassRank!=null)
                CommitRecommendedPass03(s,row,recommended,()=>
                {
                    SaveAdventureData(row.AccountId,next);
                    return row;
                });
            return recommended!=null;
        }
    }

    private static AdventureAccount PlanAdventureDungeon(GameSession s,CharRow row,AdventureAccount data)
    {
        var raid=EpicQuests.RaidResult.From(s);
        // Count the final clear only. Challenge goals cap out, while
        // the profile counters continue for the lifetime of the team.
        static int AddClear(int value, bool earned) => earned && value < int.MaxValue ? value + 1 : value;
        var old = data.Record;
        bool recommended = AdventureRules.RecommendedDungeon(s.DungeonId, row.Level);
        var record = new AdventureRecord(AddClear(old.Recommended, recommended),
            AddClear(old.Fiend, s.SpecialRunKind==12 && CosmoFiendWarRun.IsClassicRaid(s.DungeonId) &&
                s.CosmoFiend?.CompletedAt(s.DungeonId)==true && s.CosmoFiend.Credited(s.DungeonId,(uint)row.Id)),
            AddClear(old.Prey, s.SpecialRunKind==9 && s.DungeonId is 5003 or 291100397 &&
                s.Prey is { Finished:true, Failed:false, RaidComplete:true } bird &&
                bird.Credited(s.DungeonId,(uint)row.Id)),
            AddClear(old.Sirocco, raid.Raid == 6), AddClear(old.Ozma, raid.Raid == 7));
        var ledger = ChallengeLedger.Read(data.ChallengeState);
        var trace=s.DarkRun;
        bool flawless=s.DungeonId==DarkDimensionCN.Trace && trace!=null && trace.FlawlessTrace(s);
        int previousElite=ledger.Counts.GetValueOrDefault(225);
        foreach (var rule in ChallengeCatalog.Rules)
        {
            switch (rule.Kind)
            {
                // One comeback with three deployed escorts. A coin alone grants nothing.
                case "resurrection" when rule.Id==43 && trace is { Fallen:true } &&
                    s.PaidRevivalEntry==s.DungeonEnteredAt && trace.EliteClear(s):
                {
                    int before=ledger.Counts.GetValueOrDefault(rule.Id);
                    ledger.Add(rule);
                    if (before<ledger.Counts.GetValueOrDefault(rule.Id))
                        trace.ChallengeNotice=$"精锐救援 · 倒下后使用复活币，带队通关，累计 {before+1}/{rule.Goal} 次。";
                    break;
                }
                case "profer dungeon clear":
                    if (recommended) ledger.Add(rule);
                    break;
                case "specific dungeon clear":
                    if ((rule.Sub < 0 || s.DungeonDifficulty == rule.Sub) && rule.Conditions.Contains((int)s.DungeonId))
                        ledger.Add(rule);
                    break;
                case "darkdimension no die full apc" when flawless && rule.Id is 224 or 225:
                    ledger.Add(rule);
                    break;
                case "miang devil palace dungeon clear":
                    if (s.MiangRun is { Cleared: true } miang &&
                        miang.Compass.DungeonId == s.DungeonId && miang.Compass.Floor is >= 1 and <= 18)
                        ledger.Add(rule, miang.Compass.Floor);
                    break;
                case "prey clear":
                    // One paid raid member must personally clear all four sanctuaries.
                    // The shorter guide and normal routes still do not qualify.
                    if (s.SpecialRunKind == 9 && s.DungeonId == 5003 &&
                        s.Prey is { Finished: true, Failed: false, RaidComplete: true, CourtyardsCleared: 0 } prey &&
                        prey.Admission is { Paid: PreyRun.EntryCostItem, Members.Length: >0 } paid &&
                        (paid.Members.Length>1 || PreyRun.Sanctuaries.All(id=>prey.Credited(id,(uint)row.Id))) &&
                        paid.Members.Contains((row.Id,row.AccountId)) && !prey.Cleared.Contains(5002) &&
                        PreyRun.Sanctuaries.All(prey.Cleared.Contains) &&
                        prey.ClearedP2BossByChar.Contains((uint)row.Id))
                        ledger.Add(rule);
                    break;
                case "raid clear on player":
                    if (raid.Raid == rule.Main && s.DungeonId == 100000612 &&
                        (rule.Sub < 0 || raid.Chaos >= rule.Sub)) ledger.Add(rule);
                    break;
                case "raid clear without enter":
                    if (raid.Raid == rule.Main && s.DungeonId is >=100000269 and <=100000271 && s.Sirocco is { } run &&
                        run.ChallengeEntries.TryGetValue(row.Id, out var visited) &&
                        !rule.Conditions.Any(d => visited.Contains((uint)d))) ledger.Add(rule);
                    break;
            }
        }
        if (flawless && trace!=null && ledger.Counts.GetValueOrDefault(225)>previousElite)
            trace.ChallengeNotice=$"精锐满队 · 双路线全清，队长未倒下，累计 {ledger.Counts[225]}/70 次。";
        return ledger.Dirty || record!=old ? WithLedger(data with {Record=record},ledger) : data;
    }
}
