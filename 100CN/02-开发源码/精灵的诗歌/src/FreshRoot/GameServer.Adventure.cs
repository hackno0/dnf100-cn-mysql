using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading.Tasks;

namespace FreshRoot;

public sealed partial class GameServer
{
    private async Task SendAdventureNameAsync(Stream stream, GameSession s)
    {
        s.AdventureGroup = string.IsNullOrEmpty(s.Account) ? null : _store.GetAdventureGroup(s.Account);
        await SendAsync(stream, s, 0, 1363, Packets.AdventureName(s.AdventureGroup ?? ""), "adventure-name1363");
    }

    // The selection screen reads the account cache as it draws the roster.
    // N1363 initializes the group and its handlers but carries no level. N1331
    // fills in the name and the level. Zero is the unselected actor here, not a
    // roster index. Do not credit login, publish to peers or select a character.
    private async Task<bool> PrimeRosterAdventureAsync(Stream stream, GameSession s)
    {
        if (s.AdventureRosterSent || !s.Authed || s.Selected != null || s.Phase != "CharacterList" ||
            string.IsNullOrEmpty(s.Account) || string.IsNullOrEmpty(_store.GetAdventureGroup(s.Account)))
            return false;

        var profile = _store.GetAdventureProfile(s.Account);
        if (string.IsNullOrEmpty(profile.Name)) return false;
        s.AdventureGroup = profile.Name;
        await SendAsync(stream, s, 0, 1363, Packets.AdventureName(profile.Name), "roster-adventure-name1363");
        await SendAsync(stream, s, 0, 1331, Packets.AdventureInfo(0, profile, reply: false), "roster-adventure-profile1331");
        s.AdventureRosterSent = true;
        return true;
    }

    private const int CharacterNameBytes = 12;

    private static bool TryDecodeClientName(byte[] body, int offset, int size, int limit, out string name)
    {
        name = "";
        if (size < 1 || size > limit || size > body.Length - offset) return false;
        var encoding = Encoding.GetEncoding(54936);
        name = encoding.GetString(body, offset, size);
        return !string.IsNullOrWhiteSpace(name) && !name.Any(char.IsControl) &&
            encoding.GetBytes(name).AsSpan().SequenceEqual(body.AsSpan(offset, size));
    }

    // C684 precedes C5 even when the account already has a group. The client
    // expects just the success byte. Checking a role must never register a group.
    private async Task CharacterNameRequestAsync(Stream stream, GameSession s, byte[] body)
    {
        int size = body.Length >= 4 ? BitConverter.ToInt32(body) : -1;
        if (!s.Authed || string.IsNullOrEmpty(s.Account) ||
            !TryDecodeClientName(body, 4, size, CharacterNameBytes, out var name))
        {
            await SendAsync(stream, s, 1, 684, Packets.Fail(1), "character-name-invalid684");
            return;
        }
        if (!_store.IsCharacterNameAvailable(name))
        {
            await SendAsync(stream, s, 1, 684, Packets.Fail(1), "character-name-taken684");
            return;
        }
        await SendAsync(stream, s, 1, 684, Packets.Ack(), "character-name-available684");
    }

    private async Task AdventureNameRequestAsync(Stream stream, GameSession s, ushort op, byte[] body)
    {
        // C1436 and C1430 both echo the length and name. Only persist a matching
        // confirmation on this account. A standalone echo cannot rename a group.
        var pending = s.PendingAdventureName;
        s.PendingAdventureName = null;
        int size = body.Length >= 4 ? BitConverter.ToInt32(body) : -1;
        if (!s.Authed || string.IsNullOrEmpty(s.Account) || !TryDecodeClientName(body, 4, size, 16, out var name))
        {
            await SendAsync(stream, s, 1, op, Packets.Fail(1), "adventure-name-invalid");
            return;
        }
        bool confirm = op == 1430 && pending is { } previous &&
            previous.Account == s.Account && previous.Name == name;
        if ((op == 1436 || confirm) && !_store.RegisterAdventureName(s.Account, name, preview: !confirm))
        {
            await SendAsync(stream, s, 1, op, Packets.Fail(1), "adventure-name-unavailable");
            return;
        }
        if (op == 1436) s.PendingAdventureName = (s.Account, name);
        await SendAsync(stream, s, 1, op, Packets.Ack(body[..(size + 4)]),
            op == 1436 ? "adventure-name-check1436" : "adventure-name-echo1430");
        if (!confirm) return;
        s.AdventureGroup = name;
        await ShareAdventureProfileAsync(s, _store.GetAdventureProfile(s.Account));
    }

