#nullable enable
using System;
using System.IO;
using System.Linq;
using System.Text.Json.Nodes;
using System.Threading.Tasks;

namespace FreshRoot;

internal static partial class Ekern
{
    // The map cycle is a property of the character. It must not depend on
    // whether the daily is in the quest log, abandoned or already turned in.
    internal static bool OnRoute(GameSession s) =>
        s.ActiveDungeonRoute is { Quest: 0 } route && route.Dungeon == s.DungeonId &&
        Is(s.DungeonId) && s.SpecialRunKind == 0 && s.SirocoChainQuest == 0;

    internal static bool Won(GameSession s)
    {
        if (!OnRoute(s) || s.EkernEntry == Guid.Empty || s.ActiveDungeonRoute!.Boss != s.MapId ||
            !s.KilledByMap.TryGetValue(s.MapId,out var dead)) return false;
        uint boss = (s.DungeonId,s.MapId) switch
        {
            (Temple,74195) => 107001723,
            (Temple,74203) => 107001724,
            (Trial,300002) => 107001865,
            _ => 0
        };
        if (boss == 0 || !Packets.BaseRoomMonsters(s.MapId).Any(a =>
                a.Item2 == boss && a.Item4 == 3 && dead.Contains(a.Item1))) return false;
        if (s.DungeonId == Trial) return GameServer.StoryRoomCleared(s,s.MapId);
        // 5097 has [ignore default dungeon clear]. bosschecker.act
        // destroys PO 53764 only once the room's boss is gone.
        return s.DestroyedQuestObjects.ContainsKey((s.MapId,Checker));
    }
}

public sealed partial class GameServer
{
    private async Task<bool> CheckEkernEntryAsync(Stream stream,GameSession s,uint dungeon)
    {
        if (!Ekern.Is(dungeon)) return true;
        string? reason = !CurrentPlayer(s) || s.Selected is not {} row || _store.PostgresUp ||
            s.SpecialRunKind!=0 || s.SpecialRunPartyId!=0 || s.Town!=35 || s.Area!=1 ||
            s.Phase is not ("Town" or "DungeonSelect") || _parties.Members(s.PartyId).Count>1
            ? "请独自在魔界集结地的艾肯入口选图。"
            : row.Level<90 || !CharStore.GetCompletedQuests(row).Contains(2941u)
            ? "90 级后先找休亚交付《冒险传说》。"
            : !CharStore.CanEnterEkern(row,dungeon,DateTimeOffset.UtcNow)
            ? CharStore.EkernStatus(row,DateTimeOffset.UtcNow)
            : QuestCollectionDrops.Held(row,10161610)<5
            ? "每次需要 5 个未锁定的诞生之芽。本次未扣材料和次数。" : null;
        if (reason==null) return true;
        await SendAsync(stream,s,1,16,Packets.Fail(20),"ekern-requirements16");
        if (CurrentPlayer(s)) await ActivityFeedbackAsync(stream,s,"艾肯 · "+reason);
        return false;
    }

    // Same daily-only incount row as 4000. The remaining entries are not
    // clear counts. A failed run does not unlock the next part of the cycle.
    private async Task PublishEkernCountsAsync(Stream stream,GameSession s)
    {
        if (_store.PostgresUp || !CurrentPlayer(s) || s.SpecialRunKind!=0 ||
            s.Selected is not {Level:>=90} row || row.AccountId!=s.Account ||
            !QuestCatalog.EffectiveCompleted(row).Contains(2941u))return;
        var (temple,trial)=CharStore.EkernRemaining(row,DateTimeOffset.UtcNow);
        async Task SendRemaining(uint dungeon,byte left)
        {
            var count=new byte[6];
            BitConverter.GetBytes(dungeon).CopyTo(count,0);
            count[4]=left;
            count[5]=byte.MaxValue;
            await SendAsync(stream,s,0,537,count,"ekern-entries537");
        }
        await SendRemaining(Ekern.Temple,temple);
        await SendRemaining(Ekern.Trial,trial);
    }

    private async Task ShowEkernResultAsync(Stream stream,GameSession s)
    {
        if (!CurrentPlayer(s) || s.Selected is not {} row || !Ekern.OnRoute(s)) return;
        await PublishEkernCountsAsync(stream,s);
        await SendAsync(stream,s,0,561,Packets.ActiveQuestList(
            QuestCatalog.EffectiveAccepted(row,s.AcceptedQuests),row),"ekern-clear561");
        string progress=CharStore.EkernStatus(row,DateTimeOffset.UtcNow);
        if (s.AcceptedQuests.Contains(Ekern.Daily))
            progress+=" "+CharStore.EkernTaskText(row);
        await ActivityFeedbackAsync(stream,s,"艾肯 · "+progress);
    }

    private async Task<bool> HandleEkernObjectAsync(Stream stream,GameSession s,uint code,byte[] body)
    {
        if (s.DungeonId != Ekern.Temple || code != Ekern.Checker) return false;
        if (!Ekern.OnRoute(s) || s.EkernEntry == Guid.Empty || s.MapId is not (74195 or 74203) ||
            s.ActiveDungeonRoute!.Boss != s.MapId || !QuestObjects.IsObjectReport(body) ||
            !CurrentPlayer(s) || s.Phase != "Dungeon" || s.PlayerDead || s.SettlementStarted || s.SettlementPublished)
            return true;
        // Both notifications are required, in either order. The object is
        // never fed into monster loot, death counters, EXP or card logic.
        s.DestroyedQuestObjects[(s.MapId,code)] = 1;
        if (Ekern.Won(s))
        {
            s.SettlementStarted = true;
            await ReviveClearedPartyAsync(s);
            await SendAsync(stream,s,0,31,new byte[1],"ekern-clear31");
        }
        return true;
    }
}

