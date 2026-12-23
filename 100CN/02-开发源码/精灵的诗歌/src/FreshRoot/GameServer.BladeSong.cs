using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace FreshRoot;

// 2022 国服「成长加速作战！」沿用 songofbladespeceventscript.evt 和控制键 2107。
// 368 管理指定角色，851 管理提升任务。旧方法名和账号键保留，绝不写入旧路线的 blade_song。
public sealed partial class GameServer
{
    private const ushort BladeSongActivityId = BladeSongCatalog.ActivityId;

    // 领奖串行化，邮件与本期发放记录一起保存，角色已领标记供客户端显示。
    private readonly SemaphoreSlim _bladeSongClaimGate = new(1, 1);

    private bool BladeSongOpen() => BladeSongCatalog.IsOpen(Activities.Read());

    // 以名单里的稳定 ID 再查本账号。重复指定只回显，不能重置等级、领奖或投递。
    private bool RegisterGrowthCharacter(GameSession s, int index)
    {
        if (index < 0 || index >= s.Roster.Count || !s.Authed || !BladeSongOpen()) return false;
        int id = s.Roster[index].Id;
        if (id <= 0 || !(s.Phase == "CharacterList" && s.Selected == null ||
            s.Phase == "Town" && CurrentPlayer(s) && s.Selected.Id == id && s.PartyId == 0 &&
            s.SpecialRunKind == 0 && s.GrowthRun == null && s.AccelerationRun == null && s.MiangRun == null))
            return false;
        var target = _store.ListCharacters(s.Account).FirstOrDefault(c => c.Id == id && c.AccountId == s.Account);
        if (target == null) return false;
        var account = _store.GetBladeSong(s.Account);
        if (account.ForCharacter(id).CharId == id) return true;
        if (target.Level is < 1 or >= 100 || account.CharId != 0 && !ModCatalog.CollectionEnabled) return false;
        var member = account.RegisterCharacter(target,index);
        return _store.SaveBladeSong(member) || _store.GetBladeSong(s.Account,id).CharId == id;
    }

    // 本版选角只能标一个位置。典藏额外提供对当前角色的明确报名，仍经过同一校验。
    private async Task<bool> TryGrowthRegistrationAsync(Stream stream, GameSession s, byte[] body)
    {
        if (body.Length != 23 || body[0] is not (2 or 3) || s.Phase != "Town" ||
            !CurrentPlayer(s) || !ModCatalog.CollectionEnabled) return false;
        int at = 7;
        if (!NativeSocialText.Read(body,ref at,12,out string text) || at != body.Length ||
            text is not ("参加成长加速" or "转换成长加速")) return false;
        int id = s.Selected.Id;
        if (text == "转换成长加速")
        {
            var member = AccelerationParticipant(s);
            string reason = !BladeSongOpen() ? "活动未开启。" :
                s.Selected.Level >= 100 ? "已满级，请查看提升任务。" :
                member == null ? "请先指定本角色，或输入「参加成长加速」报名。" :
                member.HasAcceleration(id) ? "本角色已经转换，无需再次确认。" :
                !CanOfferAcceleration(s) ? "请单人回到支持转换的普通城镇后重试。" : "";
            if (reason.Length != 0) await ActivityFeedbackAsync(stream,s,"成长加速 · "+reason);
            else await PublishAccelerationEntryAsync(stream,s,reopen:true);
            return true;
        }
        if (!BladeSongOpen() || !RegisterGrowthCharacter(s,s.Roster.FindIndex(c => c.Id == id)))
        {
            await ActivityFeedbackAsync(stream,s,!BladeSongOpen() ? "成长加速 · 活动未开启。" :
                "成长加速 · 请用 1 至 99 级角色在普通城镇单人报名。");
            return true;
        }
        if (Clock03(s,id).AccelerationOffered || s.Selected.Level >= 100)
        {
            await ActivityFeedbackAsync(stream,s,"成长加速 · 本角色已参加，无需重复指定。");
            return true;
        }
        await PublishAccelerationEntryAsync(stream,s,refreshActor:true);
        await PublishBladeSongAsync(stream,s);
        return true;
    }

    // ---- noti1588 选角（9B）----
    // U8 首奖已发 + U8 已指定 + U32 角色下标（未参加 0xFFFFFFFF）
    // + U16 指定时初始等级 + U8 0。
    // 活动关着时发旧的未参加空包（与改动前一致，不惊动客户端）；
    // 开着时填真实状态，下标按 CharId 在当前名单里重算。
    private byte[] BladeSongRosterBody(GameSession s, int focusId = 0)
    {
        var body = new byte[9];
        BitConverter.GetBytes(0xFFFFFFFFu).CopyTo(body, 2);
        if (string.IsNullOrEmpty(s.Account) || !BladeSongOpen())
        {
            _log.Write($"DIAG blade-song roster1588 account={s.Account ?? "-"} open={BladeSongOpen()} state=hidden");
            return body;
        }
        // N1588 只有一个下标。典藏选角页保留报名入口，报名回执和进城时聚焦实际角色。
        if (focusId == 0 && ModCatalog.CollectionEnabled) return body;
        var state = _store.GetBladeSong(s.Account, focusId);
        if (focusId != 0 && state.CharId != focusId) return body;
        int index = state.CharId == 0 ? -1 : s.Roster.FindIndex(c => c.Id == state.CharId);
        body[0] = (byte)(state.FirstRewardSent ? 1 : 0);
        if (index >= 0)
        {
            body[1] = 1;
            BitConverter.GetBytes((uint)index).CopyTo(body, 2);
            BitConverter.GetBytes((ushort)state.InitialLevel).CopyTo(body, 6);
        }
        _log.Write($"DIAG blade-song roster1588 account={s.Account} open=True events=368,851 char={state.CharId} index={index} initialLevel={state.InitialLevel} firstReward={state.FirstRewardSent}");
        return body;
    }

