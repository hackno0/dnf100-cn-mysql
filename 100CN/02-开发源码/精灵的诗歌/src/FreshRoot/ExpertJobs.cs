#nullable enable
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json.Nodes;

namespace FreshRoot;

// CN100 list/expertjob.lst and the four [connect quest list] entries.
// Quest category 20 is independent of the character's advancement stage.
internal static partial class ExpertJobs
{
    internal sealed record Path(byte Id, int Skill, uint[] Quests, int Material, int Tool, int Recipe);
    internal static readonly Path[] Paths =
    [
        new(1, 191, [2702, 11007, 11019, 11009], 3227, 2600482, 10015129),
        new(2, 193, [2708, 11013, 11014, 11015], 2610024, 2600463, 2600149),
        new(3, 194, [2710, 10020, 10021], 0, 0, 0),
        new(4, 192, [2712, 11016, 11017, 11018], 2610042, 2600474, 2600083)
    ];

    private static readonly Dictionary<uint,Path> ByQuest = Paths.SelectMany(p =>
        p.Quests.Select(q => (q,p))).ToDictionary(k => k.q, k => k.p);
    internal static Path? Route(uint quest) => ByQuest.GetValueOrDefault(quest);
    internal static bool IsSkill(int id) => id is >= 191 and <= 194;
    internal static bool IsTool(long id) => Tools.ContainsKey(id);
    internal static bool IsRecipe(long id) => id > 0 && id <= int.MaxValue &&
        (Recipes.ContainsKey((int)id) || SpecialRecipes.Contains(id) || AutoEnchant.Any(r => r.Recipe == id));
    internal static readonly int[] DurabilityCaps = [300,300,300,300,300,300,300,400,500,600,700];
    internal static readonly int[] RepairPrices = [10000,15000,20000,25000,30000,40000,50000,50000,50000,60000,60000];
    internal static readonly int[] UpgradePrices = [0,30000,50000,100000,150000,200000,250000,300000,400000,500000,600000];
    // disjointer.exj [disjoint result] base rows by machine rank and rarity.
    // Ranks 7 through 11 share identical base coefficients.
    private static readonly decimal[,] MachineRates = {
        {0.72m,0.99m,0.05m,1.20m,1.35m,0.54m,1.08m,1.35m},
        {0.81m,1.08m,0.05m,1.30m,1.44m,0.59m,1.17m,1.44m},
        {0.99m,1.26m,0.06m,1.39m,1.53m,0.63m,1.26m,1.53m},
        {1.08m,1.35m,0.06m,1.48m,1.62m,0.68m,1.35m,1.62m},
        {1.17m,1.44m,0.07m,1.57m,1.71m,0.72m,1.44m,1.71m},
        {1.26m,1.53m,0.07m,1.62m,1.80m,0.77m,1.53m,1.80m},
        {1.35m,1.62m,0.07m,1.67m,1.80m,0.81m,1.62m,1.80m}
    };

    internal static (uint Product, uint Count, int Exp) Recover(long item, long tool, int machine)
    {
        int rarity = EquipmentMetadata.Rarity(item);
        if (rarity is < 0 or > 7 || EquipmentMetadata.WornSlot(item) < 0) return default;
        int price = EquipmentMetadata.Price(item);
        if (price <= 0) price = Math.Max(0, EquipmentMetadata.SellPrice(item));
        uint product = 3037;
        decimal rate;
        int min = 0, max = 1;
        if (tool != 0)
        {
            if (!Tools.TryGetValue(tool, out var def) ||
                !Extraction.TryGetValue(((int)tool, rarity), out var value)) return default;
            (product,rate) = value;
            (min,max) = (def.MinExp,def.MaxExp);
        }
        else
        {
            if (machine is < 1 or > 11) return default;
            rate = MachineRates[Math.Min(machine, 7) - 1,rarity];
        }
        // Local estimate using [base const] and the per-item multiplier.
        uint count = (uint)Math.Max(1m, decimal.Floor(price * rate / 150m));
        return (product, count, Random.Shared.Next(min, max + 1));
    }
    internal static bool IsFinal(uint quest) => Route(quest)?.Quests[^1] == quest;
    internal static bool IsStart(uint quest) => Route(quest)?.Quests[0] == quest;

