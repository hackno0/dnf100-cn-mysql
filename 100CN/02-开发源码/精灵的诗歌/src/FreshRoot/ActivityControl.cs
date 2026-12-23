using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
namespace FreshRoot;

// Owns the activity configuration. All GM mutations persist before publishing the new snapshot.
public sealed partial class ActivityControl
{
    public sealed record Entry(ushort Id, string Name, bool Enabled, DateTimeOffset? StartUtc = null, DateTimeOffset? EndUtc = null);
    public sealed record Snapshot(long Revision, bool MasterEnabled, Entry[] Events);
    private readonly object _gate = new();
    private readonly string _path;
    private Snapshot _state;
    public ActivityControl(string stateDir)
    {
        _path = Path.Combine(stateDir, "activities.json");
        // 2107 保留 PVF 控制面板编号。下发时联动选角 368 和任务 851。
        _state = File.Exists(_path)
            ? JsonSerializer.Deserialize<Snapshot>(File.ReadAllText(_path)) ?? throw new InvalidDataException("活动设置为空")
            : new Snapshot(0, false, new[]{new Entry(368,"升级加速作战",true),new Entry(389,"与土罐携手·阿拉德流浪之旅",false),new Entry(427,"奇迹缝纫机",false),new Entry(601,"像素勇士大创造",false),new Entry(615,"土罐的特别袖珍罐商店",false),new Entry(851,"升级加速作战·任务奖励",true),new Entry(2107,"刃影之歌",false),new Entry(2208,"累计签到",false),new Entry(2347,"消暑果汁机",false),new Entry(2365,"骑士大竞猜",false),new Entry(2370,"赛丽亚的花篮",false),new Entry(2483,"DNF优享礼遇特权·主入口",true),new Entry(2484,"DNF优享礼遇特权",true),new Entry(2520,"阿拉德探险记",false),new Entry(2535,"云上长安战未央",true),new Entry(2552,"冥域时空",true),new Entry(2557,"飞空艇传说",false),new Entry(2615,"每周任务",false),new Entry(2636,"土罐的笔记本",false),new Entry(4171,"命运抉择Ⅱ：混沌的余响",false),new Entry(4180,"精灵战歌",false),new Entry(4181,"精灵宝戒",false),new Entry(4182,"精灵传说·世界树",false),new Entry(4188,"精灵之森大冒险",false)}.ToArray());
        // 已有存档只在内存中补缺，保留已配置的开关、时间、名称与修订号。
        // 320 对应本版 list/event.lst 的 DailyGiftEvent.evt。只有 GM 确认保存才落盘。
        foreach (var entry in new Entry[] {
            new(WorldTreeStory.PortalEvent, "周年庆世界树城镇与任务", false),
            new(320, "合金战士初上阵", false),
            // 沿用第 198 批旧表迁移，已有泡点开关优先。2347 只保留为果汁机的存储键。
            new(HoneyTimeCN.Id, "累积在线得好礼", _state.Events.Any(e=>e.Id==2347 && e.Enabled)),
            new(2107, "成长加速作战", false),
            new(2520, "阿拉德探险记", false),
            // NPC 400001417 opens 2637. Bhan and quests 17000..17004 use 2646.
            // Entries are opt-in and stay in memory until a normal GM save.
            new(143, "袖珍罐碎片不要扔", false),
            // 沿用已发布的独立祈愿玩法开关。原选择优先，不附带计数窗。
            new(GoldenDust.Event, "黄金之沙 神秘之瞳", true),
            new(2637, "萌萌熊猫对对胖", false),
            new(NeoDimensionCN.Event, "魂·异界 - 彼方次元", false),
            new(2646, "圣域降临", false)
        })
            if (_state.Events.Length < 256 && !_state.Events.Any(e => e.Id == entry.Id))
                _state = _state with { Events = _state.Events.Append(entry).ToArray() };
        // 本版沿用早期脚本键，实际任务、邮件和礼盒均为国服成长加速作战。
        _state = _state with { Events = _state.Events.Select(e =>
            e.Id == OnlineWelfare03.Id && e.Name == "在线福利" ? e with { Name="消暑果汁机" } :
            e.Id == 2107 && e.Name == "刃影之歌" ? e with { Name="成长加速作战" } : e).ToArray() };
        Validate(_state.Events);
        if(_state.Revision<0) throw new InvalidDataException("活动版本号无效");
    }
    private static void Validate(Entry[] entries)
    {
        if(entries==null || entries.Length>256 || entries.Any(e=>e==null || e.Id==0 || string.IsNullOrWhiteSpace(e.Name) || e.Name.Length>80)
            || entries.Select(e=>e.Id).Distinct().Count()!=entries.Length)
            throw new InvalidDataException("活动编号必须在1~65535之间且不能重复，名称1~80字，最多256项");
        if(entries.Any(e=>e.StartUtc.HasValue && e.EndUtc.HasValue && e.StartUtc.Value>=e.EndUtc.Value))
            throw new InvalidDataException("活动开始时间必须早于结束时间");
    }
    public Snapshot Read() { lock(_gate) return _state with {Events=_state.Events.ToArray()}; }
    public Snapshot Update(long revision, bool masterEnabled, IReadOnlyList<Entry> changes)
    {
        lock(_gate)
        {
            if(revision!=_state.Revision) throw new InvalidDataException("活动设置已被其他操作修改，请刷新后重试");
            var changed=changes.ToArray();Validate(changed);
            var map=_state.Events.ToDictionary(e=>e.Id);
            foreach (var entry in changed)
            {
                var update=entry with {Name=entry.Name.Trim()};
                // 旧档期仅作为历史信息和轮换起点，切换开关时保留原值。
                if (map.TryGetValue(entry.Id,out var prior))
                    update=update with {StartUtc=prior.StartUtc,EndUtc=prior.EndUtc};
                map[entry.Id]=update;
            }
            var next=new Snapshot(checked(_state.Revision+1),masterEnabled,map.Values.OrderBy(e=>e.Id).ToArray());
            Validate(next.Events);
            Directory.CreateDirectory(Path.GetDirectoryName(_path)!);
            var temp=_path+"."+Guid.NewGuid().ToString("N")+".tmp";
            try {File.WriteAllText(temp,JsonSerializer.Serialize(next,new JsonSerializerOptions{WriteIndented=true}));File.Move(temp,_path,true);}
            finally {if(File.Exists(temp)) File.Delete(temp);}
            _state=next;
            return Read();
        }
    }
    // Always-on raid channel open event IDs checked by DNF_unpacked.exe
    // (0x03604D30, 0x022F04D0, 0x022F65F0 -> EventMgr::IsActive / 0x033B4870):
    //   414  (0x19E) = 普雷·伊希斯 (ch_type=50)
    //   462  (0x1CE) = 希洛克攻坚战 (ch_type=67)
    //   482  (0x1E2) = 混沌之奥兹玛 (ch_type=76)
    //   2449 (0x991) = 超时空漩涡   (ch_type=45)
    private static readonly ushort[] PermanentRaidEventIds = new ushort[] { 414, 462, 482, 2449 };

