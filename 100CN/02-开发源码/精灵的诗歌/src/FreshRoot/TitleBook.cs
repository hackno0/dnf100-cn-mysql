#nullable enable annotations
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json.Nodes;

namespace FreshRoot;

// FIX-0011. The collection slot and the quest must agree on the exact title.
// Possession and equipment are inspected again at hand-in. Only actions that
// cannot be reconstructed from a snapshot have a durable counter.
internal static partial class TitleBook
{
    private sealed record Rule(int MinLevel, uint Reward, int Count = 0, int Awakening = 0,
        int[]? Items = null, (int Slot, int Grade, int Level)[]? Worn = null, int Avatars = 0, int Pets = 0);

    private static readonly Dictionary<uint, Rule> Rules = new()
    {
        [6532] = new(10, 26648, Count: 10000),
        [6533] = new(10, 26649, Count: 500),
        [6534] = new(10, 26650, Count: 1),
        [6535] = new(10, 26651, Count: 1),
        [6536] = new(10, 26652, Count: 1),
        [6537] = new(10, 26653, Count: 100),
        [6539] = new(10, 26654, Count: 1),
        [6540] = new(10, 26655, Count: 50),
        [6541] = new(10, 26656, Count: 10),
        [6542] = new(10, 26657, Count: 100),
        [6543] = new(10, 26658, Count: 100),
        [6544] = new(10, 26659, Count: 100),
        [6565] = new(10, 26673, Worn: [(11, 2, 1), (13, 2, 1), (12, 2, 1), (15, 2, 1), (16, 2, 1), (14, 2, 1), (21, 2, 1), (22, 2, 1), (23, 2, 1)]),
        [6566] = new(10, 26674, Worn: [(11, 2, 50), (13, 2, 50), (12, 2, 50), (15, 2, 50), (16, 2, 50), (14, 2, 50), (21, 2, 50), (22, 2, 50), (23, 2, 50), (18, 2, 50), (19, 2, 50)]),
        [6567] = new(10, 26675, Worn: [(11, 3, 55)]),
        [6568] = new(10, 26676, Worn: [(21, 3, 50), (22, 3, 50), (23, 3, 50)]),
        [6569] = new(10, 26677, Count: 100),
        [6570] = new(10, 26678, Count: 300),
        [6571] = new(10, 26679, Count: 300),
        [6572] = new(10, 26680, Count: 300),
        [6573] = new(10, 26681, Count: 150),
        [6574] = new(10, 26682, Count: 100),
        [6575] = new(10, 26683, Count: 1000),
        [6576] = new(10, 26684, Count: 1000),
        [6577] = new(10, 26685, Count: 5),
        [6578] = new(10, 26686, Count: 500),
        [6579] = new(10, 26687, Count: 500),
        [6580] = new(10, 26688, Items: [7463, 1000, 7464, 1000]),
        [6581] = new(10, 26689, Avatars: 30),
        [6582] = new(10, 26690),
        [6583] = new(10, 26691, Pets: 5),
        [6584] = new(10, 26692, Count: 10),
        [6585] = new(10, 26693, Items: [3033, 5000, 3034, 5000, 3035, 5000, 3036, 5000, 3262, 5000]),
        [6586] = new(10, 26694, Items: [3243, 200]),
        [6587] = new(10, 26695, Items: [3244, 50]),
        [6588] = new(10, 26697, Items: [10158124, 20]),
        [6589] = new(10, 26698, Count: 20),
        [6590] = new(10, 26699, Count: 30),
        [6591] = new(10, 26700, Count: 1),
        [6592] = new(35, 26701, Count: 5),
        [6593] = new(35, 26702, Count: 30),
        [6594] = new(35, 26703, Count: 30),
        [6595] = new(10, 26704, Count: 1),
        [6597] = new(10, 26706, Count: 500),
        [6598] = new(10, 26707, Count: 100),
        [6761] = new(50, 100331608, Awakening: 1),
        [6762] = new(75, 100331607, Awakening: 2),
        [7003] = new(95, 100331740, Count: 30),
        [7004] = new(95, 100331741, Count: 5),
        [7005] = new(95, 100331742, Count: 10),
        [7006] = new(95, 100331743, Count: 100),
        [7007] = new(95, 100331744, Count: 100),
        [7008] = new(95, 100331745, Count: 1),
        [8919] = new(90, 100331805, Count: 30),
        [8920] = new(95, 100331806, Count: 30),
        [8921] = new(95, 100331807, Count: 1),
        [8922] = new(90, 100331808, Count: 1),
        [8923] = new(95, 100331809, Count: 10),
        [8924] = new(95, 100331810, Count: 1),
        [8728] = new(100, 100331922, Count: 30),
        [8729] = new(100, 100331923, Count: 15),
        [8730] = new(100, 100331924, Count: 15),
        [8731] = new(100, 100331925, Count: 10),
        [8732] = new(100, 100331926, Count: 10),
        [8733] = new(100, 100331927, Count: 1),
        // FIX-0011. Abaddon stages 1 to 5 require a win in the matching dungeon.
        [7012] = new(10, 100331875, Count: 1),
        [7013] = new(10, 100331876, Count: 1),
        [7014] = new(10, 100331877, Count: 1),
        [7015] = new(10, 100331878, Count: 1),
        [7016] = new(10, 100331879, Count: 1),
        // FIX-0011. GraveTower already records each tenth floor in the successful floor transaction.
        [7017] = new(10, 400330336, Count: 1),
        [7018] = new(10, 400330337, Count: 1),
        [7019] = new(10, 400330338, Count: 1),
        [7020] = new(10, 400330339, Count: 1),
        [7021] = new(10, 400330340, Count: 1),
        [7022] = new(10, 400330341, Count: 1),
        [7023] = new(10, 400330342, Count: 1),
        [7024] = new(10, 400330343, Count: 1),
        [7025] = new(10, 400330344, Count: 1),
        [7026] = new(10, 400330335, Count: 1),
        [7028] = new(100, 100332211, Count: 5),
        [7029] = new(100, 100332212, Count: 5),
        [7030] = new(100, 100332213, Count: 30),
        [7031] = new(100, 100332214, Count: 5),
        [7032] = new(100, 100332215, Count: 100),
        [7033] = new(100, 100332216, Count: 1),
    };

