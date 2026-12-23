using System;
using System.Collections.Generic;
using System.Text.Json;
using System.Text.Json.Nodes;
namespace FreshRoot;
public sealed partial class CharStore
{
    // Lv.100 magic-seal armor sets, verified from Script.pvf (2026-11-29).
    // Identifier in PVF: [name] starts with "密制" + [rarity]=2 + [minimum level]=100 + [grade]=102.
    // The "(魔法封印)" prefix in the client dictionary is added by the client UI, not the PVF name.
    // Order per set: shoulder, chest, pants, belt, boots.
    private static readonly uint[] LeatherSet = { 100160672u, 100060745u, 100110732u, 100210696u, 100260712u }; // 密制水牛皮革
    private static readonly uint[] ClothSet = { 100150755u, 100050884u, 100100785u, 100200729u, 100250747u }; // 密制耐勒克斯制服
    private static readonly uint[] LightSet = { 100170653u, 100070686u, 100120678u, 100220653u, 100270650u }; // 密制暗街
    private static readonly uint[] HeavySet = { 100180658u, 100080709u, 100130690u, 100230661u, 100280653u }; // 密制伯勒姆甲
    private static readonly uint[] PlateSet = { 100190477u, 100090511u, 100140506u, 100240484u, 100290497u }; // 密制钒合金

    // Armor mastery per (Job, branch), verified from PVF skill/<job>/armormastery*.skl
    // ([name] field) + character/<job>/<job>.chr [growtype name] order.
    // Job = base profession index (PastQuests/QuestCatalog Jobs array).
    // Branch = GetGrowType(row) & 15 (0 = no subclass yet).
    // CN100 smartdropjob.etc + initial-job-skills.json confirm the other 31 routes.
    // Dark Knight has cloth AND light, so no single default can be inferred.
    // Female Slayer branches 2/3 are in skill order, not the order in smartdropjob.
    // NOTE (4, 3) Exorcist is NOT in this switch: it is build-dependent
    // (physical -> plate, magic -> cloth) and is resolved by ExorcistArmorSet(row)
    // from the character's learned skills. (3, 3) Battle Mage is Light per the
    // user's 2026-11-30 decision ("优先轻甲"), overriding the PVF generic-heavy hint.
    public static IReadOnlyList<uint>? Level100ArmorSetFor(int job, int branch)
    {
        return (job, branch) switch
        {
            (0, 1) => LightSet,  // 剑魂 轻甲
            (0, 2) => ClothSet,  // 鬼泣 布甲
            (0, 3) => HeavySet,  // 狂战士 重甲
            (0, 4) => PlateSet,  // 阿修罗 板甲
            (0, 5) => LeatherSet, // 剑影 皮甲
            (1, 1) => ClothSet,  // 气功师 布甲
            (1, 2) => LightSet,  // 散打 轻甲
            (1, 3) => HeavySet,  // 街霸 重甲
            (1, 4) => LightSet,  // 柔道家 轻甲
            (2, 1) => LeatherSet, // 漫游枪手 皮甲
            (2, 2) => HeavySet,  // 枪炮师 重甲
            (2, 3) => ClothSet,  // 机械师 布甲
            (2, 4) => LeatherSet, // 弹药专家 皮甲
            (2, 5) => LightSet,  // 合金战士 轻甲
            (3, 1) => ClothSet,  // 元素师 布甲
            (3, 2) => ClothSet,  // 召唤师 布甲
            (3, 3) => LightSet,  // 战斗法师 轻甲（用户 2026-11-30 定：优先轻甲；PVF 通用重甲精通 fitness=3 亦指向战斗法师，但用户明确要轻甲）
            (3, 4) => LeatherSet, // 魔道学者 皮甲
            (3, 5) => PlateSet,  // 小魔女 板甲
            (4, 1) => PlateSet,  // 圣骑士 板甲
            (4, 2) => LightSet,  // 蓝拳圣使 轻甲
            (4, 4) => HeavySet,  // 复仇者 重甲
            (6, 1) => LeatherSet, // 刺客 皮甲
            (6, 2) => LightSet,  // 死灵术士 轻甲
            (6, 3) => ClothSet,  // 忍者 布甲
            (6, 4) => LeatherSet, // 影舞者 皮甲
            (12, 1) => PlateSet, // 精灵骑士 板甲
            (12, 2) => HeavySet, // 混沌魔灵 重甲
            (12, 3) => PlateSet, // 帕拉丁 板甲
            (12, 4) => LightSet, // 龙骑士 轻甲
            (5, 1) => LeatherSet, // AT GUNNER / RANGER
            (5, 2) => HeavySet, // AT GUNNER / LAUNCHER
            (5, 3) => ClothSet, // AT GUNNER / MECHANIC
            (5, 4) => LeatherSet, // AT GUNNER / SPIT FIRE
            (7, 1) => ClothSet, // AT FIGHTER / NEN MASTER
            (7, 2) => LightSet, // AT FIGHTER / STRIKER
            (7, 3) => HeavySet, // AT FIGHTER / STREET FIGHTER
            (7, 4) => LightSet, // AT FIGHTER / GRAPPLER
            (8, 1) => ClothSet, // AT MAGE / ELEMENTAL BOMBER
            (8, 2) => LeatherSet, // AT MAGE / GRACIAL MASTER
            (8, 3) => LeatherSet, // AT MAGE / BLOODMAGE
            (8, 4) => LeatherSet, // AT MAGE / SWIFTMASTER
            (8, 5) => ClothSet, // AT MAGE / DEMENSIONWALKER
            (10, 0) => PlateSet, // CREATOR MAGE / NONE
            (11, 1) => LightSet, // AT SWORDMAN / SWORD MASTER
            (11, 2) => PlateSet, // AT SWORDMAN / DARK TEMPLAR
            (11, 3) => HeavySet, // AT SWORDMAN / DEMON SLAYER
            (11, 4) => LeatherSet, // AT SWORDMAN / VAGABOND
            (11, 5) => LeatherSet, // AT SWORDMAN / BLADE
            (13, 1) => HeavySet, // DEMONIC LANCER / VANGUARD
            (13, 2) => LightSet, // DEMONIC LANCER / DUELIST
            (13, 3) => HeavySet, // DEMONIC LANCER / DRAGONIAN LANCER
            (13, 4) => LeatherSet, // DEMONIC LANCER / DARK LANCER
            (14, 1) => PlateSet, // AT PRIEST / CRUSADER
            (14, 2) => HeavySet, // AT PRIEST / INQUISITOR
            (14, 3) => ClothSet, // AT PRIEST / MIKO
            (14, 4) => HeavySet, // AT PRIEST / TEMPTRESS
            (15, 1) => LightSet, // GUN BLADER / HITMAN
            (15, 2) => LeatherSet, // GUN BLADER / AGENT
            (15, 3) => HeavySet, // GUN BLADER / TROUBLESHOOTER
            (15, 4) => ClothSet, // GUN BLADER / SPECIALIST
            _ => null,
        };
    }

