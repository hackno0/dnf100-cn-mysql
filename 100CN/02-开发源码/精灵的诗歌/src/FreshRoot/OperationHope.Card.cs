#nullable enable
using System;
using System.IO;
using System.Linq;
using System.Text.Json.Nodes;
using System.Threading.Tasks;

namespace FreshRoot;

internal static partial class OperationHope
{
    // Lazy initialization avoids a dependency on partial class file ordering.
    // Job 14 / 0 and 14 / 1 share all 18 entries. Give each ID one slot.
    private static readonly Lazy<uint[]> Pool = new(BuildCardPool);
    private static uint[] BuildCardPool() =>
        GearByJob.Values.SelectMany(items=>items).Distinct().Order().ToArray();
    internal static bool IsDrop(long item) => item is >0 and <=uint.MaxValue &&
        Array.BinarySearch(Pool.Value,(uint)item)>=0;

    internal static uint Draw(CharRow row,Random random)
    {
        // The source specifies a current-job bonus of 12 without a denominator.
        // Keep the original solo interpretation on the single boss drop.
        var pool=GearByJob.TryGetValue((row.Job,CharStore.GetGrowType(row)&15),out var own) &&
            random.Next(100)<PersonalBonus ? own : OrdinaryBossPool.Value;
        return pool[random.Next(pool.Length)];
    }
}

public sealed partial class CharStore
{
    internal const string HopeQueue="pending_hope_card";
    // itemdropinfo_clearreward.etc 的礼遇一栏另给黑暗之眼灵能碎片，不替换普通牌。
    internal static PrivilegeCard? HopePrivilege(JsonObject root,string? key=null) =>
        root[HopeQueue] is JsonObject pending && pending["privilege"] is JsonValue flag &&
        flag.TryGetValue<bool>(out var active) && active &&
        ReadHopeCard(root,out var original,out _,out _,out _) && (key==null || key==original)
            ? new(10307438,10,"黑暗之眼灵能碎片") : null;

    internal static PrivilegeCard? HopePrivilege(CharRow row,string? key=null) =>
        row.StateJson.Contains(HopeQueue,StringComparison.Ordinal)
            ? HopePrivilege(JsonNode.Parse(row.StateJson)!.AsObject(),key) : null;
    private static bool ReadHopeCard(JsonObject root,out string key,out uint item,out int gold,out uint count)
    {
        key="";item=0;gold=0;count=1;
        if(root[HopeQueue] is not JsonObject p || root[HopeStamp] is not JsonValue stamp ||
           !stamp.TryGetValue<string>(out var stampText) || !Guid.TryParseExact(stampText,"N",out var token) ||
           token==Guid.Empty || root["hope_settled"]?.GetValue<string>()!=stampText ||
           p["entry"] is not JsonValue e || !e.TryGetValue<long>(out var ticks) || ticks<=0 ||
           p["item"] is not JsonValue i || !i.TryGetValue<uint>(out item) ||
           p["gold"] is not JsonValue g || !g.TryGetValue<int>(out gold) || gold<0) return false;
        if (p.ContainsKey("count"))
        {
            if (p["count"] is not JsonValue c || !c.TryGetValue(out count) ||
                !OperationHope.IsFragmentReward(item,count)) return false;
        }
        else if (!OperationHope.IsDrop(item)) return false; // prior equipment-only receipt
        key=$"card:{ticks}";
        return root["dungeon_reward_receipts"]?[key]==null;
    }