    private static void RememberAdventure(GameSession s, int character, AdventureProfile profile)
    {
        s.AdventureGroup = profile.Name;
        s.AdventureOwner = character;
        s.Adventure = profile.Progress;
        s.AdventureDay = profile.LoginDay;
    }

    // A character may change a monthly limit, spend crystals or consume
    // capsules while another character on the account still has the old HUD.
    // The subject id in each copy must be the recipient's own character.
    private IEnumerable<GameSession> OtherAdventureMembers(GameSession source) =>
        _online.Values.Where(other => other != source && other.Account == source.Account &&
            CurrentPlayer(other) && other.AdventureOwner == other.Selected.Id).ToArray();

    // One source for the native level effect: the selected role's live account.
    // Do not pre-add the four base attributes; the native actor level does that.
    private int NativeAdventureLevelFor(GameSession s) =>
        s.Selected is {} row && row.AccountId==s.Account && !_store.PostgresUp
            ? _store.AdventureFor(row.AccountId).Level : 0;

    private static bool AdventureRoleLevelChanged(AdventureProgress before,AdventureProgress after) =>
        before.Level != after.Level;

    private async Task RefreshAdventureRoleLevelAsync(GameSession s,int character,string account)
    {
        if (!CurrentPlayer(s) || s.Account!=account || s.Selected?.Id!=character ||
            s.Selected.AccountId!=account || s.Phase is not ("Dungeon" or "Town")) return;
        var fresh=s.Phase=="Dungeon" ? DungeonUserInfo549For(s) : TownUserInfo549For(s);
        await SendToSessionAsync(s,0,2,fresh,"adventure-account-attributes");
    }

    private async Task ShareAdventureProfileAsync(GameSession source, AdventureProfile profile)
    {
        foreach (var other in OtherAdventureMembers(source))
        {
            int character = other.Selected.Id;
            bool renamed = other.AdventureGroup != profile.Name;
            bool roleLevelChanged = AdventureRoleLevelChanged(other.Adventure,profile.Progress);
            bool skillChange = roleLevelChanged;
            if (other.Adventure.Materials != profile.Progress.Materials)
                await SendToSessionAsync(other, 0, 13, Packets.AradInventory(profile.Progress.Materials), "arad-shared-materials13");
            RememberAdventure(other, character, profile);
            if (renamed)
                await SendToSessionAsync(other, 0, 1363, Packets.AdventureName(profile.Name), "adventure-shared-name1363");
            await SendToSessionAsync(other, 0, 1331, Packets.AdventureInfo((ushort)character, profile, false),
                "adventure-shared1331");
            if (skillChange && _store.AdventureSkillView(source.Account,profile.Progress.Level) is { } skillView)
                await SendToSessionAsync(other,0,1878,skillView,"arad-shared-level1878");
            if (roleLevelChanged) await RefreshAdventureRoleLevelAsync(other,character,source.Account);
        }
    }

    // N1331 initializes the HUD. C1395 uses the same fields, prefixed by
    // the command result. Only the latter asks the native UI to open.
    private async Task PublishAdventureAsync(Stream stream, GameSession viewer, GameSession subject, bool reply)
    {
        var row = subject.Selected;
        if (row == null || row.AccountId != subject.Account) return;
        if (subject == viewer)
            await SyncAdventureChallengesAsync(stream, subject, refreshRoster: true, retry: true, opening: reply);
        else if (reply)
            await SendVisitingChallengesAsync(stream, viewer, row.AccountId);
        var profile = _store.GetAdventureProfile(row.AccountId);
        // Equal attribute tiers can still have different native levels.
        bool roleLevelChanged = subject==viewer && viewer.AdventureOwner==row.Id &&
            AdventureRoleLevelChanged(viewer.Adventure,profile.Progress);
        bool skillChange = !reply && roleLevelChanged;
        if (subject == viewer)
        {
            if (viewer.AdventureOwner != row.Id || viewer.Adventure.Materials != profile.Progress.Materials)
                await SendAsync(stream, viewer, 0, 13, Packets.AradInventory(profile.Progress.Materials), "arad-materials13");
            RememberAdventure(viewer, row.Id, profile);
        }
        byte[] data = Packets.AdventureInfo(checked((ushort)row.Id), profile, reply);
        if (reply) await SendAsync(stream, viewer, 1, 1395, data, "adventure-open1395");
        else await SendAsync(stream, viewer, 0, 1331, data, "adventure-profile1331");
        if (skillChange && _store.AdventureSkillView(row.AccountId,profile.Progress.Level) is { } skillView)
            await SendAsync(stream,viewer,0,1878,skillView,"arad-level1878");
        if (roleLevelChanged) await RefreshAdventureRoleLevelAsync(viewer,row.Id,row.AccountId);
        if (!reply && subject == viewer) await ShareAdventureProfileAsync(subject, profile);
    }