    // Exorcist (Job 4, branch 3) build detection, from PVF skill/priest/*.skl
    // [weapon effect type] (2026-11-30). Skill IDs are [feature skill index] and
    // are per-profession, so they are only meaningful for a priest (Job 4).
    // Physical (力驱): 157 疾风打, 216 断空捶击, 221 狂乱锤击, 223 无双击.
    // Magical (法驱): 158 式神：白虎, 218 式神·殇, 220 朱雀符, 236 落雷符, 270 灭魂符.
    // NOT used: awakening skills (damage type follows the 脉轮 state, both builds
    // learn them), 235 式神：玄武 / 148 压制符 (no [weapon effect type] field).
    // Counts the character's learned skills on each side; the side with more wins.
    // Tie (including none learned yet) defaults to Plate (physical, the common build).
    private static readonly int[] ExorcistPhysicalSkills = { 157, 216, 221, 223 };
    private static readonly int[] ExorcistMagicalSkills = { 158, 218, 220, 236, 270 };

    public static IReadOnlyList<uint> ExorcistArmorSet(CharRow row)
    {
        var skills = GetSkills(row);
        int physical = 0, magical = 0;
        foreach (int id in ExorcistPhysicalSkills)
        {
            if (skills.TryGetValue(id, out var s) && s.Level > 0)
                physical++;
        }
        foreach (int id in ExorcistMagicalSkills)
        {
            if (skills.TryGetValue(id, out var s) && s.Level > 0)
                magical++;
        }
        return magical > physical ? ClothSet : PlateSet;
    }