    // ---- noti1589 进城（43B）+ noti2085 任务（808B）成对发 ----
    // 1589：U8 当前角色是否参加 + U16 已领等级奖励等级（不参加=0）
    // + U8 0 + U8 非首次=1/刚指定后首次=0 + 5B 0 + U8 引导偏好 + 32B 0。
    // 2085：U32 0 + U32 0 + 100×(U32 进度 + U8 已领 + 3B 0)，
    // 不参加时 100 行全 0。
    private async Task SendBladeSongInfoAsync(Stream stream, GameSession s, CharStore.BladeSongState state)
    {
        bool participating = s.Selected != null && state.CharId != 0 && s.Selected.Id == state.CharId;
        var info = new byte[43];
        info[0] = (byte)(participating ? 1 : 0);
        BitConverter.GetBytes((ushort)(participating ? state.ClaimedLevelReward : 0)).CopyTo(info, 1);
        info[4] = (byte)(participating && state.InfoFirstPending ? 0 : 1);
        info[10] = (byte)(participating && state.GuidePreference ? 1 : 0);
        await SendAsync(stream, s, 0, 1589, info, "blade-song-info1589");

        var missions = new byte[808];
        if (participating && s.Selected.Level >= 100)
        {
            foreach (var row in state.Missions)
            {
                int at = 8 + row.Id * 8;
                BitConverter.GetBytes((uint)Math.Max(0, row.Progress)).CopyTo(missions, at);
                missions[at + 4] = (byte)(row.Claimed ? 1 : 0);
            }
        }
        await SendAsync(stream, s, 0, 2085, missions, "blade-song-missions2085");
        _log.Write($"DIAG blade-song publish1589-2085 account={s.Account} char={s.Selected?.Id} participating={participating} first={info[4] == 0} claimedLevel={(participating ? state.ClaimedLevelReward : 0)} guide={state.GuidePreference}");
    }

    // 进城发布（TownBurstAsync 末尾调用，仿 PublishBattlePassAsync 的门控：
    // 活动关着或不是当前在线角色就不发新包）。
    private async Task PublishBladeSongAsync(Stream stream, GameSession s)
    {
        if (!CurrentPlayer(s) || !BladeSongOpen()) return;
        if (ModCatalog.CollectionEnabled)
            await SendAsync(stream,s,0,1588,BladeSongRosterBody(s,s.Selected.Id),"growth-current1588");
        var state = _store.GetBladeSong(s.Account, s.Selected.Id);
        if (s.Selected.Id == state.CharId && state.CharId != 0)
        {
            // levelupandspecevent.evt 的 [first login reward] 在指定角色首次进城时发。
            // 仅新注册待发记录可重试，旧档无待发位不补发。
            if (state.GrowthWelcomePending && !state.FirstRewardSent)
                await DeliverGrowthWelcomeAsync(stream,s, state);
            if (CharStore.PendingGrowthJobMail(s.Selected))
                await DeliverGrowthJobMailAsync(stream,s,state);
            bool changed = RefreshBladeSongProgress(state, s.Selected, enteredTown: true);
            changed |= await RecoverGrowthReceiptsAsync(s, state);
            if (state.InfoFirstPending)
            {
                // 首次标志在本次下发里用掉（字节 4=0），发完清掉并存。
                await SendBladeSongInfoAsync(stream, s, state);
                state.InfoFirstPending = false;
                if (!_store.SaveBladeSong(state))
                    _log.Write($"DIAG blade-song publish-save-failed account={s.Account} char={s.Selected.Id}");
                return;
            }
            if (changed && !_store.SaveBladeSong(state))
                _log.Write($"DIAG blade-song town-progress-save-failed char={s.Selected.Id}");
        }
        await SendBladeSongInfoAsync(stream, s, state);
    }

    // N108 重新开放和跨日只同步任务面板。不能消耗首次进城、补登录或发放礼盒。
    private async Task RefreshGrowthWindowAsync(Stream stream, GameSession s)
    {
        if (!CurrentPlayer(s) || s.Phase != "Town" || !BladeSongOpen()) return;
        var state = _store.GetBladeSong(s.Account, s.Selected?.Id ?? 0);
        if (s.Selected.Id == state.CharId && state.CharId > 0 && s.Selected.Level >= 100)
        {
            bool changed = RefreshBladeSongProgress(state, s.Selected);
            changed |= await RecoverGrowthReceiptsAsync(s, state);
            if (changed && !_store.SaveBladeSong(state))
            {
                _log.Write($"DIAG growth-window refresh deferred char={state.CharId}");
                state = _store.GetBladeSong(s.Account, s.Selected?.Id ?? 0);
            }
        }
        if (CurrentPlayer(s) && s.Phase == "Town" && state.AccountId == s.Account && BladeSongOpen())
            await SendBladeSongInfoAsync(stream, s, state);
    }

