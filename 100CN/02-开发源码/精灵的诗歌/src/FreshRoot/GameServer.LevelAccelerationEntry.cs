using System;
using System.Buffers.Binary;
using System.IO;
using System.Threading.Tasks;

namespace FreshRoot;

public sealed partial class GameServer
{
    // 368 负责活动报名，C1593 才确认本角色转换。首盒、任务和奖励仍按报名记录处理。
    private CharStore.BladeSongState? AccelerationParticipant(GameSession s)
    {
        if (s.Selected is not { Id: > 0, Level: >= 1 and < 100 } row ||
            row.AccountId != s.Account || !BladeSongOpen()) return null;
        var state = _store.GetBladeSong(s.Account, row.Id);
        return state.CharId == row.Id ? state : null;
    }

    // 本版 levelacceleration.etc 的频道和禁区。城镇窗口 01F659A0 还会检查客户端
    // 当前场景、角色状态及提示偏好。后两种偏好不妨碍在允许的选图界面主动确认。
    private int _nextAccelerationOffer;
    private bool CanOfferAcceleration(GameSession s) =>
        s.Selected is { Level: >= 1 and < 100 } && (s.Selected.Level > 1 || ModCatalog.CollectionEnabled) &&
        s.Phase == "Town" && s.PartyId == 0 &&
        s.SpecialRunKind == 0 && s.AccelerationRun == null && s.GrowthRun == null && s.MiangRun == null &&
        LoginChannelType(s) is 21 or 22 or 3 or 28 or 70 or 62 or 43 &&
        s.Town is not (18 or 10 or 55 or 71 or 72 or 73 or 74 or 75 or 107) &&
        !(s.Town == 17 && s.Area is 2 or 4 || s.Town == 35 && s.Area == 1);

    private void WriteAccelerationLimit(byte[] packet, GameSession s)
    {
        // 03366BF9 从 N2 mode 0 的 +5 读取 140 字节。0336C048 取 +0x5A 写入
        // 角色 +0x328。014E6C40 要求上限 > 0 且当前等级 < 上限，不能只发 1589。
        int limit = AccelerationParticipant(s)?.HasAcceleration(s.Selected.Id) == true ? 100 : 0;
        BinaryPrimitives.WriteInt32LittleEndian(packet.AsSpan(5 + 0x5A, 4), limit);
    }