    // Save the exact card at the verified last kill, before publishing victory.
    // A repeated C46 can only recover that card, never redraw or pay again.
    internal CharRow? ReserveHopeCard(GameSession s,int gold,int missionWeek,out uint item,out uint count,
        bool privilege)
    {
        item=0;count=0;
        if(s.Selected is not {} row || s.Phase!="Dungeon" || s.DungeonEnteredAt==default ||
           !s.SettlementStarted || s.SettlementPublished || s.Hope is not {} run || !run.Won(s) ||
           gold<0 || s.SpecialRunKind!=0 || s.SpecialRunPartyId!=0)return null;
        var root=JsonNode.Parse(row.StateJson)!.AsObject();
        string key=$"card:{s.DungeonEnteredAt.UtcTicks}";
        if(root.ContainsKey("hope_settled") || root.ContainsKey(HopeQueue))
            return ReadHopeCard(root,out var reserved,out item,out var amount,out count) && key==reserved && gold==amount
                ? row : null;
        if(root["dungeon_reward_receipts"]?[key]!=null)return null;
        item=OperationHope.BrightFragment;
        count=OperationHope.FragmentCount(Random.Shared);
        root["hope_settled"]=run.Token.ToString("N");
        root[HopeQueue]=new JsonObject { ["entry"]=s.DungeonEnteredAt.UtcTicks,["item"]=item,["count"]=count,["gold"]=gold,["mission_week"]=missionWeek };
        if (privilege) root[HopeQueue]!["privilege"]=true;
        return CommitCharacterState(row,root.ToJsonString());
    }

    // Normal delivery and the full-bag mail fallback consume the same record.
    // Unrelated reward keys must leave a deferred card intact.
    private static bool ConsumeHopeCard(JsonObject root,string key,long item,int gold,long count=1)
    {
        if(!key.StartsWith("card:",StringComparison.Ordinal))return true;
        bool fragments=OperationHope.IsFragmentReward(item,count);
        if(!root.ContainsKey(HopeQueue))return !fragments;
        if(!ReadHopeCard(root,out var reserved,out var id,out var amount,out var savedCount))return false;
        if (reserved != key) return !fragments;
        if (item != id || gold != amount || count != savedCount) return false;
        if (root[HopeQueue]?["mission_week"] is JsonValue w && w.TryGetValue<int>(out int week))
            CreditWeeklyReceipt(root,HopeDungeon,week);
        return root.Remove(HopeQueue);
    }

    internal CharRow RecoverHopeCard(CharRow row)
    {
        if(!row.StateJson.Contains(HopeQueue,StringComparison.Ordinal))return row;
        var root=JsonNode.Parse(row.StateJson)!.AsObject();
        if(!ReadHopeCard(root,out var key,out var item,out var gold,out var count))return row;
        return GrantDungeonLoot(row,key,[(item,count)],gold) ?? ReserveStoryCardMail(row,key,item,gold,count) ?? row;
    }
}

public sealed partial class GameServer
{
    private bool SaveHopeCard(GameSession s)
    {
        if(!CurrentPlayer(s) || s.Hope?.Won(s)!=true)return false;
        EnsureCardRound(s);
        int slot=CardMemberSlot(s);
        if(slot<0 || !s.CardRound!.Gold.TryGetValue(slot,out uint gold))return false;
        var saved=_store.ReserveHopeCard(s,checked((int)gold),ActiveMissionWeek(),out var item,out var count,
            FestivalDiscount(s));
        if(saved==null)return false;
        ApplyTicketRow(s,saved);
        s.CardRound.Rewards[slot]=s.CardEquipment=item;
        if (count>1) s.CardRound.HopeCounts[slot]=count;
        else s.CardRound.HopeCounts.Remove(slot);
        return true;
    }

    private async Task RecoverHopeCardAsync(Stream stream,GameSession s)
    {
        if(s.Phase!="Town" || s.Selected is not {} row ||
           !row.StateJson.Contains(CharStore.HopeQueue,StringComparison.Ordinal) || !CurrentPlayer(s))return;
        var after=_store.RecoverHopeCard(row);
        if(ReferenceEquals(row,after))return;
        ApplyTicketRow(s,after);
        await RecordWeeklyActionAsync(s,WeekEvent.Receipt);
        var old=CharStore.GetInventory(row);
        foreach(var item in CharStore.GetInventory(after).Where(p=>!old.Contains(p)))
            await SendAsync(stream,s,0,14,Packets.UpdateItem14(item.Slot,item.ItemId,item.Count,
                CharStore.GetUnsealed(after),CharStore.GetDurability(after)),"hope-recover14");
        await SendAsync(stream,s,0,14,Packets.GoldWallet14((uint)CharStore.GetGold(after)),"hope-gold14");
        await DeliverStoryCardMailAsync(s);
        await PrivilegeRewardNoticeAsync(stream,s,CharStore.HopePrivilege(row),row,after);
    }
}