    private async Task UpdateAdventureProgressAsync(Stream stream, GameSession s)
    {
        if (s.Selected == null || s.Selected.AccountId != s.Account || s.AdventureOwner != s.Selected.Id) return;
        var next = _store.AdventureFor(s.Account);
        if (s.Adventure == next) return;
        bool refresh = next.Points != s.Adventure.Points || next.Level != s.Adventure.Level ||
            next.Glory != s.Adventure.Glory || next.Coins != s.Adventure.Coins;
        if (next.Materials != s.Adventure.Materials)
        {
            await PublishAdventureAsync(stream, s, s, reply: false);
            return;
        }
        await SendAsync(stream, s, 0, 1337, Packets.AdventureUpdate((ushort)s.Selected.Id, next), "adventure-progress1337");
        if (refresh)
        {
            await PublishAdventureAsync(stream, s, s, reply: false);
            return;
        }
        s.Adventure = next;
        foreach (var other in OtherAdventureMembers(s))
        {
            if (other.Adventure == next) continue;
            other.Adventure = next;
            await SendToSessionAsync(other, 0, 1337, Packets.AdventureUpdate((ushort)other.Selected.Id, next),
                "adventure-shared-progress1337");
        }
    }

    private async Task SyncAdventureAfterCommandAsync(Stream stream, GameSession s, CharRow before, ushort op)
    {
        var row = s.Selected;
        if (before == null || row == null || row.Id != before.Id || s.AdventureOwner != row.Id ||
            row.AccountId != s.Account) return;
        if (op==34 && s.Phase=="Town" && row.StateJson.Contains(TitleBook.MailQueue,StringComparison.Ordinal))
        {
            await FlushAdventureQueueAsync(s,TitleBook.MailQueue);
            if (s.Selected==null || s.Selected.Id!=row.Id || s.Selected.AccountId!=s.Account) return;
            row=s.Selected;
            await ActivityFeedbackAsync(stream,s,row.StateJson.Contains(TitleBook.MailQueue,StringComparison.Ordinal)
                ? "称号簿整页奖励还有邮件待投递，回城重新打开冒险团可重试。"
                : "称号簿整页奖励已寄到当前角色的邮箱，请查收。");
        }
        bool aradDue = s.AradRefreshAt > 0 && DateTimeOffset.UtcNow.ToUnixTimeSeconds() >= s.AradRefreshAt;
        if (aradDue)
            await RefreshAradTimeAsync(stream, s);
        bool changed = before.StateJson != row.StateJson;
        if (row.Level >= 100 && changed)
            await SendMasteryIfChangedAsync(stream, s, force: false);
        if (s.AdventureDay < CharStore.AdventureServiceDay())
        {
            // A session may straddle the Thursday or the first-of-month
            // reset without leaving the dungeon or reopening the window.
            _store.NoteAdventureLogin(row);
            await SendNpcFavorAsync(stream,s);
            await PublishAdventureAsync(stream, s, s, reply: false);
            await InitializeAradAsync(stream, s);
            return;
        }
        if (op is 34 or 39 or 42 or 46 or (>= 1793 and <= 1805) or (>= 1833 and <= 1836) ||
            aradDue || changed || before.Level != row.Level)
        {
            // #37 must remember Lv11 before C239 can clear this profession.
            // Production, enchanting and disassembly do not level the player.
            bool expertCap = changed && op is (26 or 235 or 238 or 593) &&
                ExpertJobs.State(row)?["level"]?.GetValue<int>() == 11 &&
                ExpertJobs.State(before)?["level"]?.GetValue<int>() != 11;
            await SyncAdventureChallengesAsync(stream, s,
                refreshRoster: expertCap || (op == 34 && changed) || before.Level != row.Level,
                retry: op == 42 || changed);
        }
        if (!changed && before.Level == row.Level && op is not (39 or 46)) return;
        bool walletChanged = changed && _store.AdventureMaterials(s.Account) != s.Adventure.Materials;
        bool roleChanged = CharStore.GetGrowType(before) != CharStore.GetGrowType(row);
        // Party power also comes from armor, accessories, avatars and jade.
        // The separate collection page only shows a level-qualified weapon.
        if ((roleChanged || op is 19 or 80 or 1722) && AradRoster.HeroChanged(before,row))
            await RefreshAradHeroesAsync(s);
        bool memberChanged = (op == 19 || before.Level != row.Level) && AdventureRules.Collectible(row) &&
            (before.Level != row.Level || CharStore.GetEquipment(before).FirstOrDefault(e => e.EquipSlot == 11).ItemId !=
                CharStore.GetEquipment(row).FirstOrDefault(e => e.EquipSlot == 11).ItemId);
        if (walletChanged || roleChanged || memberChanged)
            await PublishAdventureAsync(stream, s, s, reply: false);
        else if (op is 39 or 46 or 34 or 95 or 160 or 475 or 507 or 510 || before.Level != row.Level ||
            (changed && (row.Level >= 100 || CharStore.GetExp(before) != CharStore.GetExp(row))))
            await UpdateAdventureProgressAsync(stream, s);
    }