    public static bool HasLevel100Gear(CharRow row)
    {
        try
        {
            using JsonDocument doc = JsonDocument.Parse(row.StateJson);
            return doc.RootElement.TryGetProperty("level100_gear_granted", out var value) && value.ValueKind == JsonValueKind.True;
        }
        catch
        {
            return false;
        }
    }

    private static string WithLevel100GearGranted(string stateJson)
    {
        try
        {
            JsonObject obj = JsonNode.Parse(stateJson)?.AsObject() ?? new JsonObject();
            obj["level100_gear_granted"] = true;
            return obj.ToJsonString();
        }
        catch
        {
            return stateJson;
        }
    }

    // Grants the Lv.100 magic-seal armor set for the character's (Job, branch) to the backpack.
    // Returns the granted (ItemId, Slot) list, or null when nothing was granted
    // (not Lv.100 yet, already granted, or (Job, branch) mastery unconfirmed).
    // The caller sends op14 UpdateItem14 per granted item so the client sees it at once.
    public (CharRow? Row, IReadOnlyList<(uint ItemId, int Slot)>? Granted) EnsureLevel100Gear(string accountId, int charId)
    {
        CharRow charRow = FindCharacter(charId);
        if ((object)charRow == null || charRow.AccountId != accountId)
            return (Row: null, Granted: null);
        if (charRow.Level < 100 || HasLevel100Gear(charRow))
            return (Row: charRow, Granted: null);
        int branch = GetGrowType(charRow) & 15;
        IReadOnlyList<uint>? set = (charRow.Job == 4 && branch == 3)
            ? ExorcistArmorSet(charRow)
            : Level100ArmorSetFor(charRow.Job, branch);
        if (set == null)
            return (Row: charRow, Granted: null);
        var granted = new List<(uint ItemId, int Slot)>();
        CharRow row = charRow;
        foreach (uint itemId in set)
        {
            var added = AddInventoryItem(accountId, charId, itemId, 1);
            if ((object)added.Row == null || added.Slot < 0)
                return (Row: row, Granted: null);
            row = added.Row;
            granted.Add((itemId, added.Slot));
        }
        CharRow? committed = MutateState(accountId, charId, (string st) => WithLevel100GearGranted(st));
        return (Row: committed ?? row, Granted: granted);
    }

