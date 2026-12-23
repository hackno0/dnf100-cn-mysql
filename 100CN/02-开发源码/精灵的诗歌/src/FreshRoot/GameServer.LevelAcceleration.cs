using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;

namespace FreshRoot;

public sealed partial class GameServer
{
    private bool CanEnterAcceleration(GameSession s, LevelAcceleration.Route route) =>
        CurrentPlayer(s) && s.Phase == "Town" && s.SpecialRunKind == 0 && s.PartyId == 0 &&
        s.GrowthRun == null && s.MiangRun == null && s.AccelerationRun == null &&
        route.Levels.Contains(s.Selected.Level) && BladeSongOpen() &&
        _store.GetBladeSong(s.Account, s.Selected.Id).HasAcceleration(s.Selected.Id);

    private bool AccelerationRoomActive(GameSession s) =>
        s.AccelerationRun is { } run && CurrentPlayer(s) && s.Selected.Id == run.Character &&
        s.Phase == "Dungeon" && s.DungeonId == run.Route.Dungeon &&
        s.Room >= 0 && s.Room < run.Route.Rooms.Length && run.Route.Rooms[s.Room].Map == s.MapId;

    private (uint MapId, int Index) AccelerationRoomTarget(GameSession s, byte x, byte y)
    {
        if (!AccelerationRoomActive(s) || s.PlayerDead || s.SettlementStarted || !RoomClearedFor(s))
            return (0, -1);
        var rooms = s.AccelerationRun.Route.Rooms;
        int next = Array.FindIndex(rooms, r => r.X == x && r.Y == y);
        if (next < 0 || !LevelAcceleration.Connected(rooms[s.Room], rooms[next])) return (0, -1);
        return (rooms[next].Map, next);
    }

    private bool AccelerationBossDefeated(GameSession s) =>
        AccelerationRoomActive(s) && s.MapId == s.AccelerationRun.Route.Boss && RoomClearedFor(s);

    // [disable clear reward] 和 [reward card] 0：只走本图原始固定通关经验，不进普通翻牌流程。
    private async Task PublishAccelerationResultAsync(Stream stream, GameSession s, byte[] body)
    {
        if (!s.SettlementStarted || s.SettlementPublished || !AccelerationBossDefeated(s)) return;
        // A run can straddle a scheduled end or a GM change. Close the
        // result screen normally without manufacturing a clear after expiry.
        if (!BladeSongOpen())
        {
            s.SettlementPublished=s.FreeCardClaimed=true;
            s.CardRound=null;
            s.AutoCardDue=default;
            if (body.Length>0)
            {
                uint elapsed=(uint)Math.Clamp((DateTimeOffset.UtcNow-s.DungeonEnteredAt).TotalMilliseconds,0,int.MaxValue);
                await SendAsync(stream,s,0,34,Packets.PlayResult((ushort)s.Selected.Id,elapsed,
                    body.Length>10?body[10]:(byte)0,[(ushort)s.Selected.Id]),"level-acc-closed34");
                await SendAsync(stream,s,0,35,Packets.ClearReward(0,
                    partyRewards:new Dictionary<int,uint>()),"level-acc-closed35");
            }
            await SendAsync(stream,s,0,261,new byte[]{1},"level-acc-closed261");
            return;
        }
        var route = s.AccelerationRun.Route;
        int oldLevel = s.Selected.Level;
        // 490024726 对接下来三次成功通关生效。先提交加成后的经验，再扣会话剩余次数。
        bool usePotion = AssaultPotionActive(s);
        bool joann = JoannBonus(s,route.Basis);
        var petBefore = PetProgress.Equipped(s.Selected);
        var saved = _store.FinishLevelAcceleration(s.Selected, route, usePotion, joann,
            s.EntryPetSerial, s.PetFatiguePaid, out uint credited);
        if (saved == null)
        {
            _log.Write($"DIAG level-acc clear-save-failed char={s.Selected.Id} dungeon={route.Dungeon}");
            return;
        }
        if (usePotion && credited>0) --s.AssaultPotionClears;
        if (joann && credited>0) --s.JoannPotionClears;
        s.SettlementPublished = s.FreeCardClaimed = true;
        s.CardRound = null;
        s.AutoCardDue = default;
        ApplyTicketRow(s, saved);
        // 独立结算不经过普通 C46 的记录段。只在成功提交后记一次通关，
        // 冒险团是否计入仍由本版推荐/指定图表判断。满级提升任务从返城开始。
        _store.RecordAdventureDungeon(s);
        await RecordEventClearAsync(stream,s,body);
        await SendPetGrowthAsync(stream, s, petBefore);
        _log.Write($"DIAG level-acc clear char={saved.Id} dungeon={route.Dungeon} exp={credited} level={oldLevel}->{saved.Level} potion={usePotion} remaining={s.AssaultPotionClears}");
        if (body.Length > 0)
        {
            uint elapsed = (uint)Math.Clamp((DateTimeOffset.UtcNow - s.DungeonEnteredAt).TotalMilliseconds, 0, int.MaxValue);
            await SendAsync(stream, s, 0, 34, Packets.PlayResult((ushort)saved.Id, elapsed,
                body.Length > 10 ? body[10] : (byte)0, [(ushort)saved.Id]), "level-acc-result34");
        }
        await SendAsync(stream, s, 0, 37, Packets.ExpBody((byte)saved.Level, CharStore.GetExp(saved),
            (ushort)AvailableSp(s, saved.Level)), "level-acc-exp37");
        if (body.Length > 0)
            await SendAsync(stream, s, 0, 35, Packets.ClearReward(credited,
                partyRewards: new Dictionary<int, uint>()), "level-acc-no-cards35");
        if (joann && credited>0) await JoannReceiptAsync(stream,s);
        if (saved.Level > oldLevel)
        {
            await SendLevelUpSkillsAsync(stream, s);
            await SendAsync(stream, s, 0, 21, Packets.QuestList(saved.Level,
                QuestCatalog.Available(saved, Activities)), "level-acc-levelup21");
        }
        await SendAsync(stream, s, 0, 36, FatiguePacketFor(s), "level-acc-fatigue36");
        await SendAsync(stream, s, 0, 261, new byte[] { 1 }, "level-acc-return261");
    }
}