public sealed partial class CharStore
{
    // dungeonincountinfo.etc (3/1, no weekly cap) and dungeoncyclesystem.etc.
    // Spent entries and successful clears are deliberately different.
    private static (int Entered, int Cleared, int Trials) EkernUsage(JsonObject root, string day) =>
        root["ekern_day"]?.GetValue<string>() == day
            ? (ReadCount(root,"ekern_entries"), ReadCount(root,"ekern_clears"), ReadCount(root,"ekern_trials"))
            : (0,0,0);

    internal static (byte Temple,byte Trial) EkernRemaining(CharRow row,DateTimeOffset now)
    {
        var (entered,_,trials)=EkernUsage(JsonNode.Parse(row.StateJson)!.AsObject(),DungeonCountsDay(now));
        return ((byte)Math.Max(0,3-entered),(byte)Math.Max(0,1-trials));
    }

    internal static string EkernStatus(CharRow row,DateTimeOffset now)
    {
        var (entries,clears,trials)=EkernUsage(JsonNode.Parse(row.StateJson)!.AsObject(),DungeonCountsDay(now));
        return trials>0 ? "今日试炼已进场。" :
            clears>=3 ? "今日神殿已通关 3 次，可以进入试炼。" :
            entries>=3 ? $"今日神殿已进 3 次，实际通关 {clears} 次。请在每日重置后再挑战。" :
            $"今日神殿已通关 {clears}/3 次，还可进 {3-entries} 次。通关 3 次后开放试炼。";
    }

    internal static string EkernTaskText(CharRow row)
    {
        var count=EpicQuests.GetHuntCounts(row,Ekern.Daily);
        if (count.Length!=2) return "请查看任务栏。";
        return count[0]>=3 && count[1]>=1
            ? "目标已达成，请在任务面板交付《为战斗而生的种族》。"
            : $"任务进度为神殿 {Math.Min(count[0],3)}/3，试炼 {Math.Min(count[1],1)}/1。";
    }

    private static bool EkernAvailable(JsonObject root, uint dungeon, string day)
    {
        var (entries,clears,trials) = EkernUsage(root,day);
        if (clears > entries || entries > 3 || trials != 0) return false;
        return dungeon == Ekern.Temple ? entries < 3 : dungeon == Ekern.Trial && clears == 3;
    }

    internal static bool CanEnterEkern(CharRow? row,uint dungeon,DateTimeOffset now) =>
        row is { Level: >=90 } && QuestCatalog.EffectiveCompleted(row).Contains(2941u) &&
        EkernAvailable(JsonNode.Parse(row.StateJson)!.AsObject(),dungeon,DungeonCountsDay(now));

    // PrepareQuestDungeon commits this plan with unlocked materials and
    // automatic mission acceptance. No separate save or extra fatigue charge.
    private static string? SpendEkernEntry(CharRow row,uint dungeon,DateTimeOffset now)
    {
        if (!CanEnterEkern(row,dungeon,now)) return null;
        var root = JsonNode.Parse(row.StateJson)!.AsObject();
        var day = DungeonCountsDay(now);
        var (entries,clears,trials) = EkernUsage(root,day);
        root["ekern_day"] = day;
        root["ekern_entries"] = entries + (dungeon == Ekern.Temple ? 1 : 0);
        root["ekern_clears"] = clears;
        root["ekern_trials"] = trials + (dungeon == Ekern.Trial ? 1 : 0);
        root["ekern_map"] = (int)dungeon;
        root["ekern_entry"] = Guid.NewGuid().ToString("N");
        return root.ToJsonString();
    }

    internal static Guid EkernStamp(CharRow row) =>
        Guid.TryParseExact(JsonNode.Parse(row.StateJson)?["ekern_entry"]?.GetValue<string>(),"N",out var id)
            ? id : Guid.Empty;

    // The same receipt covers clear EXP, the card draw and both counters.
    // Do not credit a previous day's run to a freshly reset cycle.
    private static bool PlanEkernClear(GameSession s,CharRow row,JsonObject root)
    {
        if (s.Selected?.Id!=row.Id || s.Account!=row.AccountId || !Ekern.Won(s) ||
            s.DungeonDifficulty!=2 || (uint)ReadCount(root,"ekern_map") != s.DungeonId ||
            root["ekern_entry"]?.GetValue<string>() != s.EkernEntry.ToString("N") ||
            root["ekern_day"]?.GetValue<string>() is not { Length: > 0 } day) return false;
        var (entries,clears,trials) = EkernUsage(root,day);
        if (s.DungeonId == Ekern.Temple)
        {
            if (clears >= entries || entries > 3 || trials != 0) return false;
            root["ekern_clears"] = clears + 1;
        }
        else if (entries != 3 || clears != 3 || trials != 1) return false;
        root.Remove("ekern_entry");
        root.Remove("ekern_map");
        if (!GetAcceptedQuests(row).Contains(Ekern.Daily) || GetCompletedQuests(row).Contains(Ekern.Daily) ||
            !QuestCatalog.RequirementsMet(row,Ekern.Daily)) return true;
        int[] counts = EpicQuests.GetHuntCounts(row,Ekern.Daily);
        if (counts.Length != 2) return false;
        int temple = Math.Min(counts[0],3), trial = Math.Min(counts[1],1);
        if (s.DungeonId == Ekern.Temple) temple = Math.Min(3,temple + 1);
        else trial = 1;
        var hunts = root["epic_hunt_counts"] as JsonObject;
        if (hunts == null) root["epic_hunt_counts"] = hunts = new JsonObject();
        hunts[Ekern.Daily.ToString()] = new JsonArray(temple,trial);
        return true;
    }
}