    internal static bool Handles(uint id) => Rules.ContainsKey(id) || History.ContainsKey(id);

    internal static bool CorrectReward(uint id, List<(long Item, long Count)> items)
    {
        uint expected = Rules.TryGetValue(id,out var rule) ? rule.Reward :
            History.TryGetValue(id,out var original) ? original.Reward : 0u;
        return expected != 0 && items.Count == 1 && items[0].Item == expected && items[0].Count == 1 &&
            QuestRewards.IsEquipment(expected) && EquipmentMetadata.WornSlot(expected) == 17;
    }

    private static int Recorded(JsonObject state, uint id)
    {
        if (state["title_actions"] is JsonObject actions && actions[id.ToString()] is JsonValue value &&
            value.TryGetValue<int>(out int total)) return Math.Max(0, total);
        return 0;
    }

    internal static bool Advance(CharRow row, JsonObject state, uint id, int units=1)
    {
        if (units<=0) return false;
        if (!Rules.TryGetValue(id, out var goal) || goal.Count <= 0 || row.Level < goal.MinLevel ||
            CharStore.GetCompletedQuests(row).Contains(id)) return false;
        int total = Recorded(state, id);
        if (total >= goal.Count) return false;
        if (state["title_actions"] == null) state["title_actions"] = new JsonObject();
        if (state["title_actions"] is not JsonObject actions) return false;
        actions[id.ToString()] = total + Math.Min(units,goal.Count-total);
        return true;
    }

    // Kiri and portable machines share this transition. Amplification
    // already records 6590 in SaveUpgrade and does not pass through here.
    // Exact use-item lists in titlebook_1_specific13/14. Do not count crafting, trading or selling.
    internal static uint Puppet(long item) => item switch
    {
        2600263 or 2600262 or 2600261 or 2600258 or 2600047 or 2600037 or 2600264 or
        2600259 or 2600154 or 2600049 or 2600048 or 2600045 or 2600044 or 2600029 or
        2600031 or 2600050 or 2600579 or 10015719 or 10015721 => 6543,
        2600265 or 2600260 or 2600053 or 2600052 or 2600041 or 2600036 or 2600035 or
        2600034 or 2600032 or 2600033 or 2600030 or 2600040 or 2600039 or 2600038 or
        2600046 or 2600043 or 2600042 or 2600051 or 2600578 or 2600580 or 2600581 or
        2600582 or 10015720 or 10015717 => 6544,
        _ => 0
    };

    internal static void Reinforced(CharRow row, JsonObject root, uint item, int prior, int current)
    {
        if (current<=prior || current<10) return;
        if (EquipmentMetadata.Rarity(item) is 2 or 3 or 4 or 6 or 7)
            Advance(row,root,6590);
        if (current>=15) Advance(row,root,6591);
    }

    internal static string Advance(CharRow row, string json, uint id)
    {
        var state = JsonNode.Parse(json)!.AsObject();
        return Advance(row, state, id) ? state.ToJsonString() : json;
    }

    private static uint MissingWornClones(CharRow row)
    {
        var worn=CharStore.GetWornAvatars(row);
        long now=DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        uint missing=0;
        for(int slot=0;slot<8;slot++)
        {
            var pieces=worn.Where(a=>a.Slot==slot).ToArray();
            if(pieces.Length!=1) { missing++; continue; }
            var piece=pieces[0];
            if(!WornClones.Contains(piece.ItemId) || piece.Period is <1 or >3 ||
                Packets.AvatarExpiry(piece.Period,piece.PurchasedAt,now).AvatarValue==uint.MaxValue ||
                AvatarCraftCatalog.Find(row.Job,piece.ItemId) is not {Grade:3 or 4} entry ||
                entry.Part!=slot || CharStore.AvatarWornSlot(piece.ItemId)!=slot) missing++;
        }
        return missing;
    }

