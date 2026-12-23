#nullable enable
using System;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;

namespace FreshRoot;

public sealed partial class GameServer
{
    // 与角色请求、选角、结算定时器使用同一把锁。界面的状态仅作提示。
    internal bool GmTownReady(int id) =>
        _online.TryGetValue(id,out var s) && s.IsLoopback && s.Stream != null && CurrentPlayer(s) &&
        s.Selected?.Id == id && s.Phase == "Town" && s.PendingRoom == null && s.SpecialRunKind == 0 &&
        s.AccelerationRun == null && s.GrowthRun == null && s.ForestRun == null && s.MiangRun == null &&
        s.Sirocco == null && s.Ozma == null;

    internal void RequireGmEdit(int id)
    {
        if (IsOnline(id) && (!_testCommandContext.Value || !GmTownReady(id)))
            throw new InvalidDataException("角色在副本、攻坚或切换场景中，请结束后回城再修改。");
    }

    internal async Task<object?> EditGmCharacterAsync(int id,string op,JsonElement payload,Func<Task<object?>> edit)
    {
        if (!await _testCommandGate.WaitAsync(3000)) throw new InvalidDataException("角色正在处理操作，请稍后刷新。");
        _testCommandContext.Value = true;
        try
        {
            RequireGmEdit(id);
            var panel = op == "gm-panel-edit" ? payload.Required("panel") : "";
            if (panel == "rates" && _online.Keys.Any(k => !GmTownReady(k)))
                throw new InvalidDataException("副本结束后才能修改掉落与疲劳设置。");
            _online.TryGetValue(id,out var session);
            var before = session?.Selected;
            var result = await edit();
            if (session == null || before == null || !GmTownReady(id) || before.Id != id ||
                session.Selected?.Id != id || panel == "rates") return result;
            // 写入只执行一次。先替换会话旧行，再发差异，避免客户端断开时重试扣发。
            var row = _store.FindCharacter(id);
            if (row == null || row.AccountId != session.Account)
                throw new InvalidDataException("已保存，角色状态已变化，请刷新核对后再操作。");
            ApplyTicketRow(session,row);
            try { await SyncGmEditAsync(session,before,op,panel); }
            catch (Exception error)
            {
                _log.Write($"GM saved but refresh failed char={id} op={op} panel={panel} {error.GetType().Name}");
                return new {message="已保存，客户端刷新中断。请勿重复提交，请重新进入角色核对。"};
            }
            return result;
        }
        finally { _testCommandContext.Value = false; _testCommandGate.Release(); }
    }

    private async Task SyncGmEditAsync(GameSession s,CharRow before,string op,string panel)
    {
        if (s.Stream is not { } stream || s.Selected == null) return;
        if (panel == "perks")
        {
            s.Perks = SoloPerks.Read(_store.StateDir);
            ApplyTicketRow(s,_store.ApplyRoomAndDiamond(s.Selected,s.Perks,DateTimeOffset.UtcNow));
            await SendPcRoomBuffAsync(stream,s,"gm-room473",DateTimeOffset.UtcNow);
        }
        if (s.Selected is not { } row) return;
        bool undo = op == "gm-undo";
        bool quests = undo || op.StartsWith("quest-",StringComparison.Ordinal) || op == "level" || panel is "role" or "jobs";
        bool gear = undo || op == "gm-gear-set" || panel is "bag" or "affix" or "cargo" or "guild";
        if (undo || op == "gold" || CharStore.GetGold(row)!=CharStore.GetGold(before))
            await SendAsync(stream,s,0,14,Packets.GoldWallet14((uint)Math.Max(0,CharStore.GetGold(row))),"gm-gold14");
        if (undo || op == "cera" || CharStore.GetCera(row)!=CharStore.GetCera(before))
            await SendAsync(stream,s,0,53,Packets.CeraWallet53(CharStore.GetCera(row)),"gm-cera53");
        if (quests || op == "fatigue" || panel == "perks")
            await SendAsync(stream,s,0,36,FatiguePacketFor(s),"gm-fatigue36");
        if (gear || quests) await SendCraftChangesAsync(stream,s,before);
        if (gear || quests) await SendQuestCharacterStateAsync(stream,s);
        if (quests)
        {
            await SendQuestSnapshotAsync(stream,s,row,Packets.ActiveQuestList(QuestCatalog.EffectiveAccepted(row,s.AcceptedQuests),row),
                "gm-active561","gm-completed342");
            await SendAsync(stream,s,0,21,Packets.QuestList(row.Level,QuestCatalog.Available(row,Activities)),"gm-available21");
            if (row.Level != before.Level)
            {
                await PublishAccelerationEntryAsync(stream,s);
                await RefreshGrowthWindowAsync(stream,s);
            }
        }
        if (panel == "role" || undo)
        {
            await SendPremiumContractsAsync(stream,s);
            await SendAsync(stream,s,0,205,ExpertJobs.Details(row),"gm-expert205");
        }
        if (panel is "bag" or "cargo" || undo)
        {
            await SendAsync(stream,s,0,13,Packets.ItemMain13Town((uint)Math.Max(0,CharStore.GetGold(row)),
                CharStore.GetInventory(row),(ushort)CharStore.GetExpansionExtraSlots(row),
                CharStore.GetUnsealed(row),CharStore.GetDurability(row)),"gm-bag13");
            await SendAsync(stream,s,0,13,Packets.PersonalCargo13(row),"gm-cargo13");
            await SendAsync(stream,s,0,13,AccountCargo13(s),"gm-shared13");
        }
        if (panel == "guild")
        {
            if (_store.GuildFor(row,DateTimeOffset.UtcNow) is { } view) await GuildShowAsync(stream,s,view);
            else await SendAsync(stream,s,0,151,Array.Empty<byte>(),"gm-guild-left");
        }
        if (undo || op == "gm-count-set" || panel == "challenges")
        {
            await SendDungeonCountsAsync(stream,s);
            await SendAsync(stream,s,0,1734,RewardCountsFor(row),"gm-counts1734");
            await SendExileCounts1947Async(stream,s);
            await SendRaidEntranceInfoAsync(stream,s);
        }
    }
}