    // If a mailbox write succeeded just before shutdown, the account marker may lag.
    // Recover only consecutive paid tiers and actual delivery receipts from this period.
    // Never infer an action, a dungeon clear or a missing prerequisite from a letter.
    private async Task<bool> RecoverGrowthReceiptsAsync(GameSession s, CharStore.BladeSongState state)
    {
        if (state.CharId <= 0 || state.CharId != s.Selected?.Id || state.AccountId != s.Account) return false;
        AuctionState auction;
        try { auction = await EnsureAuctionStateAsync(); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidDataException or System.Text.Json.JsonException)
        {
            _log.Write($"DIAG growth-receipt-recovery-deferred char={state.CharId}");
            return false;
        }
        await _auctionLock.WaitAsync();
        try
        {
            if (!CurrentPlayer(s) || s.Selected.Id != state.CharId || s.Account != state.AccountId ||
                auction.BladeSongDeliveries is not { Count: > 0 } sent) return false;
            bool changed = false;
            while (BladeSongCatalog.NextLevelReward(state.InitialLevel, state.ClaimedLevelReward, s.Selected.Level)
                   is { } tier && sent.TryGetValue($"{state.DeliveryScope}/level/{tier.Level}", out var stamp) && stamp == "")
            {
                state.ClaimedLevelReward = tier.Level;
                changed = true;
            }
            if (s.Selected.Level < 100) return changed;
            var now = DateTimeOffset.UtcNow;
            string day = CharStore.DungeonCountsDay(now), week = CharStore.DungeonCountsWeek(now);
            if (state.MissionDay != day || state.MissionWeek != week) return changed;
            foreach (var mission in BladeSongCatalog.Missions)
            {
                var row = state.Mission(mission.Id);
                if (row.Claimed || mission.RewardItem <= 0 || mission.RewardCount <= 0 ||
                    row.Progress < mission.Target || !GrowthPrerequisiteMet(state, mission)) continue;
                string current = mission.ResetType switch { 1 => day, 2 => week, _ => "" };
                if (!sent.TryGetValue($"{state.AccountId}/{state.CharId}/{mission.Id}", out var period)
                    || period != current) continue;
                row.Claimed = true;
                changed = true;
            }
            return changed;
        }
        finally { _auctionLock.Release(); }
    }

    // 登录取绑定角色实际进城，结算取服务器确认的单次通关。查询或领奖不能增加通关次数。
    private static bool RefreshBladeSongProgress(CharStore.BladeSongState state, CharRow row,
        bool enteredTown = false, uint dungeon = 0, int raid = 0, int actionMission = 0)
    {
        // 4 月 21 日活动的 851 提升任务在指定角色达到 100 级后开放。
        if (row == null || row.Level < 100 || state.CharId == 0 || state.CharId != row.Id ||
            state.AccountId != row.AccountId) return false;
        var now = DateTimeOffset.UtcNow;
        string day = CharStore.DungeonCountsDay(now);
        string week = CharStore.DungeonCountsWeek(now);
        bool newDay = string.CompareOrdinal(day, state.MissionDay) > 0;
        bool newWeek = string.CompareOrdinal(week, state.MissionWeek) > 0;
        bool changed = newDay || newWeek;
        int stage = CharStore.GetGrowType(row) >> 4;
        var completed = CharStore.GetCompletedQuests(row).ToHashSet();
        var equipment = CharStore.GetEquipment(row);
        foreach (var mission in BladeSongCatalog.Missions)
        {
            var stored = state.Mission(mission.Id);
            if ((mission.ResetType == 1 && newDay && !string.IsNullOrEmpty(state.MissionDay)) ||
                (mission.ResetType == 2 && newWeek && !string.IsNullOrEmpty(state.MissionWeek)))
            {
                stored.Progress = 0;
                stored.Claimed = false;
            }
            // [enable mission reward] 只在领奖时核对。累计 1/5/30/... 次取同一次真实通关。
            int derived = mission.Type switch
            {
                "daily login" when enteredTown => 1,
                "character levelup" => row.Level,
                "character awakening" => mission.Conditions.Length > 0 && stage >= mission.Conditions[0] ? 1 : 0,
                "clear quest" => mission.Conditions.Any(c => completed.Contains((uint)c)) ? 1 : 0,
                "equip item" => equipment.Any(e => e.ItemId > 0 && mission.Conditions.Contains(e.EquipSlot)) ? 1 : 0,
                "dungeon clear" when dungeon > 0 && stored.Progress < mission.Target &&
                    mission.Conditions.Any(id => id == dungeon) => stored.Progress + 1,
                "clear proper dungeon" when dungeon > 0 && stored.Progress < mission.Target &&
                    AdventureRules.RecommendedDungeon(dungeon, row.Level) => stored.Progress + 1,
                "clear raid" when raid > 0 && stored.Progress < mission.Target &&
                    mission.Conditions.Contains(raid) => stored.Progress + 1,
                // 只接已确认成功的操作。学习技能、完成觉醒、穿戴普通装备均不可代算。
                "use awakening skill" when mission.Id == actionMission &&
                    mission.Conditions.Length == 1 && stage >= mission.Conditions[0] => 1,
                "set switching skill" when mission.Id == actionMission => 1,
                _ => stored.Progress,
            };
            if (derived > stored.Progress) { stored.Progress = derived; changed = true; }
        }
        if (newDay) state.MissionDay = day;
        if (newWeek) state.MissionWeek = week;
        // 按原表顺序先计算 6、11，再计算 16。任务 17 自身没有物品，领奖条件
        // 写在 17 上，实际奖品在汇总行 16，不能一到满级便跳过 11。
        foreach (var mission in BladeSongCatalog.Missions.Where(m => m.Type == "clear mission"))
        {
            var stored = state.Mission(mission.Id);
            if (stored.Claimed) continue;
            int derived = mission.Conditions.Count(id =>
            {
                var sub = BladeSongCatalog.MissionById(id);
                if (sub == null) return false;
                var child = state.Mission(id);
                return child.Claimed || (child.Progress >= sub.Target &&
                    (sub.RewardItem > 0 || GrowthPrerequisiteMet(state, sub)));
            });
            // 旧版本可能在 11 未完成时提前点亮 16。只纠正尚未领取的汇总行。
            if (derived > stored.Progress || (mission.Id == 16 && derived != stored.Progress))
            {
                stored.Progress = derived;
                changed = true;
            }
        }
        return changed;
    }