    // Lv.100 magic-seal weapon per (Job, branch), verified from Script.pvf (2026-11-29).
    // Identifier in PVF: [name] starts with "密制" + [rarity]=2 + [minimum level]=100 + [grade]=102.
    // Full list (110 weapons, 37 types) in ~/workspace/lv100-magic-seal-weapons-20261129.md.
    // Subclasses with two usable weapon types get the primary one (first listed in the report).
    // Returns null when the (Job, branch) weapon is unconfirmed (female/lancer/agent jobs whose
    // .chr branch order is not in this PVF) — caller must skip, never guess.
    // NOTE: Duelist (decisive halberd) has no Lv.100 sealed halberd in this PVF (only up to Lv.95);
    // lancer is unmapped anyway (branch order unverified), so no fallback is coded here.
    public static uint? Level100WeaponFor(int job, int branch)
    {
        return (job, branch) switch
        {
            (0, 1) => 101040582u, // 剑魂 光剑 密制单刃光剑
            (0, 2) => 101000855u, // 鬼泣 短剑 密制灵魂劫取剑
            (0, 3) => 101030885u, // 狂战士 巨剑 密制覆边巨剑
            (0, 4) => 101000855u, // 阿修罗 短剑 密制灵魂劫取剑
            (0, 5) => 101011020u, // 剑影 太刀 密制克罗索刀
            (1, 1) => 102010676u, // 气功师 臂铠 密制粉碎者臂铠
            (1, 2) => 102000621u, // 散打 拳套 密制念之动视手套
            (1, 3) => 102020578u, // 街霸 利爪 密制灵魂火焰利爪
            (1, 4) => 102010676u, // 柔道家 臂铠 密制粉碎者臂铠
            (2, 1) => 104000651u, // 漫游枪手 左轮 密制弹膛左轮枪
            (2, 2) => 104030634u, // 枪炮师 手炮 密制双轨火焰手炮
            (2, 3) => 104010634u, // 机械师 自动手枪 密制眩晕枪
            (2, 4) => 104010634u, // 弹药专家 自动手枪 密制眩晕枪
            (2, 5) => 104010634u, // 合金战士 自动手枪 密制眩晕枪
            (3, 1) => 106030702u, // 元素师 法杖 密制冲角石法杖
            (3, 2) => 106030702u, // 召唤师 法杖 密制冲角石法杖
            (3, 3) => 106000601u, // 战斗法师 矛 密制誓言之矛
            (3, 4) => 106040574u, // 魔道学者 扫把 密制夜空扫把
            (3, 5) => 106040574u, // 小魔女 扫把 密制夜空扫把
            (4, 1) => 108000594u, // 圣骑士 十字架 密制缚罪十字架
            (4, 2) => 108020493u, // 蓝拳圣使 图腾 密制冲击爆裂图腾
            (4, 3) => 108040557u, // 驱魔师 战斧 密制艾希莫特利战斧
            (4, 4) => 108030607u, // 复仇者 镰刀 密制杉木凶口镰刀
            (6, 1) => 109000560u, // 刺客 匕首 密制改造廓尔喀刀
            (6, 2) => 109030487u, // 死灵术士 手杖 密制塞尔格鲁斯手杖
            (6, 3) => 109040368u, // 忍者 苦无 密制气之流动
            (6, 4) => 109010512u, // 影舞者 双剑 密制万金油双剑
            (12, 1) => 101030885u, // 精灵骑士 巨剑 密制覆边巨剑 (shared with swordman)
            (12, 2) => 106020670u, // 混沌魔灵 魔杖 密制宝石眼魔杖 (shared with mage)
            (12, 3) => 101020801u, // 帕拉丁 钝器 密制碾压巨锤 (shared with swordman)
            (12, 4) => 101011020u, // 龙骑士 太刀 密制克罗索刀 (shared with swordman)
            _ => null,
        };
    }

    public static bool HasLevel100Weapon(CharRow row)
    {
        try
        {
            using JsonDocument doc = JsonDocument.Parse(row.StateJson);
            return doc.RootElement.TryGetProperty("level100_weapon_granted", out var value) && value.ValueKind == JsonValueKind.True;
        }
        catch
        {
            return false;
        }
    }

    private static string WithLevel100WeaponGranted(string stateJson)
    {
        try
        {
            JsonObject obj = JsonNode.Parse(stateJson)?.AsObject() ?? new JsonObject();
            obj["level100_weapon_granted"] = true;
            return obj.ToJsonString();
        }
        catch
        {
            return stateJson;
        }
    }

    // Grants the Lv.100 magic-seal weapon for the character's (Job, branch) to the backpack.
    // Separate flag from the armor grant, so a weapon can be granted even when the armor
    // mastery for that (Job, branch) is still undecided, and vice versa.
    // Returns the granted (ItemId, Slot), or null when nothing was granted
    // (not Lv.100 yet, already granted, or (Job, branch) weapon unconfirmed).
    // The caller sends op14 UpdateItem14 for the granted item so the client sees it at once.
    public (CharRow? Row, (uint ItemId, int Slot)? Granted) EnsureLevel100Weapon(string accountId, int charId)
    {
        CharRow charRow = FindCharacter(charId);
        if ((object)charRow == null || charRow.AccountId != accountId)
            return (Row: null, Granted: null);
        if (charRow.Level < 100 || HasLevel100Weapon(charRow))
            return (Row: charRow, Granted: null);
        uint? weaponId = Level100WeaponFor(charRow.Job, GetGrowType(charRow) & 15);
        if (weaponId == null)
            return (Row: charRow, Granted: null);
        var added = AddInventoryItem(accountId, charId, weaponId.Value, 1);
        if ((object)added.Row == null || added.Slot < 0)
            return (Row: charRow, Granted: null);
        CharRow? committed = MutateState(accountId, charId, (string st) => WithLevel100WeaponGranted(st));
        return (Row: committed ?? added.Row, Granted: ((uint)weaponId.Value, added.Slot));
    }
}
