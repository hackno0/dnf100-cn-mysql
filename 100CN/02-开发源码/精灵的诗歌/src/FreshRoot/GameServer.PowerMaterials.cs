using System;
using System.Collections.Generic;
using System.IO;
using System.Threading.Tasks;

namespace FreshRoot;

public sealed partial class GameServer
{
    // CN100 默认迷宫 [special passive object] 的 [item] 0。只看该房间实际放置的物件。
    private static int PowerObjectCount(uint dungeon, uint map, uint code) => (dungeon, map, code) switch
    {
        (101, 42106, 11230) => 4,
        (101, 42106, 11231) => 1,
        (102, 42153 or 42165, 16111) => 4,
        (102, 42153 or 42157, 16112) => 3,
        (102, 42154, 16111) => 1,
        (102, 42157, 16111) => 3,
        (102, 42165, 16112) => 5,
        (103, 42053, 15102) => 4,
        (103, 42054 or 42055 or 42057, 15102) => 3,
        (103, 42054, 15103) => 2,
        (103, 42055, 15103) => 4,
        (103, 42056, 15102) => 2,
        (103, 42056 or 42057, 15103) => 1,
        (104, 42002, 10673) => 2,
        (104, 42003 or 42004, 10673) => 4,
        (104, 42004, 10674) => 5,
        (104, 42005 or 42008, 10674) => 2,
        (104, 42006, 10673) => 6,
        (104, 42006 or 42007, 10674) => 4,
        (104, 42007, 10673) => 5,
        (104, 42008 or 42009, 10673) => 3,
        (190, 58485 or 58488 or 58492 or 58493 or 58494 or 58495, 68001) => 2,
        (190, 58490, 68001) => 3,
        (191, 58498 or 58500 or 58503 or 58504 or 58507, 68002) => 2,
        (191, 58501 or 58502 or 58505 or 58508, 68002) => 1,
        (192, 38160 or 38165 or 38166 or 38168, 68003) => 2,
        (192, 38162 or 38163 or 38164 or 38169, 68003) => 1,
        (193, 58525 or 58527 or 58531 or 58532 or 58534, 68004) => 1,
        (193, 58528 or 58530 or 58533, 68004) => 2,
        (194, 38200 or 58512 or 58515 or 58521 or 58522, 68005) => 2,
        (194, 58516, 68005) => 1,
        (195, 58535 or 58538 or 58540 or 58541 or 58542 or 58544 or 58545 or 58547, 68006) => 1,
        (195, 58539 or 58543, 68006) => 2,
        _ => 0
    };

    private async Task<bool> HandlePowerObjectAsync(Stream stream, GameSession s, uint code, byte[] body)
    {
        int total = PowerObjectCount(s.DungeonId, s.MapId, code);
        if (total == 0 || !QuestObjects.IsObjectReport(body)) return false;
        if (s.Phase != "Dungeon" || s.DungeonEnteredAt == default || s.PlayerDead ||
            s.PartyId != 0 || s.SpecialRunKind != 0 || s.SirocoChainQuest != 0 ||
            s.SettlementStarted || s.SettlementPublished || !CurrentPlayer(s) ||
            s.Selected is not {} before) return true;

        // 同类物件共用报告编号。沿用剧情物件的本次入场计数，回房不还次数。
        var key = (s.MapId, code);
        int used = s.DestroyedQuestObjects.GetValueOrDefault(key);
        if (used >= total) return true;
        s.DestroyedQuestObjects[key] = ++used;

        // [special passive object item] 0 -1 1，原版每万份权重。未命中也消耗物件。
        var (item, weight) = s.DungeonId <= 104 ? (3341, 1500) : (10099829, 2600);
        if (Random.Shared.Next(10000) >= weight) return true;

        // 物件编号可超过 16 位，不能冒充怪物发 N38。按现有场景物件方式入包并通知。
        string receipt = $"power:{s.DungeonEnteredAt.UtcTicks}:{s.MapId}:{code}:{used}";
        var saved = _store.GrantDungeonLoot(before, receipt, [(item, 1)]);
        if (saved == null)
        {
            await ActivityFeedbackAsync(stream, s, "材料未能放入，请检查材料栏剩余空间。");
            return true;
        }
        ApplyTicketRow(s, saved);
        await SendQuestInventoryChangesAsync(stream, s, before, saved);
        _log.Write($"DIAG power-object dungeon={s.DungeonId} map={s.MapId} code={code} used={used}/{total} item={item}");
        return true;
    }
}