    private static bool GrowthPrerequisiteMet(CharStore.BladeSongState state, BladeSongCatalog.Mission mission)
    {
        // 沿用前置达标判定。继续检查上一阶段，防止未解锁的汇总行使后续阶段提前可领。
        while (mission.EnableMissionReward >= 0)
        {
            var previous = BladeSongCatalog.MissionById(mission.EnableMissionReward);
            if (previous == null) return false;
            var row = state.Mission(previous.Id);
            if (row.Claimed) return true;
            if (row.Progress < previous.Target) return false;
            mission = previous;
        }
        return true;
    }

    // 仅由实际技能施放、Buff 强化登记成功后的服务端处理调用，不接受客户端直接指定任务编号。
    private async Task RecordGrowthMissionActionAsync(Stream stream, GameSession s, int missionId)
    {
        if (missionId is not (13 or 15 or 22) || !CurrentPlayer(s) || s.Selected.Level < 100 ||
            !BladeSongOpen()) return;
        var state = _store.GetBladeSong(s.Account, s.Selected?.Id ?? 0);
        if (!RefreshBladeSongProgress(state, s.Selected, actionMission: missionId)) return;
        if (!_store.SaveBladeSong(state))
        {
            _log.Write($"DIAG growth-action-save-failed char={s.Selected.Id} mission={missionId}");
            return;
        }
        if (s.Phase == "Town") await SendBladeSongInfoAsync(stream, s, state);
    }

    internal static bool PlanGrowthClear(CharStore.BladeSongState state,GameSession s)
    {
        int raid=EpicQuests.RaidResult.From(s).Raid;
        // 活动要求任意模式。剧情任务仍按各自的原版条件。
        if (s.SpecialRunKind==8 && s.DungeonId is 400001555 or 400001560 &&
            s.Ozma?.CompletedAt(s.DungeonId)==true) raid=7;
        return RefreshBladeSongProgress(state,s.Selected,dungeon:s.DungeonId,raid:raid);
    }

    private bool RecordBladeSongClear(GameSession s)
    {
        if (!s.SettlementStarted || s.SettlementPublished || !CurrentPlayer(s) ||
            s.Selected.Level < 100 || !BladeSongOpen()) return true;
        if (CharStore.RaidProgressSaved(s)) return true;
        var state=_store.GetBladeSong(s.Account, s.Selected?.Id ?? 0);
        if (!PlanGrowthClear(state,s) || _store.SaveBladeSong(state)) return true;
        _log.Write($"DIAG blade-song clear-save-failed char={s.Selected.Id} dungeon={s.DungeonId}");
        return false;
    }

    // 在佩戴后立即记下勋章任务，避免下一次开面板前又卸下造成漏记。
    private async Task UpdateBladeSongTownMissionsAsync(Stream stream, GameSession s, CharRow before, ushort op)
    {
        if (before == null || before.Id != s.Selected?.Id ||
            (before.StateJson == s.Selected.StateJson && before.Level == s.Selected.Level) ||
            s.Phase != "Town" || !CurrentPlayer(s) || s.Selected.Level < 100 || !BladeSongOpen()) return;
        if (op == 19 && !CharStore.GetEquipment(s.Selected).Any(e => e.EquipSlot == 32 && e.ItemId > 0)) return;
        var state = _store.GetBladeSong(s.Account, s.Selected?.Id ?? 0);
        if (!RefreshBladeSongProgress(state, s.Selected)) return;
        if (_store.SaveBladeSong(state)) await SendBladeSongInfoAsync(stream, s, state);
        else _log.Write($"DIAG blade-song mission-save-failed char={s.Selected.Id} op={op}");
    }