    // GM 的总开关和各项开关共同决定是否开放。旧活动起日只用于轮换与局标识。
    internal static DateTimeOffset Anchor(Entry entry, DateTimeOffset now) =>
        entry.StartUtc is {} from && from<=now ? from : DateTimeOffset.UnixEpoch;

    internal bool Enabled(ushort id)
    {
        lock (_gate) return _state.MasterEnabled && _state.Events.Any(e=>e.Id==id && e.Enabled);
    }

    internal bool DestinyBackgroundUntil(DateTimeOffset now, out DateTimeOffset cutoff)
    {
        // 角色选择背景的客户端字段必须是正的 32 位秒数。旧角色已学期限不改写。
        cutoff=DateTimeOffset.FromUnixTimeSeconds(int.MaxValue);
        return Enabled(DestinyCN.Event);
    }

    internal bool SanctuaryGiftPeriod(DateTimeOffset now) => Enabled(Sanctuary.Event);

    internal int MayWeek(ushort eventId,DateTimeOffset now)
    {
        lock (_gate)
            return _state.MasterEnabled && _state.Events.FirstOrDefault(e=>e.Id==eventId) is {} entry &&
                MayPeriod(entry,now,out int relativeDay) ? relativeDay/7 : -1;
    }

    internal static bool MayPeriod(Entry entry, DateTimeOffset now, out int day)
    {
        day=-1;
        if (entry.Id is not (143 or 2637 or 2646) || !entry.Enabled) return false;
        // 圣地最后一阶段开放全部地图，任务链和实际通关条件仍由 Sanctuary 校验。
        day=entry.Id==Sanctuary.Event ? 14 : (now-Anchor(entry,now)).Days;
        return true;
    }