    // 100CN adventurersystem2018.etc, 骁勇结晶商品.tsv and 其他商店.tsv.
    private static string AdventureProductName(int item) => item switch
    {
        10304122 => "远古精灵的改良秘药",
        10303908 => "升级券 (Lv10~19)",
        10303909 => "升级券 (Lv20~29)",
        10303910 => "升级券 (Lv30~39)",
        10303911 => "升级券 (Lv40~49)",
        10303912 => "升级券 (Lv50~69)",
        10303913 => "升级券 (Lv70~85)",
        10312577 => "升级券 (Lv86~89)",
        10312578 => "升级券(Lv90~94)",
        10303916 => "2次觉醒和自觉任务完成券",
        10303917 => "辅助装备任务完成券",
        10303918 => "魔法石任务完成券",
        10303919 => "耳环任务完成券",
        10312670 => "黑暗之眼灵能碎片礼盒 (130个)",
        10312673 => "最高天神器装备自选礼盒",
        10304133 => "强烈的气息礼盒 (84个)",
        10312671 => "随机护石礼盒",
        10312672 => "随机符文原石 (3个)",
        10312674 => "时间引导石礼盒 (100个)",
        10099775 => "传说灵魂",
        10315244 => "Lv85史诗装备自选礼盒",
        10316361 => "冒险宝石",
        10316425 => "冒险礼盒 [1阶段]",
        10316423 => "冒险礼盒 [2阶段]",
        10316424 => "冒险礼盒 [3阶段]",
        10316422 => "代号 : 希望追加入场券",
        10316420 => "无相冥渊追加入场券 (1次)",
        10316681 => "角色熟练等级经验值胶囊",
        10316990 => "强烈的气息礼盒 (84个)",
        10316987 => "随机护石礼盒",
        10316988 => "随机符文原石 (3个)",
        10316989 => "时间引导石礼盒 (100个)",
        10316986 => "传说灵魂",
        10316421 => "冒险卡片册",
        10316985 => "Lv85史诗装备自选礼盒",
        _ => $"道具 {item}"
    };