    // ---- cmd680/681 应答 ----
    // 成功 45B：U8 1 + U32 活动号 + U32（偏好动作=1 否则 0）
    // + U32 偏好值 + 32B 0。
    // 失败：U8 0 + U16 19 + U32 活动号；cmd681 共 47B（再加 40B 0），
    // cmd680 共 7B。
    private async Task SendBladeSongReplyAsync(Stream stream, GameSession s, ushort op, bool ok,
        bool preferenceAction = false, uint preferenceValue = 0, uint eventId = 851)
    {
        byte[] body;
        if (ok)
        {
            body = new byte[45];
            body[0] = 1;
            BitConverter.GetBytes(eventId).CopyTo(body, 1);
            BitConverter.GetBytes(preferenceAction ? 1u : 0u).CopyTo(body, 5);
            BitConverter.GetBytes(preferenceValue).CopyTo(body, 9);
        }
        else
        {
            body = new byte[op == 681 ? 47 : 7];
            body[0] = 0;
            BitConverter.GetBytes((ushort)19).CopyTo(body, 1);
            BitConverter.GetBytes(eventId).CopyTo(body, 3);
        }
        await SendAsync(stream, s, 1, op, body, ok ? $"blade-song-reply{op}" : $"blade-song-reject{op}");
    }

    private static uint[] BladeSongFields(byte[] body)
    {
        var fields = new uint[body.Length / 4];
        for (int i = 0; i < fields.Length; i++) fields[i] = BitConverter.ToUInt32(body, i * 4);
        return fields;
    }

    // ---- cmd681 EVENT_REQUEST ----
    // 本版 012AEB54 指定角色 [368,1,下标,0]，012AEADD 引导 [368,2,偏好]。
    // 0059120F 查询提升任务 [851,0,16]。2107 只作本地开关键，不能串写绑定。
    private async Task HandleBladeSongRequestAsync(Stream stream, GameSession s, byte[] body)
    {
        var f = BladeSongFields(body);
        _log.Write($"DIAG blade-song cmd681 account={s.Account ?? "-"} phase={s.Phase} len={body.Length} fields=[{string.Join(",", f)}] hex={Convert.ToHexString(body)}");
        if (f.Length == 0 || (f[0] != 368 && f[0] != 851 && f[0] != BladeSongActivityId)) return;
        uint replyEvent = f[0];
        if (!s.Authed || string.IsNullOrEmpty(s.Account) || !BladeSongOpen())
        {
            await SendBladeSongReplyAsync(stream, s, 681, false, eventId: replyEvent);
            return;
        }

        if (replyEvent == 368 && body.Length == 16 && f[1] == 1 && f[3] == 0)
        {
            int index = f[2] <= int.MaxValue ? (int)f[2] : -1;
            bool ok = RegisterGrowthCharacter(s,index);
            int targetId = ok ? s.Roster[index].Id : 0;
            _log.Write($"DIAG growth register index={index} char={targetId} ok={ok}");
            if (ok)
                await SendAsync(stream,s,0,1588,BladeSongRosterBody(s,targetId),"blade-song-register1588");
            await SendBladeSongReplyAsync(stream,s,681,ok,eventId:replyEvent);
            if (ok && CurrentPlayer(s) && s.Phase == "Town" && s.Selected.Id == targetId &&
                !Clock03(s,targetId).AccelerationOffered)
            {
                await PublishAccelerationEntryAsync(stream,s,refreshActor:true);
                await PublishBladeSongAsync(stream,s);
            }
            return;
        }

        if (replyEvent == 368 && body.Length == 12 && f[1] == 2 && f[2] <= 1)
        {
            var state = _store.GetBladeSong(s.Account, s.Selected?.Id ?? 0);
            state.GuidePreference = f[2] == 1;
            bool ok = CurrentPlayer(s) && state.CharId == s.Selected.Id && _store.SaveBladeSong(state);
            _log.Write($"DIAG blade-song preference account={s.Account} value={f[2]} ok={ok}");
            await SendBladeSongReplyAsync(stream, s, 681, ok, preferenceAction: true, preferenceValue: f[2], eventId: replyEvent);
            return;
        }

        if (replyEvent == 851 && body.Length == 12 && f[1] == 0 && f[2] == 16)
        {
            var state = _store.GetBladeSong(s.Account, s.Selected?.Id ?? 0);
            if (CurrentPlayer(s) && RefreshBladeSongProgress(state, s.Selected) && !_store.SaveBladeSong(state))
            {
                _log.Write($"DIAG blade-song query-save-failed char={s.Selected.Id}");
                await SendBladeSongReplyAsync(stream, s, 681, false, eventId: replyEvent);
                return;
            }
            await SendBladeSongInfoAsync(stream, s, state);
            await SendBladeSongReplyAsync(stream, s, 681, true, eventId: replyEvent);
            return;
        }

        _log.Write($"DIAG blade-song cmd681-unmatched account={s.Account} len={body.Length} fields=[{string.Join(",", f)}]");
        await SendBladeSongReplyAsync(stream, s, 681, false, eventId: replyEvent);
    }