    internal ushort[] VisibleEventIds() => VisibleEventIds(Read());
    internal static ushort[] VisibleEventIds(Snapshot snapshot)
    {
        var now=DateTimeOffset.UtcNow;
        var activeEvents=snapshot.MasterEnabled
            ? snapshot.Events.Where(e=>e.Enabled).Select(e=>e.Id) : Array.Empty<ushort>();
        if (snapshot.MasterEnabled && snapshot.Events.Any(e=>e.Enabled && e.Id==HoneyTimeCN.Id) && !HoneyTimeCN.RewardsPresent)
            activeEvents=activeEvents.Where(id=>id!=HoneyTimeCN.Id);
        // Native SongOfBlade HUD (A1D8BD) and info2085 (58F8F3) use event851.
        // 2107 is the PVF control-panel name, retained as the GM/storage key.
        // N1588 (12ACBC0) resolves 368 before updating the character selection UI.
        // 同一活动只有一份时段。旧存档中 368、851 的单独开关留存，
        // 但不能在 2107 已关闭时额外显示无法参与和领取的两个入口。
        if (snapshot.Events.Any(e=>e.Id==2107))
            activeEvents=activeEvents.Where(id=>id is not (368 or 851))
                .SelectMany(id=>id==2107 ? new ushort[]{368,851} : new ushort[]{id});
        // Native Danjin Journey needs both 312 (ordinary missions) and
        // 389 (challenge and rewards). Never expose 312 independently.
        activeEvents=activeEvents.Where(id=>id!=312)
            .SelectMany(id=>id==389 ? new ushort[]{312,389} : new ushort[]{id});
        // 2347 remains a settings key only. A stale standalone 322 or 295
        // must not reactivate the retired online gift or a second HUD.
        bool juicer=OnlineWelfare03.MachineAvailable(snapshot,now);
        activeEvents=activeEvents.Where(id=>id!=322 && id!=GoldenDust.Counter)
            .Where(id=>id!=OnlineWelfare03.Id || juicer)
            .Select(id=>id==OnlineWelfare03.Id ? (ushort)322 : id);
        // The jeweler checks event 4181, but this client subscribes to
        // JewelCraftEventWindow and sends its C681 action as event 4179.
        // This alias is output only. Never read it as a second toggle.
        activeEvents=activeEvents.Where(id=>id!=4179)
            .SelectMany(id=>id==4181 ? new ushort[]{4181,4179} : new ushort[]{id});
        // The anniversary town is an event. Its portal follows the same
        // explicit switch as both quests, independently of the raid channels.
        return activeEvents.Concat(PermanentRaidEventIds).Distinct().OrderBy(id=>id).ToArray();
    }
    // Same event list for the native activity packet and [show quest on event].
    public byte[] VisibilityPacket()
    {
        var snapshot=Read();
        var active=VisibleEventIds(snapshot);
        var bytes=new List<byte>();Wire.PutU16(bytes,(ushort)active.Length);
        foreach(var id in active) {Wire.PutU16(bytes,id);bytes.Add(1);Wire.PutU32(bytes,0);Wire.PutU32(bytes,0);Wire.PutU32(bytes,0);}
        // Current client33B7750 reads U8 extras, then U16 id and twelve I32s.
        // Event2520 routes the first absolute Unix timestamp to DE3900.
        // An unset end stays unlimited in storage; 2038 is only the signed-I32 display horizon.
        WriteActivity03Parameters(bytes,snapshot,active);
        return bytes.ToArray();
    }
}
