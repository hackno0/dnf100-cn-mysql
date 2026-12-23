#nullable enable annotations
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json.Nodes;
using System.Threading.Tasks;

namespace FreshRoot;

// [custom quest] subtype 3. Each ACT carries its own [TRIGGER QUESTEVENT].
// A boss death or a generic floor clear is never a trial report. In the
// true coffin the shared proxy 109012005 cannot identify a form by itself.
internal static class SiroccoTrials
{
    internal const uint Parent = 8736;
    internal static bool Handles(uint quest) => quest is >= 8737 and <= 8742;
    internal static int Needed(uint quest) => quest switch
    {
        8737 or 8738 or 8739 => 10,
        8740 or 8741 or 8742 => 5,
        _ => 0
    };

    internal static uint Remaining(CharRow? row, uint quest)
    {
        int total = Needed(quest);
        if (row == null) return (uint)total;
        if (CharStore.GetCompletedQuests(row).Contains(quest)) return 0;
        int have = JsonNode.Parse(row.StateJson)?["quest_clear_counts"]?[quest.ToString()]?.GetValue<int>() ?? 0;
        return (uint)(total - Math.Clamp(have, 0, total));
    }

    private static uint SceneActor(uint quest, uint dungeon, uint map) => (quest, dungeon, map) switch
    {
        // tra_tana/ballgame_fail, hanier/attack_19, vita and nex/etc_2
        (8737, 100000391 or 100000451, 100001547) => 109012001,
        (8738, 100000394 or 100000454, 100001570) => 109012010,
        (8739, 100000401 or 100000461, 100001593) => 109012049,
        (8739, 100000402 or 100000462, 100001596) => 109012048,
        // siroco_reste/attack_7, leveche/24_crystalsuccess or proc,
        // ghili/huge_end0. Only the real guide/squad final room is open.
        (8740 or 8741 or 8742, 100000411 or 100000471, 100001690) => 109012005,
        _ => 0
    };

    internal static bool InScene(GameSession s, uint quest)
    {
        uint code = SceneActor(quest, s.DungeonId, s.MapId);
        if (code == 0 || s.SpecialRunKind != SiroccoDungeons.Kind || s.Phase != "Dungeon" ||
            s.SettlementStarted || s.SettlementPublished || s.PlayerDead || s.Selected is not { } row ||
            s.Sirocco is not { Finished: false, Failed: false, InBreak: false } run ||
            run.Phase != (quest < 8740 ? 1 : 2) || run.Cleared.Contains(s.DungeonId) ||
            run.Admission is not { Paid: 10316916 } pass || pass.Members.Length != 1 ||
            pass.Members[0] != (row.Id, row.AccountId) || !pass.Allows(s.DungeonId) ||
            DateTimeOffset.UtcNow >= run.ExpiresAt) return false;
        var boss = Packets.BaseRoomMonsters(s.MapId).FirstOrDefault(m => m.Item2 == code && m.Item4 == 3);
        return boss.Item2 == code &&
            (!s.KilledByMap.TryGetValue(s.MapId, out var dead) || !dead.Contains(boss.Item1));
    }
}

public sealed partial class SiroccoRun
{
    // One paid raid instance. Keep retries of the same client sequence
    // idempotent without imposing an artificial "one success per raid" cap.
    internal readonly HashSet<(int Character, uint Dungeon, uint Quest, ushort Sequence)> TrialEvents = new();
}

public sealed partial class CharStore
{
    internal CharRow? SaveTrialEvent(CharRow row, uint quest)
    {
        if (!SiroccoTrials.Handles(quest) || row.Level < 100 ||
            !QuestCatalog.RequirementsMet(row, SiroccoTrials.Parent) ||
            !QuestCatalog.CharacterEligible(row, quest)) return null;
        var active = GetAcceptedQuests(row);
        var done = GetCompletedQuests(row);
        if (!active.Contains(SiroccoTrials.Parent) || !active.Contains(quest) ||
            done.Contains(quest) || done.Contains(SiroccoTrials.Parent) ||
            EpicQuests.ParentOf(quest) != SiroccoTrials.Parent ||
            !EpicQuests.CanUseStep(quest, active, done)) return null;
        int left = (int)SiroccoTrials.Remaining(row, quest);
        if (left == 0) return row;
        var root = JsonNode.Parse(row.StateJson)!.AsObject();
        root["quest_clear_counts"] ??= new JsonObject();
        root["quest_clear_counts"]![quest.ToString()] = SiroccoTrials.Needed(quest) - left + 1;
        return CommitCharacterState(row, root.ToJsonString());
    }
}

public sealed partial class GameServer
{
    // Called from the existing C33 quest-trigger path, never C39/C46.
    private async Task HandleTrialEventAsync(Stream stream, GameSession s, ushort quest, byte[] body)
    {
        if (!CurrentPlayer(s) || !SiroccoTrials.InScene(s, quest) ||
            body[4] != 0 || body[5] != 0 || (body.Length == 7 && body[6] != 0))
        {
            await SendAsync(stream,s,1,33,Packets.Fail(7),"trial-scene-rejected33");
            return;
        }
        var key = (s.Selected!.Id, s.DungeonId, (uint)quest, s.TrialSequence);
        var events = s.Sirocco!.TrialEvents;
        if (!events.Contains(key))
        {
            var updated = _store.SaveTrialEvent(s.Selected, quest);
            if (updated == null)
            {
                await SendAsync(stream,s,1,33,Packets.Fail(7),"trial-not-saved33");
                return;
            }
            ApplyTicketRow(s, updated);
            events.Add(key);
        }
        uint remaining = SiroccoTrials.Remaining(s.Selected, quest);
        var ack = new List<byte> { 1 };
        Wire.PutU16(ack, quest);
        Wire.PutU32(ack, remaining);
        await SendAsync(stream,s,1,33,ack.ToArray(),"trial-event33");
        if (remaining == 0 && s.AcceptedQuests.Contains(quest))
        {
            // Zero-item/zero-EXP subquests only. A failed second write
            // leaves zero remaining for retry via the normal hand-in path.
            var before=s.Selected;
            var step = _store.FinishRegularQuest(before, quest, ushort.MaxValue);
            if (step != null)
            {
                ApplyTicketRow(s, step.Row);
                await SendQuestInventoryChangesAsync(stream,s,before,step.Row);
                await NotifyTrialReceiptAsync(stream,s,before,step.Row,quest);
                await SendAsync(stream,s,0,342,QuestCatalog.Completed(step.Row),"trial-step342",compressed:true);
                await SendAsync(stream,s,0,21,Packets.QuestList(step.Row.Level,QuestCatalog.Available(step.Row,Activities)),"trial-step21");
            }
        }
        await SendAsync(stream,s,0,561,Packets.ActiveQuestList(
            QuestCatalog.EffectiveAccepted(s.Selected,s.AcceptedQuests),s.Selected),"trial-active561");
    }
}