    // 首盒与任务共用发放记录，单独使用账号级键。待发位和指定角色在首次绑定时一并保存。
    // CN100 levelacceleration.etc [select job send reward item] and
    // etc.chn.str level_acc_select_job_reward_title / level_acc_select_job_reward_message.
    private async Task DeliverGrowthJobMailAsync(Stream stream,GameSession s,CharStore.BladeSongState state)
    {
        if (state.CharId<=0 || s.Selected?.Id!=state.CharId || state.AccountId!=s.Account ||
            !CharStore.PendingGrowthJobMail(s.Selected)) return;
        var auction=await EnsureAuctionStateAsync();
        bool alreadySent,persisted;
        await _auctionLock.WaitAsync();
        try
        {
            if (!CurrentPlayer(s) || s.Selected.Id!=state.CharId || s.Account!=state.AccountId ||
                !BladeSongOpen() || !CharStore.PendingGrowthJobMail(s.Selected)) return;
            persisted=TryDeliverGrowthMail(auction,state,$"{state.AccountId}/{state.CharId}/select-job","",
                10308573,1,"",out alreadySent,"系统",
                "冒险家， 祝贺你完成了转职。 为了帮助你更好的冒险， 我送了你一个装备礼盒。\n希望今后你能继续快速成长！");
            if (persisted)
            {
                var saved=_store.FinishGrowthJobMail(s.Selected);
                if (saved!=null) ApplyTicketRow(s,saved);
                else _log.Write($"DIAG growth-job receipt-pending char={state.CharId}");
            }
        }
        finally { _auctionLock.Release(); }
        if (!persisted)
        {
            _log.Write($"DIAG growth-job mail-save-deferred char={state.CharId}");
            await ActivityFeedbackAsync(stream,s,"成长加速 · 转职装备礼盒未能寄出，已保留资格，下次进城重试。");
            return;
        }
        if (!alreadySent && CurrentPlayer(s) && s.Selected.Id==state.CharId)
        {
            await AlarmMailboxAsync(state.CharId);
            await GrowthMailNoticeAsync(stream,s,"首次转职",state.CharId,10308573,1,false);
        }
    }

    private async Task DeliverGrowthWelcomeAsync(Stream stream,GameSession s, CharStore.BladeSongState state)
    {
        if (!state.GrowthWelcomePending || state.FirstRewardSent || state.CharId <= 0) return;
        var auction = await EnsureAuctionStateAsync();
        bool alreadySent,persisted;
        await _auctionLock.WaitAsync();
        try
        {
            if (!CurrentPlayer(s) || s.Selected.Id != state.CharId ||
                s.Account != state.AccountId || !BladeSongOpen()) return;
            persisted=TryDeliverGrowthMail(auction, state, $"{state.DeliveryScope}/welcome", "",
                BladeSongCatalog.GrowthWelcomeBox, 1, "", out alreadySent);
        }
        finally { _auctionLock.Release(); }
        if (!persisted)
        {
            _log.Write($"DIAG growth-welcome mail-save-failed char={state.CharId}");
            await ActivityFeedbackAsync(stream,s,"成长加速 · 专享礼盒未能寄出，已保留资格，下次进城重试。");
            return;
        }
        state.FirstRewardSent = true;
        state.GrowthWelcomePending = false;
        if (!_store.SaveBladeSong(state))
            _log.Write($"DIAG growth-welcome mark-failed char={state.CharId} mailAlreadySent=True");
        if (!alreadySent && CurrentPlayer(s) && s.Selected.Id == state.CharId)
        {
            await AlarmMailboxAsync(state.CharId);
            await GrowthMailNoticeAsync(stream,s,"指定角色",state.CharId,BladeSongCatalog.GrowthWelcomeBox,1,false);
        }
    }

    // 调用方持有 _auctionLock。即使角色存档写入前中断，邮件取走后也能凭发放记录补标记。
    private bool TryDeliverBladeSongReward(AuctionState auction, CharStore.BladeSongState state,
        BladeSongCatalog.Mission mission, out bool alreadySent)
    {
        alreadySent = false;
        var now = DateTimeOffset.UtcNow;
        string period = mission.ResetType switch
        {
            1 => CharStore.DungeonCountsDay(now),
            2 => CharStore.DungeonCountsWeek(now),
            _ => ""
        };
        // 排队中途跨期，不能把上一期达标进度用于新一期领奖。
        if ((mission.ResetType == 1 && state.MissionDay != period) ||
            (mission.ResetType == 2 && state.MissionWeek != period)) return false;

        string key = $"{state.AccountId}/{state.CharId}/{mission.Id}";
        string oldTitle = $"刃影之歌任务奖励（任务{mission.Id}）";
        if (period.Length != 0) oldTitle += " " + period;
        return TryDeliverGrowthMail(auction, state, key, period, mission.RewardItem,
            mission.RewardCount, oldTitle, out alreadySent);
    }

