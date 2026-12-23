#nullable enable
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json.Nodes;

namespace FreshRoot;

public sealed partial class CharStore
{
    internal CharRow? LearnRecipe(CharRow row, ushort slot, uint recipe)
    {
        if (recipe > int.MaxValue || !ExpertJobs.FormulaFor((int)recipe, out var formula) ||
            ExpertJobs.Current(row) != formula.Job) return null;
        var root = JsonNode.Parse(row.StateJson)!.AsObject();
        if (root["expert_job"] is not JsonObject job || job["recipes"] is not JsonArray learned ||
            learned.Count >= byte.MaxValue || learned.Any(id => id!.GetValue<int>() == recipe) ||
            (job["level"]?.GetValue<int>() ?? 0) < formula.Rank) return null;
        var inv = GetInventory(row);
        if (LockedForCraft(root,slot) || !AllowedBagPosition(row,recipe,slot) ||
            inv.Count(i => i.Slot == slot) != 1 || !ConsumeCraft(inv,slot,recipe,1)) return null;
        if (!inv.Any(i=>i.Slot==slot) && !ClearBagPosition(root,row,slot,false)) return null;
        learned.Add((int)recipe);
        string? state=WriteReceivedItems(row,root.ToJsonString(),inv);
        return state==null ? null : CommitCharacterState(row,state);
    }

    internal sealed record ExpertProduct(CharRow Row, int Item, int Quantity, int Successes, int Failed, int Gain);
    internal ExpertProduct? ProduceExpertItem(CharRow row, int recipe, int count, ushort catalyst)
    {
        if (count is < 1 or > 999 || catalyst != ushort.MaxValue ||
            !ExpertJobs.FormulaFor(recipe,out var rule) || ExpertJobs.Current(row) != rule.Job)
            return null;
        var job = ExpertJobs.State(row);
        if (job?["recipes"] is not JsonArray learned || !learned.Any(id => id!.GetValue<int>() == recipe)) return null;
        int rank = job["level"]?.GetValue<int>() ?? 0;
        if (rank < 1 || rule.Rank > rank) return null;
        var inv = GetInventory(row);
        int gold = GetGold(row);
        if (rank>11 || inv.Select(i=>i.Slot).Distinct().Count()!=inv.Count ||
            rule.Product<=0 || rule.Count<1 || rule.Count>int.MaxValue/count) return null;
        var costs = (int[])rule.Inputs.Clone();
        for (int i=1; i<costs.Length; i+=2)
        {
            if (costs[i] <= 0 || costs[i] > int.MaxValue/count) return null;
            costs[i] *= count;
        }
        if (!ConsumeQuestItems(row,inv,costs,ref gold)) return null;
        // Only learned formulas of this rank or lower are used here. At these
        // ranks [compound rate] is 100%; above-rank attempts need their own rules.
        int oldExp=job["exp"]?.GetValue<int>() ?? 0;
        if (oldExp<0) return null;
        int gain=ExpertJobs.ProductionExperience(rule,count,row.Level,rank,oldExp);
        var paid=JsonNode.Parse(row.StateJson)!.AsObject();
        foreach (var old in GetInventory(row))
            if (!inv.Any(i=>i.Slot==old.Slot) && !ClearBagPosition(paid,row,old.Slot,false)) return null;
        string state=paid.ToJsonString();
        int amount = checked(count * rule.Count);
        if (!AddQuestItems(row,inv,[(rule.Product,amount)],ref state)) return null;
        var root = JsonNode.Parse(state)!.AsObject();
        ExpertJobs.Progress(root, row, gain, rule.Job is 2 or 4);
        int actual = root["expert_job"]!["exp"]!.GetValue<int>() - oldExp;
        var saved = CommitCharacterState(row, WithGold(root.ToJsonString(),gold));
        return saved == null ? null : new(saved,rule.Product,amount,count,0,actual);
    }


