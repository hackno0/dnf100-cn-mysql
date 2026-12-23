#nullable enable
using System;
using System.Linq;
using System.Threading.Tasks;

namespace FreshRoot;

public sealed partial class GameServer
{
    // 普通奥兹玛三张区域地图没有结算，407002036 为出入口占位物。
    // 只用本版 ozma.etc [CHECK ENTER DUNGEON] 已列出的真实位置提示，不代替玩家切图。
    private static string? OzmaAreaDestination(uint dungeon,uint map) => (dungeon,map) switch {
        (100000592,100002960) => "悲叹之沼赛赫",
        (100000592,100002966) => "绝望之路费利斯",
        (100000592,100002968) => "沉默之森卢伦",
        (100000592,100002964) => "绝望摇篮阿文图斯",
        (100000597,100003126) => "赤红乐园祭坛",
        (100000597,100003130) => "永燃溪谷艾尔拉",
        (100000597,100003125) => "殉教者的礼拜堂",
        (100000597,100003121) => "恐怖圣地格罗贝尼",
        (100000602,100002250) => "混沌之门内部",
        (100000602,100002247) => "亡者回廊",
        (100000602,100002237) => "毁灭平原格拉登",
        (100000602,100002243) => "安息之墓",
        _=>null
    };

    private async Task<bool> BlockSoloOzmaPhaseOneAsync(GameSession s,OzmaRun run,uint actor)
    {
        if (s.DungeonId is 100000592 or 100000597 or 100000602) {
            if (!Packets.BaseRoomMonsters(s.MapId).Any(m=>m.Item1==actor && m.Item2==407002036u))
                return false;
            await ActivityFeedbackAsync(s.Stream!,s,"这是区域入口。可撤退回营，在攻坚地图选择已开放的地下城。");
            return true;
        }
        if (s.DungeonId!=KhazanDungeon || s.MapId!=KhazanRoom || actor!=KhazanActor) return false;
        var now=DateTimeOffset.UtcNow;
        if (!KhazanBattle(s,run,now) || !SoloScriptRoom(s,run.Admission) || s.PlayerDead ||
            !_khazanViews.TryGetValue(s,out var view) || view.Run!=run ||
            view.Entry!=s.DungeonEnteredAt.UtcTicks || view.Character!=s.Selected?.Id) return true;
        // 限本次 598 支援，或首领当前真实生效的戒指。
        if (run.SoloKhazanWindow(s.DungeonEnteredAt,now) ||
            view.AppliedRevision is long revision && KhazanLeaderRing(s,run.Admission) is {} ring &&
            ring.Revision==revision) return false;
        await RefreshKhazanJewelAsync(s.Stream!,s);
        await ActivityFeedbackAsync(s.Stream!,s,"卡赞仍处于不死状态。请撤退并通关赤红乐园祭坛，再回到卡赞房间。");
        return true;
    }

    private async Task ClearSoloKhazanViewAsync(GameSession s)
    {
        if (s.DungeonId!=KhazanDungeon || !_khazanViews.TryGetValue(s,out var view) ||
            view.Run!=s.Ozma || view.Entry!=s.DungeonEnteredAt.UtcTicks || view.Character!=s.Selected?.Id) return;
        _khazanViews.Remove(s);
        await SendToSessionAsync(s,0,570,RaidSymbols((59,0),(207,1),(210,0)),"ozma-solo-khazan-exit570");
        await SendToSessionAsync(s,0,583,RaidCountdown(3,100000598,default,DateTimeOffset.UtcNow),"ozma-solo-khazan-stop583");
    }
}