    private async Task HandleAdventureAsync(Stream stream, GameSession s, ushort op, byte[] body)
    {
        if (!CurrentPlayer(s))
        {
            await SendAsync(stream, s, 1, op, Packets.Fail(1), "adventure-no-character");
            return;
        }
        if (op == 1395 && body.Length == 2)
        {
            ushort target = BitConverter.ToUInt16(body);
            if (target == s.Selected.Id || target is 0 or ushort.MaxValue)
            {
                if (s.Phase=="Town" && (s.Selected.StateJson.Contains(CharStore.AradMailQueue,StringComparison.Ordinal) ||
                    s.Selected.StateJson.Contains(TitleBook.MailQueue,StringComparison.Ordinal)))
                    await FlushAradMailAsync(s);
                _store.NoteAdventureLogin(s.Selected);
                await InitializeAradAsync(stream, s);
                await PublishAdventureAsync(stream, s, s, reply: true);
                return;
            }
            if (_online.TryGetValue(target, out var peer) && CurrentPlayer(peer) &&
                (SharesTown(s, peer) || SameActiveParty(s, peer)))
            {
                await PublishAdventureAsync(stream, s, peer, reply: true);
                return;
            }
        }
        else if (op == 1406 && s.Phase == "Town" && body.Length == 9)
        {
            var before = s.Selected;
            int priorCoins = s.Adventure.Coins;
            int id = BitConverter.ToInt32(body, 1), quantity = BitConverter.ToInt32(body, 5);
            string failure = "商品或角色状态已变化，请重新打开商店。";
            var row = body[0] == 0 && AdventureRules.Product(id) is { } product
                ? _store.BuyAdventureItem(before, product, quantity, message=>failure=message)
                : AdventureRules.OtherOffer(body[0], id) is { } offer
                    ? _store.BuyAdventureOffer(before, offer, quantity, message=>failure=message) : null;
            if (row != null)
            {
                ApplyTicketRow(s, row);
                await SendQuestInventoryChangesAsync(stream, s, before, row);
                await PublishAdventureAsync(stream, s, s, reply: false);
                await SendAsync(stream, s, 1, op, Packets.Ack(), "adventure-item1406");
                if (AdventureRules.Currency(id)==TeamCurrency.Summon)
                    await ActivityFeedbackAsync(stream,s,$"{AdventureProductName(id)} ×{quantity} 已存入冒险团的召唤材料，账号内共用。");
                else
                    await PublishBagReceiptAsync(stream,s,"冒险团商店",before,row,AdventureProductName);
                // Re-enable the native C1805 request only after the shop
                // freed wallet space. Never grant from the shop itself.
                if (priorCoins > s.Adventure.Coins && _store.AradAction(s.Selected,1395,[]) is { } view &&
                    AradRoster.LoginDue(view.State,view.Today)>0)
                    await SendAsync(stream,s,0,1883,Packets.AradStatus(view),"arad-login-space1883");
                return;
            }
            await SendAsync(stream,s,1,op,Packets.Fail(1),"adventure-shop-rejected1406");
            await ActivityFeedbackAsync(stream,s,$"冒险团商店未购买成功。{failure}");
            return;
        }
        else if (op == 1491 && s.Phase == "Town" && body.Length == 0)
        {
            var before = s.Selected;
            var row = _store.ClaimGrowthCapsule(before);
            if (row != null)
            {
                ApplyTicketRow(s, row);
                await SendAdventureLevelAsync(stream, s);
                await UpdateAdventureProgressAsync(stream, s);
                await SendAsync(stream, s, 1, op, Packets.Ack(), "adventure-capsule1491");
                await ActivityTextAsync(stream,s,$"已领取冒险团成长胶囊，当前角色获得 {CharStore.GetExp(row)-CharStore.GetExp(before):N0} 点经验。");
                return;
            }
            await UpdateAdventureProgressAsync(stream, s);
            await SendAsync(stream,s,1,op,Packets.Fail(1),"adventure-capsule-rejected1491");
            string reason = before.Level is < AdventureRules.CapsuleMinLevel or > AdventureRules.CapsuleMaxLevel
                ? $"成长胶囊仅供 {AdventureRules.CapsuleMinLevel} 至 {AdventureRules.CapsuleMaxLevel} 级角色领取。"
                : s.Adventure.Capsule < AdventureRules.CapsuleUnit
                    ? "还没有攒满一个成长胶囊。"
                    : "本次未能领取成长胶囊，请重新打开冒险团。";
            await ActivityFeedbackAsync(stream,s,reason);
            return;
        }
        else if (op == 1468 && body.Length == 2 && body[0] < 16)
        {
            int job = body[0], stage = (body[1] >> 4) & 7;
            int branch = job is 9 or 10 ? 1 : body[1] & 15;
            var profile = _store.GetAdventureProfile(s.Account);
            var eligible = profile.Members.Where(c => c.Job == job && AdventureRules.Branch(c) == branch &&
                AdventureRules.Stage(c) >= stage);
            await SendAsync(stream, s, 1, op, Packets.AdventureCandidates(ChannelOp1For(s)[7], eligible),
                "adventure-members1468");
            return;
        }
        else if (s.Phase == "Town" && ((op == 1469 && body.Length == 7) || (op == 1470 && body.Length == 2)))
        {
            bool set = op == 1469;
            int job = body[^2], branch = job is 9 or 10 ? 1 : body[^1] & 15;
            int character = set ? BitConverter.ToInt32(body, 1) : 0;
            if (job < 16 && (!set || (character > 0 && body[0] == ChannelOp1For(s)[7])))
            {
                var chosen = _store.SetAdventureDisplay(s.Account, job, branch, character, set ? (body[^1] >> 4) & 7 : 0);
                if (chosen != null)
                {
                    await SendAsync(stream, s, 1, op, set ? Packets.AdventureMemberChanged(chosen) : Packets.Ack(),
                        "adventure-display");
                    await PublishAdventureAsync(stream, s, s, reply: false);
                    return;
                }
            }
        }
        await SendAsync(stream, s, 1, op, Packets.Fail(1), "adventure-request-rejected");
    }