    internal static uint Remaining(CharRow row, uint id)
    {
        if (History.TryGetValue(id,out var original))
            return row.Level >= original.Minimum && CharStore.GetCompletedQuests(row).Contains(original.Prior) ? 0u : 1u;
        if (!Rules.TryGetValue(id, out var goal) || row.Level < goal.MinLevel) return 1;
        if (id==6582) return MissingWornClones(row);
        if (goal.Count > 0)
            return (uint)Math.Max(0, goal.Count - Recorded(JsonNode.Parse(row.StateJson)!.AsObject(), id));
        if (goal.Awakening > 0)
        {
            int stage = CharStore.GetGrowType(row) >> 4;
            return stage >= goal.Awakening && stage <= 3 ? 0u : 1u;
        }
        if (goal.Worn != null)
        {
            var worn = CharStore.GetEquipment(row);
            int absent = 0;
            foreach (var part in goal.Worn)
            {
                var pieces = worn.Where(p => p.EquipSlot == part.Slot).ToList();
                if (pieces.Count != 1) { absent++; continue; }
                uint item = pieces[0].ItemId;
                int rarity = EquipmentMetadata.Rarity(item);
                if (EquipmentMetadata.WornSlot(item) != part.Slot || rarity < part.Grade ||
                    rarity is 5 or > 7 || EquipmentMetadata.Level(item) < part.Level) absent++;
            }
            return (uint)absent;
        }
        if (goal.Items != null)
        {
            var bag = CharStore.GetInventory(row);
            int absent = 0;
            for (int i = 0; i < goal.Items.Length; i += 2)
            {
                int needed = goal.Items[i + 1];
                foreach (var piece in bag)
                    if (piece.ItemId == goal.Items[i] && piece.Count > 0)
                        needed -= (int)Math.Min(needed, piece.Count);
                absent += needed;
            }
            return (uint)absent;
        }
        if (goal.Avatars > 0)
        {
            long now = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
            bool Valid(long item, int period, long start) =>
                CharStore.AvatarWornSlot(item) >= 0 && period is >= 1 and <= 3 &&
                Packets.AvatarExpiry(period, start, now).AvatarValue != uint.MaxValue;
            int needed = goal.Avatars;
            foreach (var part in CharStore.GetAvatarInventory(row))
                if (part.Count > 0 && Valid(part.ItemId, part.Period, part.PurchasedAt))
                    needed -= (int)Math.Min(needed, part.Count);
            foreach (var part in CharStore.GetWornAvatars(row))
                if (needed > 0 && Valid(part.ItemId, part.Period, part.PurchasedAt) &&
                    part.Slot == CharStore.AvatarWornSlot(part.ItemId)) needed--;
            return (uint)needed;
        }
        if (goal.Pets > 0)
        {
            int owned = PetInventory.Read(row).Where(p => PetInventory.IsCreatureSlot(p.Slot) &&
                p.Serial != 0 && PetProgress.Definition(p.Item) is { Egg: false, Max: > 0 })
                .Select(p => p.Serial).Distinct().Count();
            return (uint)Math.Max(0, goal.Pets - owned);
        }
        return 1;
    }
}

public sealed partial class CharStore
{
    // Called only on the normal C39 enemy path after the room's duplicate,
    // friend, passive-object and scene-removal filters.
    internal CharRow? RecordFiendCounter(GameSession s)
    {
        if (s.Selected is not {} row || s.RaidTitles is not {} raid ||
            !GetAcceptedQuests(row).Contains(7006u) || !raid.FiendCounter(s)) return null;
        var state=JsonNode.Parse(row.StateJson)!.AsObject();
        if (!TitleBook.Advance(row,state,7006)) return null;
        var saved=CommitCharacterState(row,state.ToJsonString());
        if (saved!=null) raid.RememberCounter(s);
        return saved;
    }

    internal CharRow? RecordFiendTitleKill(GameSession s)
    {
        if (s.Selected is not { } row || s.RaidTitles?.FiendEnemy(s)!=true) return null;
        var state = JsonNode.Parse(row.StateJson)!.AsObject();
        return TitleBook.Advance(row,state,7007) ? CommitCharacterState(row,state.ToJsonString()) : null;
    }

    // The native score/custom-quest matcher sends a C33 for the qualified
    // quest. It sends no raw damage, combo total or multi-miss count.
    internal CharRow? RecordCombatTitle(CharRow row,ushort quest)
    {
        if (quest is <6533 or >6536 || !GetAcceptedQuests(row).Contains((uint)quest)) return null;
        string next=TitleBook.Advance(row,row.StateJson,quest);
        return next==row.StateJson ? null : CommitCharacterState(row,next);
    }

    internal CharRow? RecordTitleReturn(CharRow row)
    {
        if (row.Level < 70 || TotalSpForLevel(row.Level) <= 0 ||
            GetSpSpent(row) != PanelSp(row,row.Level)) return null;
        var state = JsonNode.Parse(row.StateJson)!.AsObject();
        return TitleBook.Advance(row, state, 6539) ? CommitCharacterState(row, state.ToJsonString()) : null;
    }
}