    private bool TryDeliverGrowthMail(AuctionState auction, CharStore.BladeSongState state,
        string key, string period, int item, int quantity, string oldTitle, out bool alreadySent,
        string title=BladeSongCatalog.GrowthTitle, string message=BladeSongCatalog.GrowthMailBody)
    {
        var receipts = auction.BladeSongDeliveries ??= new();
        bool hadReceipt = receipts.TryGetValue(key, out var previous);
        if (hadReceipt && string.CompareOrdinal(previous, period) >= 0)
        {
            alreadySent = true;
            return previous == period;
        }

        // 兼容尚无发放记录的旧邮件。只有同一账号、角色、任务、周期的邮件才可补记。
        alreadySent = oldTitle.Length != 0 && auction.Mails.Any(m => m.ToCharId == state.CharId &&
            m.ToAccount == state.AccountId && m.Sender == "刃影之歌" && m.Title == oldTitle);
        var nextId = auction.NextId;
        int count = auction.Mails.Count;
        bool saved = false;
        try
        {
            receipts[key] = period;
            if (!alreadySent)
                AppendAuctionMail(auction, state.CharId, state.AccountId, title,
                    title, message,
                    0, 0, new List<(long, long)> { (item, quantity) }, deferSave: true);
            saved = SaveAuctionState(auction);
            return saved;
        }
        finally
        {
            if (!saved)
            {
                if (hadReceipt) receipts[key] = previous!;
                else receipts.Remove(key);
                if (auction.Mails.Count > count) auction.Mails.RemoveAt(count);
                auction.NextId = nextId;
            }
        }
    }

    // S100 的 cmd680 [368,1] 是主动领取等级礼盒，参数 1 是领取动作，不是等级。
    // 每次只取当前可领的下一档。旧档的已领最高档继续有效，邮件回执独立于 851 任务。
    private async Task HandleGrowthLevelRewardAsync(Stream stream, GameSession s)
    {
        await _bladeSongClaimGate.WaitAsync();
        try
        {
            if (!CurrentPlayer(s) || !BladeSongOpen())
            {
                await SendBladeSongReplyAsync(stream, s, 680, false, eventId: 368);
                return;
            }
            var state = _store.GetBladeSong(s.Account, s.Selected?.Id ?? 0);
            var reward = state.CharId != 0 && s.Selected.Id == state.CharId
                ? BladeSongCatalog.NextLevelReward(state.InitialLevel, state.ClaimedLevelReward, s.Selected.Level)
                : null;
            if (reward == null)
            {
                _log.Write($"DIAG growth-level unavailable char={s.Selected.Id} initial={state.InitialLevel} current={s.Selected.Level} claimed={state.ClaimedLevelReward}");
                await SendBladeSongReplyAsync(stream, s, 680, false, eventId: 368);
                var pending=BladeSongCatalog.NextLevelReward(state.InitialLevel,state.ClaimedLevelReward,100);
                await ActivityFeedbackAsync(stream,s,state.CharId!=s.Selected.Id
                    ? "成长加速 · 仅指定的活动角色可领取等级奖励。"
                    : pending==null ? "成长加速 · 当前角色的等级奖励已全部领取，请查看邮箱。"
                    : $"成长加速 · 下一档为 Lv.{pending.Level}，达到等级后再领取。");
                return;
            }

            var auction = await EnsureAuctionStateAsync();
            bool alreadySent = false, persisted;
            await _auctionLock.WaitAsync();
            try
            {
                persisted = CurrentPlayer(s) && s.Selected.Id == state.CharId && s.Account == state.AccountId &&
                    s.Selected.Level >= reward.Level && BladeSongOpen() &&
                    TryDeliverGrowthMail(auction, state, $"{state.DeliveryScope}/level/{reward.Level}", "",
                        reward.Item, reward.Count, "", out alreadySent);
            }
            finally { _auctionLock.Release(); }
            if (!persisted)
            {
                await SendBladeSongReplyAsync(stream, s, 680, false, eventId: 368);
                await ActivityFeedbackAsync(stream,s,"成长加速 · 等级奖励未能寄出。请确认活动和指定角色，重新打开窗口领取。");
                return;
            }

            // 邮件与回执先落盘。若角色进度保存中断，下一次同档请求只会修复已领标记。
            state.ClaimedLevelReward = reward.Level;
            RefreshBladeSongProgress(state, s.Selected);
            if (!_store.SaveBladeSong(state))
                _log.Write($"DIAG growth-level mark-failed char={state.CharId} level={reward.Level} mailAlreadySent=True");
            _log.Write($"DIAG growth-level claim char={state.CharId} level={reward.Level} item={reward.Item} existing={alreadySent}");
            if (!alreadySent) await AlarmMailboxAsync(state.CharId);
            await SendBladeSongInfoAsync(stream, s, state);
            await SendBladeSongReplyAsync(stream, s, 680, true, eventId: 368);
            await GrowthMailNoticeAsync(stream,s,$"Lv.{reward.Level}",state.CharId,reward.Item,reward.Count,alreadySent);
        }
        finally { _bladeSongClaimGate.Release(); }
    }