    internal static byte Current(CharRow row)
    {
        if (!row.StateJson.Contains("\"expert_job\"", StringComparison.Ordinal)) return 0;
        int id = JsonNode.Parse(row.StateJson)?["expert_job"]?["id"]?.GetValue<int>() ?? 0;
        return id is >= 1 and <= 4 ? (byte)id : (byte)0;
    }

    internal static JsonObject? State(CharRow? row) =>
        row != null && row.StateJson.Contains("\"expert_job\"", StringComparison.Ordinal)
            ? JsonNode.Parse(row.StateJson)?["expert_job"] as JsonObject : null;

    internal static bool CanExtract(CharRow row, long item) =>
        Tools.TryGetValue(item, out var tool) && row.Level >= tool.MinLevel &&
        Current(row) == tool.Job && (State(row)?["level"]?.GetValue<int>() ?? 0) >= tool.Rank;

    // Both scene templates have a four-byte name and fourteen appearance rows.
    // Write before name, aura and pet insertions shift this fixed part of N2.
    internal static void WriteScene(byte[] template, CharRow? row)
    {
        const int expert = 151 + 4 + 6 + 14 * 25 + 66;
        var job = State(row);
        template[expert] = (byte)(job?["id"]?.GetValue<int>() ?? 0);
        BitConverter.GetBytes(job?["exp"]?.GetValue<int>() ?? 0).CopyTo(template, expert + 1);
    }

    internal static byte[] Details(CharRow? row)
    {
        var job = State(row);
        byte id = (byte)(job?["id"]?.GetValue<int>() ?? 0);
        var body = new List<byte> { (byte)(job?["giveups"]?.GetValue<int>() ?? 0), id };
        if (id is 1 or 2 or 4)
        {
            var recipes = (job?["recipes"] as JsonArray)?.Select(a => a!.GetValue<int>())
                .Distinct().Order().ToArray() ?? [];
            body.Add(checked((byte)recipes.Length));
            foreach (var recipe in recipes) Wire.PutU32(body, (uint)recipe);
            if (id == 1) body.Add(0); // extra card categories
        }
        if (id is 1 or 3)
        {
            Wire.PutU32(body, (uint)(job?["machine_level"]?.GetValue<int>() ?? 1));
            Wire.PutU32(body, (uint)(job?["durability"]?.GetValue<int>() ?? 0));
        }
        return body.ToArray();
    }

    internal static bool Eligible(CharRow row, uint quest)
    {
        var route = Route(quest);
        if (route == null || row.Level < 20) return false;
        byte current = Current(row);
        return route.Quests[0] == quest ? current == 0 : current == route.Id;
    }

    internal static int[]? Cost(uint quest)
    {
        var route = Route(quest);
        if (route == null) return null;
        if (route.Quests[0] == quest) return [3037,100];
        if (route.Material != 0 && route.Quests[2] == quest) return [route.Material,1];
        return null;
    }

    internal static uint Remaining(CharRow row, uint quest)
    {
        if (!Eligible(row, quest)) return 1;
        if (Cost(quest) is {} cost)
            return QuestCollectionDrops.Held(row, cost[0]) >= cost[1] ? 0u : 1u;
        if (IsFinal(quest))
            return JsonNode.Parse(row.StateJson)?["expert_job"]?["practice"]?.GetValue<uint>() == quest ? 0u : 1u;
        return NpcQuests.Handles(quest) ? NpcQuests.Remaining(row, quest) : 1u;
    }

    internal static void Grant(JsonObject root, Path job)
    {
        root["expert_job"] = new JsonObject {
            ["id"] = (int)job.Id, ["exp"] = 0, ["level"] = 1,
            ["durability"] = job.Id is 1 or 3 ? 300 : 0,
            ["machine_level"] = job.Id is 1 or 3 ? 1 : 0,
            ["giveups"] = root["expert_job"]?["giveups"]?.GetValue<int>() ?? 0,
            ["recipes"] = job.Recipe != 0 ? new JsonArray(job.Recipe) : new JsonArray()
        };
    }