    // C593 with two bag items is the player's own enchant service. The
    // selected card is base-stage; the equipment may already be enchanted.
    internal (CharRow? Row,uint Card) EnchantBagEquipment(CharRow row,int recipe,ushort a,ushort b)
    {
        if (a==b || ExpertJobs.Current(row)!=1 ||
            !EnchantCards.Formulas.TryGetValue(recipe,out var formula)) return default;
        var root=JsonNode.Parse(row.StateJson)!.AsObject();
        if (root["expert_job"] is not JsonObject job || job["recipes"] is not JsonArray learned ||
            !learned.Any(r=>r!.GetValue<int>()==recipe)) return default;
        int rank=job["level"]?.GetValue<int>()??0;
        int durability=job["durability"]?.GetValue<int>()??0;
        // Keep both inputs when a lower-rank attempt has a failure branch
        // whose return/consumption policy is not present in the recipe.
        if (rank<formula.Learn || rank<formula.Guaranteed || rank>EnchantCards.Experience.Length ||
            durability<1 || LockedForCraft(root,a) || LockedForCraft(root,b)) return default;

        var inv=GetInventory(row);
        if (inv.Select(i=>i.Slot).Distinct().Count()!=inv.Count ||
            !inv.Any(i=>i.Slot==a) || !inv.Any(i=>i.Slot==b)) return default;
        var card=inv.First(i=>i.Slot==a);
        var target=inv.First(i=>i.Slot==b);
        if (EnchantCards.Items.ContainsKey(target.ItemId)) (card,target)=(target,card);
        if (!EnchantCards.Items.TryGetValue(card.ItemId,out var rule) || rule.Recipe!=recipe ||
            rule.Slots==0 || card.Count<1 || target.Count!=1 ||
            target.Slot<9 || target.Slot>40+GetExpansionExtraSlots(row)) return default;
        // Earlier builds classified some cards as materials or consumables.
        int extra=GetExpansionExtraSlots(row);
        if (!AllowedBagPosition(row,card.ItemId,card.Slot) && !(card.Slot is >=3 and <=8 ||
            card.Slot>=65 && card.Slot<=96+extra || card.Slot>=121 && card.Slot<=152+extra)) return default;
        int part=EquipmentMetadata.WornSlot(target.ItemId);
        if (part is <11 or >23 || (rule.Slots & (1<<part))==0 || !WeaponCraftCN.AllowEnchant(target.ItemId)) return default;
        var previous=GetCraftState(row).GetValueOrDefault(target.Slot)??new CraftState(target.ItemId);
        if (previous.Item!=target.ItemId || previous.EnchantStage!=0 && previous.EnchantCard==0 ||
            previous.Type>=128 || previous.GrowthUntil!=0) return default;
        if (!ConsumeCraft(inv,card.Slot,card.ItemId,1)) return default;
        int gold=GetGold(row);
        if (!ConsumeQuestItems(row,inv,formula.Costs,ref gold) || gold!=GetGold(row)) return default;
        foreach (var old in GetInventory(row))
            if (!inv.Any(i=>i.Slot==old.Slot) && !ClearBagPosition(root,row,old.Slot,false)) return default;

        // Applying another card replaces its enchant and clears that old
        // enchant's upgrade stage. All other instance fields remain intact.
        if ((root["equipment_craft"]??=new JsonObject()) is not JsonObject records) return default;
        string key=target.Slot.ToString();
        if (records[key] is JsonObject gear)
        {
            gear[nameof(CraftState.EnchantCard)]=(uint)card.ItemId;
            gear[nameof(CraftState.EnchantStage)]=0;
        }
        else records[key]=System.Text.Json.JsonSerializer.SerializeToNode(
            previous with { EnchantCard=(uint)card.ItemId, EnchantStage=0 });
        job["durability"]=durability-1;
        var exp=EnchantCards.Experience[rank-1];
        // 11009 asks for a successful enchant, with no card or part restriction.
        ExpertJobs.Progress(root,row,Random.Shared.Next(exp.From,exp.To+1),true);
        string? state=WriteReceivedItems(row,root.ToJsonString(),inv);
        if (state==null) return default;
        var planned=row with {StateJson=state};
        var changed=GetCraftState(planned).GetValueOrDefault(target.Slot);
        if (changed==null || changed.Item!=target.ItemId || changed.EnchantCard!=card.ItemId ||
            changed.Upgrade!=previous.Upgrade || changed.Forge!=previous.Forge) return default;
        var saved=CommitCharacterState(row,state);
        return saved==null ? default : (saved,(uint)card.ItemId);
    }

    internal CharRow? ServiceExpertMachine(CharRow row, ushort op)
    {
        int id = ExpertJobs.Current(row);
        if (id is not (1 or 3)) return null;
        var root = JsonNode.Parse(row.StateJson)!.AsObject();
        if (root["expert_job"] is not JsonObject job) return null;
        int machine = job["machine_level"]?.GetValue<int>() ?? 0;
        int rank = job["level"]?.GetValue<int>() ?? 0;
        int uses = job["durability"]?.GetValue<int>() ?? 0;
        if (machine is < 1 or > 11 || machine > rank || uses < 0) return null;
        int price;
        int capacity = ExpertJobs.DurabilityCaps[machine-1];
        if (op == 240)
        {
            if (id != 3 || machine >= rank || machine >= 11) return null;
            price = ExpertJobs.UpgradePrices[machine];
            capacity = ExpertJobs.DurabilityCaps[machine];
            job["machine_level"] = machine+1;
        }
        else if (op == 236)
        {
            if (uses >= capacity) return null;
            price = ExpertJobs.RepairPrices[machine-1];
        }
        else if (op == 603)
        {
            if (id != 3 || row.Level < 80 || uses >= capacity) return null;
            var inv = GetInventory(row);
            int unused = GetGold(row);
            if (!ConsumeQuestItems(row,inv,[2610045,1],ref unused)) return null;
            job["durability"] = capacity;
            return CommitCharacterState(row,WithInventory(root.ToJsonString(),inv));
        }
        else return null;
        int gold = GetGold(row);
        if (gold < price) return null;
        job["durability"] = capacity;
        return CommitCharacterState(row,WithGold(root.ToJsonString(),gold-price));
    }

