using System;
using System.IO;
using System.Linq;
using System.Text.Json.Nodes;
using System.Threading.Tasks;

namespace FreshRoot;

public sealed partial class GameServer
{
    private static bool AtWeddingPriest(GameSession s) => s.Phase=="Town" && s.Town==39 && s.Area==0 &&
        Math.Abs((long)s.X-2306)<=150 && Math.Abs((long)s.Y-156)<=100;

    private static bool PriestRequest(GameSession s,byte[] body)
    {
        int at=7;
        return AtWeddingPriest(s) && body.Length==19 && body[0] is 2 or 3 &&
            NativeSocialText.Read(body,ref at,8,out var text) && at==body.Length &&
            text is "考验接取" or "考验交付";
    }

    private async Task SpeakToPriestAsync(Stream stream,GameSession s,string remote,byte[] body)
    {
        if (!CurrentPlayer(s) || !AtWeddingPriest(s) || s.Selected is not {} row) return;
        int at=7;
        if (!NativeSocialText.Read(body,ref at,8,out var text)) return;
        var completed=QuestCatalog.EffectiveCompleted(row);
        ushort id=(ushort)(completed.Contains(20737u) ? 20738 : 20737);
        if (completed.Contains(20738u))
        { await ActivityFeedbackAsync(stream,s,"大司祭 · 两项考验均已交付。"); return; }
        if (!s.AcceptedQuests.Contains(id))
        {
            if (text!="考验接取" || row.Level<30 || !QuestCatalog.CanAccept(row,id,Activities) ||
                !QuestCatalog.Available(row,Activities).Contains((uint)id))
            { await ActivityFeedbackAsync(stream,s,"大司祭 · 30 级起，满足前置后在我旁边输入“考验接取”。"); return; }
            await DispatchCoreAsync(stream,s,remote,31,new byte[]{31,0,(byte)id,(byte)(id>>8)});
            return;
        }
        if (text=="考验交付" && CharStore.QuestRemaining(row,id)==0)
            await FinishRegularQuestAsync(stream,s,id,ushort.MaxValue);
        else await ExplainWeddingAsync(stream,s,id);
    }

    private async Task ExplainWeddingAsync(Stream stream,GameSession s,uint id)
    {
        if (s.Selected is not {} row) return;
        string message=CharStore.QuestRemaining(row,id)==0 ?
            "目标已达成，请在我旁边手动交付或输入“考验交付”。若交付失败，请检查背包空位和锁定状态。" :
            id==20737 ? $"请独自通关普通地下城 5 次，已完成 {CharStore.WeddingWins(row)}/5。可选格兰之森普通图，剧情、活动和训练图不计。" :
            "请交付 1 个心意娃娃。真爱考验箱在我这里有售，也能用 5 个绝情娃娃换 1 个心意娃娃。";
        await ActivityFeedbackAsync(stream,s,"大司祭 · "+message);
    }

    // Bind before combat. The original two-player condition becomes
    // five solo clears of ordinary maps. No relationship is created.
    private bool WeddingMap(GameSession s)
    {
        if (!CurrentPlayer(s) || s.Selected is not {} row || row.Level<30 ||
            !s.AcceptedQuests.Contains(20737u) || s.SpecialRunKind!=0 || s.SirocoChainQuest!=0 ||
            s.ActiveDungeonRoute is {Quest:>0} || s.SoulTournament!=null || s.AccelerationRun!=null ||
            s.GrowthRun!=null || s.SpecialRunPartyId!=0 || _parties.Members(s.PartyId).Count>1 ||
            CharStore.WeddingWins(row)>=5) return false;
        if (s.DungeonId==10) return SkyCastleEntryReason(s,10,s.DungeonDifficulty)==null;
        return StoryEntry.ForSelection(row,s.DungeonId) is {Active.Length:0} door &&
            door.Gate is 2 or 4 or 5 or 6 or 7 or 11 or 12 or 15 or 17 or 19 or 21 or 22 or 24
                or 28 or 32 or 39 or 42 or 45 or 49 or 148 or 149 or 153 or 185 &&
            !StoryEntry.NoCombatExp(s.DungeonId) && SpecialDungeons.Find(s.DungeonId)==null;
    }

    private long WeddingClearEntry(GameSession s) =>
        s.WeddingEntry is {} started && s.SettlementStarted && s.SettlementPublished &&
        !s.PlayerDead && s.Kills>0 && s.Selected?.Id==started.Owner && s.DungeonId==started.Dungeon &&
        s.DungeonEnteredAt.UtcTicks==started.Entry && WeddingMap(s) ? started.Entry : 0;
}

public sealed partial class CharStore
{
    internal static int WeddingWins(CharRow row) =>
        Math.Clamp(JsonNode.Parse(row.StateJson)?["quest_clear_counts"]?["20737"]?.GetValue<int>() ?? 0,0,5);

    private static string PlanWeddingClear(CharRow row,string state,long entry)
    {
        if (entry<=0 || !GetAcceptedQuests(row).Contains(20737u) || GetCompletedQuests(row).Contains(20737u) ||
            !QuestCatalog.CharacterEligible(row,20737) || !QuestCatalog.RequirementsMet(row,20737)) return state;
        var root=JsonNode.Parse(state)!.AsObject();
        if ((root["wedding_entry"]?.GetValue<long>() ?? 0)>=entry) return state;
        if (root["quest_clear_counts"] is not JsonObject counts)
            root["quest_clear_counts"]=counts=new JsonObject();
        int old=WeddingWins(row);
        if (old>=5) return state;
        counts["20737"]=old+1;
        root["wedding_entry"]=entry;
        return root.ToJsonString();
    }

    // itemshop/chn_father.shp 1208, NPC 20013. Item 10002610 costs
    // five 10002617 in its STK. Never interpret its absent price as free.
    internal NpcBuyResult BuyWeddingItem(CharRow row,uint item,uint quantity)
    {
        if (item is not (10002610 or 10002616) || quantity is 0 or >65535) return null;
        int gold=GetGold(row);
        int[] costs=item==10002610 ? new[]{10002617,checked((int)quantity*5)}
            : new[]{0,checked((int)quantity*10000)};
        var inv=GetInventory(row);
        var original=inv.Where(i=>i.ItemId==10002617).ToArray();
        if (!ConsumeQuestItems(row,inv,costs,ref gold)) return null;
        var root=JsonNode.Parse(row.StateJson)!.AsObject();
        foreach(var old in original)
            if (!inv.Any(i=>i.Slot==old.Slot) && !ClearBagPosition(root,row,old.Slot,false)) return null;
        if (!PlaceInBag(row,inv,item,quantity,out var grant) || LockedInBag(row,grant.Slot)) return null;
        root["gold"]=gold;
        string state=WriteReceivedItems(row,root.ToJsonString(),inv);
        var saved=state==null ? null : CommitCharacterState(row,state);
        return saved==null ? null : new(saved,grant.Slot,item,grant.Count);
    }
}
