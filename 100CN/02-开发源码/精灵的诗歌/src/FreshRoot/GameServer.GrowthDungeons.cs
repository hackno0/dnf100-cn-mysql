using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;

namespace FreshRoot;

public sealed partial class GameServer
{
    private async Task<GrowthDungeons.Run> EnterGrowthDungeonAsync(Stream stream, GameSession s,
        uint dungeon, byte difficulty)
    {
        var rule = GrowthDungeons.Rules[dungeon];
        string reason = "area-or-event";
        int used = 0, fame = 0;
        if (GrowthCommandOpen(s) && s.Town == GrowthCommand.Town && s.Area == 1 &&
            CharStore.GetCompletedQuests(s.Selected).Contains(8895u))
        {
            reason = "solo-normal";
            if (difficulty == 0 && s.PartyId == 0 && s.SpecialRunKind == 0 &&
                s.MiangRun == null && s.GrowthRun == null)
            {
                fame = _store.EquippedFame(s.Selected,out _);
                reason = "fame";
                if (fame >= rule.Fame)
                {
                    var before = s.Selected;
                    var paid = _store.SpendGrowthEntry(before, dungeon, out used, out reason);
                    if (paid != null)
                    {
                        ApplyTicketRow(s, paid);
                        // N14 clears the last card immediately, then C16 publishes the same bag in N13.
                        await SendQuestInventoryChangesAsync(stream, s, before, paid);
                        // 与现有多迷宫地下城一致，每次入场只选一次，折返不重选。
                        var route = rule.Routes[Random.Shared.Next(rule.Routes.Length)];
                        _log.Write($"DIAG growth-entry char={paid.Id} dungeon={dungeon} maze={route.Maze} fame={fame} entries={used}/{rule.DailyLimit}");
                        return new GrowthDungeons.Run(paid.Id, route);
                    }
                }
            }
        }
        _log.Write($"DIAG growth-denied char={s.Selected?.Id} dungeon={dungeon} reason={reason} fame={fame}/{rule.Fame} entries={used}/{rule.DailyLimit}");
        await SendAsync(stream, s, 1, 16, Packets.Fail(20), "growth-entry-denied16");
        if (CurrentPlayer(s) && s.Phase == "Town")
        {
            string hint = reason switch
            {
                "area-or-event" when !BladeSongOpen() => "活动当前未开启。",
                "area-or-event" => "达到 100 级后，在赛丽亚房间与教官百鬼对话，再到成长支援司令部的地下城大厅进入。",
                "solo-normal" => "请退出队伍，在大厅单人选择普通难度。",
                "fame" => $"当前名望 {fame}，本图需要 {rule.Fame}。",
                "bound-character" => "请先将本账号指定的活动角色升至 100 级。",
                "daily-limit" when used >= rule.DailyLimit => $"本账号今天已用完本图 {rule.DailyLimit} 次入场机会，早上 6 点刷新。",
                "card" => "需要 1 张未锁定的成长数据卡。指定角色满级登录后，可在提升任务中领卡并从邮箱取出。",
                _ => "入场未能保存，请重新选图。"
            };
            await ActivityFeedbackAsync(stream, s, "成长加速 · " + hint);
        }
        return null;
    }

    private bool GrowthRoomActive(GameSession s) =>
        s.GrowthRun is { } run && s.Phase == "Dungeon" && CurrentPlayer(s) &&
        run.Character == s.Selected.Id && run.Path.Dungeon == s.DungeonId &&
        s.Room >= 0 && s.Room < run.Path.Rooms.Length && run.Path.Rooms[s.Room].Map == s.MapId;

    private (uint MapId, int Index) GrowthRoomTarget(GameSession s, byte x, byte y)
    {
        if (!GrowthRoomActive(s) || s.PlayerDead || s.SettlementStarted || !RoomClearedFor(s))
            return (0, -1);
        var rooms = s.GrowthRun.Path.Rooms;
        int next = Array.FindIndex(rooms, r => r.X == x && r.Y == y);
        if (next < 0 || Math.Abs(next - s.Room) != 1) return (0, -1);
        return (rooms[next].Map, next);
    }

    private bool GrowthBossDefeated(GameSession s) =>
        GrowthRoomActive(s) && s.MapId == s.GrowthRun.Path.Boss.Map &&
        s.GrowthRun.Path.Rooms.All(r => r.Monsters.Length == 0 ||
            (s.KilledByMap.TryGetValue(r.Map, out var dead) &&
             Packets.ClearedEnemyCount(r.Map, dead) == r.Monsters.Length));

    // 四图不生成普通结算卡、通关金币或随机装备。实际战利品由死亡掉落和拾取处理。
    private async Task PublishGrowthResultAsync(Stream stream, GameSession s, byte[] body)
    {
        s.FreeCardClaimed = true;
        s.CardRound = null;
        s.AutoCardDue = default;
        if (body.Length > 0)
        {
            uint elapsed = (uint)Math.Clamp((DateTimeOffset.UtcNow - s.DungeonEnteredAt).TotalMilliseconds,
                0, int.MaxValue);
            byte rank = body.Length > 10 ? body[10] : (byte)0;
            await SendAsync(stream, s, 0, 34, Packets.PlayResult((ushort)s.Selected.Id, elapsed, rank,
                [(ushort)s.Selected.Id]), "growth-result34");
            // Empty dictionary suppresses Packets.ClearReward's default equipment draw.
            await SendAsync(stream, s, 0, 35, Packets.ClearReward(0,
                partyRewards: new Dictionary<int, uint>()), "growth-no-cards35");
        }
        if (BladeSongOpen())
            await SendBladeSongInfoAsync(stream, s, _store.GetBladeSong(s.Account, s.Selected.Id));
        await SendAsync(stream, s, 0, 36, FatiguePacketFor(s), "growth-fatigue36");
        await SendAsync(stream, s, 0, 261, new byte[] { 1 }, "growth-return261");
    }

    private static void LeaveGrowthDungeon(GameSession s)
    {
        s.GrowthRun = null;
        // Preserve the last dungeon ID until the next selection, so a late C43
        // cannot fall through to the old tutorial gold pickup after teardown.
        s.MapId = 0;
        s.GroundDrops.Clear();
        s.RoomKills.Clear();
        s.KilledByMap.Clear();
        s.SettlementStarted = s.SettlementPublished = s.PlayerDead = s.FreeCardClaimed = false;
        s.AutoCardDue = default;
    }
}