    // ---- cmd680 EVENT_REWARD ----
    // 原生 851 任务行 1 是每日登录，不能与 368 的等级奖励混用。
    // 012AEBD6 领取等级档 [368,1]，0059119C 领取任务 [851,任务号]。
    private async Task HandleBladeSongRewardAsync(Stream stream, GameSession s, byte[] body)
    {
        var f = BladeSongFields(body);
        _log.Write($"DIAG blade-song cmd680 account={s.Account ?? "-"} phase={s.Phase} len={body.Length} fields=[{string.Join(",", f)}] hex={Convert.ToHexString(body)}");
        if (f.Length == 0 || (f[0] != 368 && f[0] != 851 && f[0] != BladeSongActivityId)) return;
        if (f[0] == BladeSongActivityId || body.Length != 8 || !CurrentPlayer(s) || !BladeSongOpen())
        {
            await SendBladeSongReplyAsync(stream, s, 680, false, eventId: f[0]);
            return;
        }
        if (f[0] == 368)
        {
            if (f[1] == 1) await HandleGrowthLevelRewardAsync(stream, s);
            else await SendBladeSongReplyAsync(stream, s, 680, false, eventId: 368);
            return;
        }

        int missionId = f[1] <= int.MaxValue ? (int)f[1] : -1;
        var mission = BladeSongCatalog.MissionById(missionId);
        if (mission == null)
        {
            await SendBladeSongReplyAsync(stream, s, 680, false);
            await ActivityFeedbackAsync(stream,s,"成长加速 · 未找到这项奖励，请重新打开提升任务窗口。");
            return;
        }

        await _bladeSongClaimGate.WaitAsync();
        try
        {
            if (!CurrentPlayer(s) || !BladeSongOpen())
            {
                await SendBladeSongReplyAsync(stream, s, 680, false);
                return;
            }
            var state = _store.GetBladeSong(s.Account, s.Selected?.Id ?? 0);
            bool participating = state.CharId != 0 && s.Selected.Id == state.CharId && s.Selected.Level >= 100;
            bool changed = participating && RefreshBladeSongProgress(state, s.Selected);
            var row = state.Mission(missionId);
            // [enable mission reward] 前置：按前置任务已达标（完成）读，
            // 还是要前置已领才解锁，原文没写，待实测。
            bool prerequisiteOk = GrowthPrerequisiteMet(state, mission);
            bool ok = participating && !row.Claimed && row.Progress >= mission.Target
                && mission.RewardItem > 0 && mission.RewardCount > 0 && prerequisiteOk;
            _log.Write($"DIAG blade-song claim account={s.Account} char={s.Selected.Id} mission={missionId} participating={participating} progress={row.Progress}/{mission.Target} claimed={row.Claimed} prerequisite={mission.EnableMissionReward}/{prerequisiteOk} item={mission.RewardItem}x{mission.RewardCount} ok={ok}");
            if (!ok)
            {
                if (changed && !_store.SaveBladeSong(state))
                    _log.Write($"DIAG blade-song rejected-claim-progress-save-failed char={s.Selected.Id}");
                await SendBladeSongReplyAsync(stream, s, 680, false);
                string reason=!participating ? "需要指定角色达到 100 级。" :
                    row.Claimed ? "本次奖励已领取，请查看角色邮箱。" :
                    !prerequisiteOk ? "请先完成上一阶段的任务。" :
                    row.Progress<mission.Target ? $"当前进度 {row.Progress}/{mission.Target}，尚未达成。" :
                    "这项条件用于阶段进度，没有单独奖励。";
                await ActivityFeedbackAsync(stream,s,"成长加速 · "+reason);
                return;
            }

            var auction = await EnsureAuctionStateAsync();
            bool mailExists = false, persisted;
            await _auctionLock.WaitAsync();
            try
            {
                persisted = CurrentPlayer(s) && s.Selected.Id == state.CharId && s.Account == state.AccountId &&
                    BladeSongOpen() && TryDeliverBladeSongReward(auction, state, mission, out mailExists);
            }
            finally { _auctionLock.Release(); }
            if (!persisted)
            {
                await SendBladeSongReplyAsync(stream, s, 680, false);
                await ActivityFeedbackAsync(stream,s,"成长加速 · 未能确认奖励寄送。请刷新任务窗口后重试，已有寄送记录不会重发。");
                return;
            }
            if (mailExists)
                _log.Write($"DIAG blade-song claim-mail-dedup account={s.Account} char={s.Selected.Id} mission={missionId}");

            row.Claimed = true;
            if (!_store.SaveBladeSong(state))
                _log.Write($"DIAG blade-song claim-mark-failed account={s.Account} char={s.Selected.Id} mission={missionId} mailAlreadySent=True");

            // 顺序按证据：邮件提醒 -> 1589+2085 -> cmd680 应答。
            // （证据里的“邮件列表 noti”在本服没有对应下发包，只有
            // noti99 邮箱提醒，缺口待实测。）
            if (!mailExists) await AlarmMailboxAsync(state.CharId);
            await SendBladeSongInfoAsync(stream, s, state);
            await SendBladeSongReplyAsync(stream, s, 680, true);
            await GrowthMailNoticeAsync(stream,s,"提升任务",state.CharId,mission.RewardItem,mission.RewardCount,mailExists);
        }
        finally { _bladeSongClaimGate.Release(); }
    }
}