    private async Task UseAdventureItemAsync(Stream stream, GameSession s, ushort slot, uint instance, ShopItem product)
    {
        var before = s.Selected;
        CharRow row = null;
        uint[] quests = Array.Empty<uint>();
        if (before != null && CharStore.AdventureItemUsable(before, slot, product) &&
            CharStore.GetInventory(before).Any(i => i.Slot == slot && i.ItemId == product.Item && i.Count == 1) &&
            (product.Effect == ShopEffect.QuestExp || (s.Phase == "Town" &&
                (DateTimeOffset.UtcNow - s.LastTicketUse).TotalMilliseconds >= product.Cooldown)))
        {
            if (product.Effect == ShopEffect.Slot)
            {
                int bit = QuestCatalog.EquipSlotBit(product.EndQuest);
                if (bit != 0 && (CharStore.GetEquipSlotStat(before) & bit) == 0 &&
                    !CharStore.GetCompletedQuests(before).Contains(product.EndQuest))
                {
                    quests = new[] { product.StartQuest, product.EndQuest };
                    row = _store.CommitCompletionTicket(before, slot, product.Item, quests, bit, null).Row;
                }
            }
            else if (product.Effect is ShopEffect.Level or ShopEffect.QuestExp)
                row = _store.UseAdventureGrowth(before, slot, product);
            // The second awakening ticket uses the dedicated 507 action.
        }
        if (row == null)
        {
            await SendAsync(stream, s, 1, 44, Packets.Fail(20), "adventure-use-rejected44");
            return;
        }
        if (product.Effect != ShopEffect.QuestExp) s.LastTicketUse = DateTimeOffset.UtcNow;
        ApplyTicketRow(s, row);
        var ack = new List<byte> { 1 };
        Wire.PutU16(ack, slot);
        ack.Add(0);
        Wire.PutU32(ack, instance);
        Wire.PutU32(ack, (uint)product.Item);
        await SendAsync(stream, s, 1, 44, ack.ToArray(), "adventure-use44");
        await SendAsync(stream, s, 0, 14, Packets.UpdateItem14(slot, uint.MaxValue, 0), "adventure-used14");
        if (quests.Length > 0) await ProjectCompletionTicketsAsync(stream, s, quests);
        if (product.Effect == ShopEffect.Level) await SendAdventureLevelAsync(stream, s);
    }

    private async Task SendAdventureLevelAsync(Stream stream, GameSession s)
    {
        var row = s.Selected;
        await SendAsync(stream, s, 0, 37, Packets.ExpBody((byte)row.Level, CharStore.GetExp(row),
            (ushort)AvailableSp(s, row.Level)), "adventure-character37");
        await SendAsync(stream, s, 0, 19, SkillPacketFor(s), "adventure-skills19");
        await SendAsync(stream, s, 0, 561, Packets.ActiveQuestList(QuestCatalog.EffectiveAccepted(row, s.AcceptedQuests), row),
            "adventure-active-quests561");
        await SendAsync(stream, s, 0, 21, Packets.QuestList(row.Level, QuestCatalog.Available(row, Activities)),
            "adventure-quests21");
    }
}