    // [giveup delete item] names the three starter extractors. The same
    // items are craftable. Track the actual tutorial grant, never an ID scan.
    const string LessonToolSlot = "lesson_tool_slot";
    private static void TrackLessonTool(JsonObject job,JsonArray before,List<(int Slot,long ItemId,long Count)> after)
    {
        if (job[LessonToolSlot] is not JsonValue tag || !tag.TryGetValue<int>(out int slot) ||
            job["id"] is not JsonValue id || !id.TryGetValue<int>(out int profession)) return;
        int tool=ExpertJobs.Paths.FirstOrDefault(p=>p.Id==profession)?.Tool??0;
        if (tool==0 || after.Any(i=>i.Slot==slot && i.ItemId==tool && i.Count==1)) return;

        // Only an unambiguous, one-for-one relocation keeps the receipt.
        // Consumption, sale or removal must not tag a later replacement.
        job.Remove(LessonToolSlot);
        var old=new HashSet<int>();
        foreach (var line in before)
            if (line is JsonArray a && a.Count>=3 &&
                a[1] is JsonValue code && code.TryGetValue<long>(out long value) && value==tool &&
                a[0] is JsonValue key && key.TryGetValue<int>(out int position) &&
                a[2] is JsonValue qty && qty.TryGetValue<long>(out long count) && count==1)
                old.Add(position);
        if (!old.Contains(slot)) return;
        var current=after.Where(i=>i.ItemId==tool && i.Count==1).Select(i=>i.Slot).ToArray();
        if (current.Length!=old.Count) return;
        var to=current.Where(n=>!old.Contains(n)).ToArray();
        if (to.Length==1) job[LessonToolSlot]=to[0];
    }

    // C239 is the explicit NPC give-up action. Only the four CN100 route
    // histories and the learned profession are reset. Unrelated quests stay put.
    internal CharRow? GiveUpExpertJob(CharRow row)
    {
        int id = ExpertJobs.Current(row);
        var job = ExpertJobs.Paths.SingleOrDefault(p => p.Id == id);
        var root = JsonNode.Parse(row.StateJson)!.AsObject();
        if (job == null || root["expert_job"] is not JsonObject prior) return null;
        int changes = prior["giveups"]?.GetValue<int>() ?? 0;
        if (changes is < 0 or >= 255) return null;
        int price = changes switch { 0 => 1000, 1 => 10000, 2 => 100000, _ => 1000000 };
        int gold = GetGold(row);
        if (gold < price) return null;
        var skills = GetSkills(row);
        skills.Remove(job.Skill);
        var active = GetAcceptedQuests(row);
        var complete = GetCompletedQuests(row);
        List<(int Slot,long ItemId,long Count)>? remaining=null;
        if (job.Tool!=0 && complete.Contains(job.Quests[1]) &&
            prior[LessonToolSlot] is JsonValue tag && tag.TryGetValue<int>(out int slot) &&
            GetInventory(row).Any(i=>i.Slot==slot && i.ItemId==job.Tool && i.Count==1))
        {
            var paid=PrepareBagRemoval(row,[(0u,slot,job.Tool,1L)],out remaining);
            if (paid==null) return null;
            root=paid;
        }
        active.RemoveAll(q => ExpertJobs.Route(q) != null);
        complete.RemoveAll(q => ExpertJobs.Route(q) != null);
        foreach (uint q in ExpertJobs.Paths.SelectMany(p => p.Quests))
            (root["npc_quest_ready"] as JsonObject)?.Remove(q.ToString());
        root["expert_job"] = new JsonObject { ["id"]=0, ["giveups"]=changes+1 };
        string state = WithSkillsAndSpSpent(root.ToJsonString(),skills,GetSpSpent(row));
        if (remaining!=null) state=WithInventory(state,remaining);
        state = WithCompletedQuests(WithAcceptedQuests(state,active),complete);
        return CommitCharacterState(row,WithGold(state,gold-price));
    }
}