    private async Task PublishAccelerationEntryAsync(Stream stream, GameSession s, bool refreshActor = false, bool reopen = false)
    {
        if (!CurrentPlayer(s) || s.Phase != "Town") return;
        var state = AccelerationParticipant(s);
        var clock = Clock03(s,s.Selected.Id);
        bool active = state?.HasAcceleration(s.Selected.Id) == true;
        bool explain = (!clock.AccelerationOffered || reopen && ModCatalog.CollectionEnabled && !active) && state != null;
        if (reopen || !clock.AccelerationOffered) clock.AccelerationDismissed = false;
        clock.AccelerationOffered = state != null;
        clock.AccelerationPending = state != null && !active;
        // 手动重开和重新选入角色产生一轮新提示。普通切场景、关窗和选择以后转换不循环弹窗。
        clock.AccelerationEligible = clock.AccelerationPending && CanOfferAcceleration(s);
        if (!clock.AccelerationPending) clock.AccelerationOfferId = 0;
        else if (explain || clock.AccelerationOfferId == 0)
            clock.AccelerationOfferId = System.Threading.Interlocked.Increment(ref _nextAccelerationOffer);
        // 014E1F80: u8、资格 u8、已用 / 可用上限 / 账号当前数量各 i32。
        // 未参加、满级、关闭、换角时同步不可用，清掉客户端全局管理器上个角色的资格。
        var account = new byte[14];
        // 014E20B0: 转换提示、向导偏好、6 个独立进度字节、u32 个数及其列表。
        // 本补丁只同步偏好，不虚报六项完成状态或额外进度。
        var character = new byte[12];
        if (active || clock.AccelerationEligible)
        {
            int count = active ? 1 : 0;
            account[1] = 1;
            BinaryPrimitives.WriteInt32LittleEndian(account.AsSpan(2, 4), count);
            BinaryPrimitives.WriteInt32LittleEndian(account.AsSpan(6, 4), 1);
            BinaryPrimitives.WriteInt32LittleEndian(account.AsSpan(10, 4), count);
        }
        if (state != null)
        {
            character[0] = ModCatalog.CollectionEnabled && clock.AccelerationPending && !clock.AccelerationDismissed
                ? (byte)0 : state.AccelerationPrompt;
            character[1] = (byte)(state.AccelerationGuideManual ? 1 : 0);
        }
        await SendAsync(stream,s,0,1605,account,"level-acc-account1605");
        if (refreshActor)
        {
            await SendAsync(stream,s,0,2,UserInfo637For(s,2),"level-acc-summary");
            await SendAsync(stream,s,0,2,TownUserInfo549For(s),"level-acc-character");
        }
        await SendAsync(stream,s,0,1606,character,"level-acc-character1606");
        if (explain)
            await ActivityTextAsync(stream,s,active ? "成长加速 · 本角色已开启加速模式。请打开当前等级的地下城选图。" :
                ModCatalog.CollectionEnabled ? "成长加速 · 已报名。单人城镇可输入「转换成长加速」重开提示。确认后满级前无法转回剧情。" :
                s.Selected.Level == 1 ? "成长加速 · 已报名。请先体验剧情，升到 2 级后单人回城。" :
                state!.AccelerationPrompt == 0 ? "成长加速 · 已报名。确认转换后，满级前无法转回剧情模式。" :
                "成长加速 · 当前为剧情模式，可在支持转换的普通选图界面确认转换。");
    }

    // 014E8160 / 014E82D0 / 014E8330。C1594 只保存界面偏好，不触发转换。
    private async Task HandleAccelerationEntryAsync(Stream stream, GameSession s, ushort op, byte[] body)
    {
        var state = CurrentPlayer(s) && s.Phase == "Town" && s.SpecialRunKind == 0 &&
            s.AccelerationRun == null && s.GrowthRun == null && s.MiangRun == null
            ? AccelerationParticipant(s) : null;
        if (state == null)
        {
            await SendAsync(stream,s,1,op,Packets.Fail(1),"level-acc-unavailable");
            return;
        }
        bool changed;
        if (op == 1593 && body is [1] && CanOfferAcceleration(s))
        {
            if (state.HasAcceleration(s.Selected.Id))
            {
                await SendAsync(stream,s,1,op,Packets.Fail(0x43),"level-acc-already-confirmed");
                return;
            }
            state.AccelerationConfirmed = true;
            changed = true;
        }
        else if (op == 1594 && body is [1, <= 2])
        {
            changed = state.AccelerationPrompt != body[1];
            state.AccelerationPrompt = body[1];
        }
        else if (op == 1594 && body is [2, <= 1])
        {
            changed = state.AccelerationGuideManual != (body[1] != 0);
            state.AccelerationGuideManual = body[1] != 0;
        }
        else
        {
            await SendAsync(stream,s,1,op,Packets.Fail(1),"level-acc-invalid");
            return;
        }
        // 复用账号行 Revision 的比较提交，不覆盖同时写入的任务、邮件或等级奖励。
        bool ok = !changed || _store.SaveBladeSong(state);
        await SendAsync(stream,s,1,op,ok ? new byte[]{1} : Packets.Fail(1),"level-acc-confirm");
        if (ok && op == 1594 && body[0] == 1)
            Clock03(s,s.Selected.Id).AccelerationDismissed = true;
        if (ok && op == 1593)
        {
            await PublishAccelerationEntryAsync(stream,s,refreshActor:true);
            await ActivityTextAsync(stream,s,"成长加速 · 已转换。请重新打开当前等级的地下城选图，若提示转职请先完成转职。");
        }
    }
}
