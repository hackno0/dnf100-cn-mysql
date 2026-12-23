using System;
using System.Collections.Generic;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace FreshRoot;

// Lv.100 满级奖励：最高天装备礼盒，一封邮件（2026-12-03，用户定，17:33 最终版、17:47 确认）。
// 规则：每个 Lv.100 角色发一封邮件（发件人赛丽亚），共 6 个格子：
//   武器盒 10313658 × 1（最高天的科学结晶装备自选礼盒，[booster selection]，
//     [default select auto job and growType] 自动按职业/转职过滤）；
//   防具礼盒 × 5 堆 1 叠（最高天作战服自选礼盒，[booster selection]，按护甲类型分：
//     布甲 10313512 天丝 / 皮甲 10313513 兽皮 / 轻甲 10313514 黑檀 /
//     重甲 10313515 玄铁 / 板甲 10313516 合金；不纠结显示名，按护甲类型分）；
//   首饰盒 10313517 × 3 堆 1 叠（最高天第一战套装装备自选礼盒，开 1 件首饰）；
//   特殊盒 10313518 × 3 堆 1 叠（最高天第二战套装装备自选礼盒，开 1 件特殊装备）；
//   +10 装备强化券 10305815 × 12 堆 1 叠（[trade]、100% 到 +10、无过期）；
//   +10 装备增幅券 490707918 × 12 堆 1 叠（100% 到 +10，见下）。
// 全部 ID 来自 PC Script.pvf 实测（调查报告 lv100-highest-heaven-boxes-20261203.md
// + 增幅券复核：全量 14 个 +10 增幅券 .stk 全文 + string 池交叉核对）。
// 增幅券 100% 已找到：490707918“+10 装备增幅券”，[equipment amplify reinforcement
// ticket] 10 100 `fixed`，[account]，过期 2021-12-31，[check usable itemlevel]
// 55 100（可用于 Lv.100 及以下、被赋予异次元属性的装备），名字最 plain、过期最晚。
// 其余 100% 的还有 490008102/490008360（+10 顶级装备增幅券，2018-06/07 过期）、
// 490009403（+10 装备增幅券，2018-10-18 过期）、10007133/10007413/10007577
// （2014/2015 年活动券）、490706299（2020-12-31 过期）；宝石型最高只有 90%
// （钻石 10306107/10316137）。注意 490010494 的 [explain] 写“增幅到+10”但票据
// 字段是 11 100（+11），不能当 +10 用。所有 +10 增幅券都有过期日（PVF 里没有
// 不过期的）；服务端代码不执行 PVF 物品过期（树里无此逻辑），客户端行为待实测验证。
public sealed partial class CharStore
{
    // 最高天防具自选礼盒（每材质 1 个，各开 1 件该材质防具，任选部位）。
    public const uint HighestArmorBoxCloth = 10313512u;   // 天丝（布甲）
    public const uint HighestArmorBoxLeather = 10313513u; // 兽皮（皮甲）
    public const uint HighestArmorBoxLight = 10313514u;   // 黑檀（轻甲）
    public const uint HighestArmorBoxHeavy = 10313515u;   // 玄铁（重甲）
    public const uint HighestArmorBoxPlate = 10313516u;   // 合金（板甲）

    // 最高天礼盒（全是 [booster selection] 自选型，可堆叠发）。
    public const uint HighestWeaponBox = 10313658u;    // 最高天的科学结晶装备自选礼盒（武器）
    public const uint HighestAccessoryBox = 10313517u; // 最高天第一战套装装备自选礼盒（首饰）
    public const uint HighestSpecialBox = 10313518u;   // 最高天第二战套装装备自选礼盒（特殊装备）

    // +10 装备强化券（[trade]、100% 到 +10、无过期、堆叠上限 1000）。
    public const uint HighestReinforceTicket = 10305815u;

    // +10 装备增幅券 490707918（100% 到 +10，见文件头注释）。
    public const uint Level100AmplifyTicketId = 490707918u;

    // 专精 -> 最高天防具自选礼盒。复用 Level100ArmorSetFor 的专精映射（PVF 已核实），
    // 按返回的套装数组判材质，不另写一套 (job, branch) 表。
    public static uint? Level100HighestArmorBoxFor(int job, int branch, CharRow row)
    {
        IReadOnlyList<uint>? set = (job == 4 && branch == 3)
            ? ExorcistArmorSet(row)
            : Level100ArmorSetFor(job, branch);
        if (set == null) return null;
        if (ReferenceEquals(set, LeatherSet)) return HighestArmorBoxLeather;
        if (ReferenceEquals(set, ClothSet)) return HighestArmorBoxCloth;
        if (ReferenceEquals(set, LightSet)) return HighestArmorBoxLight;
        if (ReferenceEquals(set, HeavySet)) return HighestArmorBoxHeavy;
        if (ReferenceEquals(set, PlateSet)) return HighestArmorBoxPlate;
        return null;
    }

    // 满级邮件的全部附件（按邮件内显示顺序，共 6 格）。防具礼盒按专精解析不到时跳过
    // 该格，其余格照常发；全解析不到时返回空列表，调用方不发空信。
    public static List<(uint ItemId, long Count)> Level100HighestMailItems(CharRow row)
    {
        var items = new List<(uint ItemId, long Count)>();
        int branch = GetGrowType(row) & 15;
        items.Add((HighestWeaponBox, 1));
        uint? armorBox = Level100HighestArmorBoxFor(row.Job, branch, row);
        if (armorBox != null) items.Add((armorBox.Value, 5));
        items.Add((HighestAccessoryBox, 3));
        items.Add((HighestSpecialBox, 3));
        items.Add((HighestReinforceTicket, 12));
        if (Level100AmplifyTicketId != 0) items.Add((Level100AmplifyTicketId, 12));
        return items;
    }

    public static bool HasLevel100HighestMail(CharRow row)
    {
        try
        {
            using JsonDocument doc = JsonDocument.Parse(row.StateJson);
            return doc.RootElement.TryGetProperty("level100_highest_mail_sent", out var value) && value.ValueKind == JsonValueKind.True;
        }
        catch
        {
            return false;
        }
    }

    internal CharRow? MarkLevel100HighestMailSent(CharRow expected)
    {
        if (expected.Level < 100) return null;
        if (HasLevel100HighestMail(expected)) return expected;
        var root = JsonNode.Parse(expected.StateJson)!.AsObject();
        root["level100_highest_mail_sent"] = true;
        return CommitCharacterState(expected, root.ToJsonString());
    }
}