    internal static void LearnSkill(CharRow row, Path job, Dictionary<int,(int Level,int Slot)> skills)
    {
        var def = SkillBranches.Get(row.Job, job.Skill, CharStore.GetGrowType(row));
        int slot = skills.TryGetValue(job.Skill, out var old) ? old.Slot :
            SkillCatalog.AllocateSlot(skills.Values.Select(s => s.Slot).ToHashSet(), def?.Active ?? true);
        skills[job.Skill] = (1, slot);
    }

    // Thresholds and level limits in character/expertjob/*.exj and expertjob.etc.
    private static readonly int[] Exp = [20,133,246,359,472,585,698,811,939,1067,1195];
    private static readonly int[] Limits = [20,20,30,30,40,40,50,50,60,60,70];
    private static int RankLimit(int level) => Math.Max(1,Limits.Count(min => level >= min));
    private static int RankFor(int exp,int limit) => Math.Min(limit,1+Exp.Count(threshold => exp >= threshold));

    // alchemist.exj and doll_controller.exj, [compound rate]. Each craft
    // uses the rank reached by the previous one. The batch still commits once.
    internal static int ProductionExperience(Formula rule,int count,int level,int rank,int previous)
    {
        int limit=RankLimit(level);
        int exp=previous;
        for (int i=0;i<count && exp<Exp[limit-1];i++)
        {
            int current=Math.Max(rank,RankFor(exp,limit));
            int gain;
            if (rule.Job==1) gain=Random.Shared.Next(2);
            else if (rule.Rank==current) gain=rule.Job==4 ? Random.Shared.Next(2,5) : Random.Shared.Next(1,3);
            else if (rule.Rank==current-1) gain=Random.Shared.Next(2);
            else break;
            exp=Math.Min(Exp[limit-1],exp+gain);
        }
        return exp-previous;
    }

    // Reaching a character level threshold can release an already earned
    // profession rank. It does not grant XP, restore durability or buy a
    // disassembler upgrade. Retain existing ranks and non-automatic recipes.
    internal static bool RefreshRank(JsonObject root,int level)
    {
        if (root["expert_job"] is not JsonObject state ||
            state["id"] is not JsonValue identity || !identity.TryGetValue<int>(out int id) ||
            id is <1 or >4 || level < Limits[0] ||
            state["level"] is not JsonValue saved || !saved.TryGetValue<int>(out int oldRank) ||
            oldRank is <1 or >11 || state["exp"] is not JsonValue points ||
            !points.TryGetValue<int>(out int exp) || exp < 0 || exp > Exp[^1]) return false;
        int rank=RankFor(exp,RankLimit(level));
        if (rank<oldRank) return false;
        bool changed=oldRank!=rank;
        if (changed) state["level"]=rank;
        if (id==1 && (state["machine_level"]?.GetValue<int>() ?? 0)<rank)
        {
            state["machine_level"]=rank;
            changed=true;
        }
        if (state["recipes"] is JsonArray learned)
        {
            void GrantRecipe(int recipe)
            {
                if (recipe<=0 || learned.Count>=byte.MaxValue ||
                    learned.Any(x=>x is not JsonValue v || !v.TryGetValue<int>(out int n) || n==recipe)) return;
                learned.Add(recipe);
                changed=true;
            }
            if (id==1)
            {
                foreach (var pair in AutoEnchant)
                    if (rank>=pair.Rank) GrantRecipe(pair.Recipe);
            }
            else if (id is 2 or 4) GrantRecipe(Paths.Single(p=>p.Id==id).Recipe);
        }
        return changed;
    }

    internal static void Progress(JsonObject root, CharRow row, int gain, bool practice)
    {
        if (root["expert_job"] is not JsonObject state) return;
        var job = Paths.SingleOrDefault(p => p.Id == Current(row));
        if (job == null) return;
        int limit = RankLimit(row.Level);
        int previous = state["exp"]?.GetValue<int>() ?? 0;
        int exp = Math.Max(previous, (int)Math.Min(Exp[limit - 1], (long)previous + Math.Max(0,gain)));
        state["exp"] = exp;
        RefreshRank(root,row.Level);
        if (practice && CharStore.GetAcceptedQuests(row).Contains(job.Quests[^1]))
            state["practice"] = job.Quests[^1];
    }
}
