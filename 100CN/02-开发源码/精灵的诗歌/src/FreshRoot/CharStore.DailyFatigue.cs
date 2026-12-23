using System;
using System.Globalization;
using System.Text.Json.Nodes;
using System.Threading.Tasks;
using System.IO;

namespace FreshRoot;

public sealed partial class CharStore
{
    // China time 06:00, independent of the server machine's timezone.
    public static string FatigueDay(DateTimeOffset now)
        => now.ToOffset(TimeSpan.FromHours(8)).AddHours(-6).ToString("yyyyMMdd",CultureInfo.InvariantCulture);
    public static string NormalizeFatigueState(string state,DateTimeOffset now)
    {
        string today=FatigueDay(now);
        // Reuse only a no-change check for this exact snapshot and service day.
        // A changed or failed reset must go through the original commit path.
        if(StateViews.TryGetValue(state,out var view) && view.CheckedDay==today) return state;
        var json=JsonNode.Parse(state)!.AsObject();
        string previous=json["fatigue_day"]?.GetValue<string>();
        if(previous!=null&&string.CompareOrdinal(previous,today)>=0)
        {
            if(json["quest_daily_day"]!=null && ResetDailyQuests(json,today)) return json.ToJsonString();
            if(view!=null) view.CheckedDay=today;
            return state;
        }
        ResetDailyQuests(json,today);
        int limit=Math.Clamp(json["fatigue_limit"]?.GetValue<int>()??156,0,65535);
        if(previous!=null) { ResetDiamond(json,limit); ResetRoom(json,limit); }
        // Legacy states without a reset date keep their saved balance on migration.
        // Only a known older date authorizes a daily refill.
        if(previous!=null||json["fatigue"]==null)json["fatigue"]=limit;
        json["fatigue_day"]=today;return json.ToJsonString();
    }
    public CharRow RefreshDailyFatigue(CharRow expected,DateTimeOffset now)
    {
        string state=NormalizeFatigueState(expected.StateJson,now);
        return state==expected.StateJson?expected:CommitCharacterState(expected,state);
    }
}

public sealed partial class GameServer
{
    private async Task RefreshDailyFatigueAsync(Stream stream,GameSession s)
    {
        if(s.Selected==null||s.Account!=s.Selected.AccountId)return;
        var now=DateTimeOffset.UtcNow;
        if(CharStore.NormalizeFatigueState(s.Selected.StateJson,now)==s.Selected.StateJson)return;
        var updated=_store.RefreshDailyFatigue(s.Selected,now);
        if(updated==null||updated.StateJson==s.Selected.StateJson)return;
        bool questsChanged=CharStore.GetCompletedQuests(s.Selected).Count!=CharStore.GetCompletedQuests(updated).Count;
        s.Selected=updated;int at=s.Roster.FindIndex(c=>c.Id==updated.Id);if(at>=0)s.Roster[at]=updated;
        await SendAsync(stream,s,0,36,FatiguePacketFor(s),"daily-fatigue-reset");
        if (s.PcRoomBuff!=0 && s.Phase is "Town" or "Dungeon")
            await SendPcRoomBuffAsync(stream,s,"pcroom-day473",now);
        if (s.Phase=="Town")
        {
            await SendPcClaimStateAsync(stream,s,_store.PcDay(s.Account,now));
            bool refreshRentals=false;
            if (updated.StateJson.Contains("\"GrowthUntil\"",StringComparison.Ordinal))
                foreach (var item in CharStore.GetCraftState(updated).Values)
                    if (item.GrowthUntil>0 && item.GrowthUntil<=now.ToUnixTimeSeconds() &&
                        (PcRoomRental.IsRental(item.Item) || item.PrivilegeLease!=0 || CharStore.EpicTrialGear(item.Item)))
                    {
                        refreshRentals=true;
                        break;
                    }
            if (refreshRentals)
                await SendAsync(stream,s,0,13,Packets.WornSnapshot13(updated),"pcroom-daily-worn13");
            if (refreshRentals || updated.StateJson.Contains("\"pc_room_inventory_day\"",StringComparison.Ordinal) ||
                updated.StateJson.Contains("\"special_item_inventory_week\"",StringComparison.Ordinal))
                await SendAsync(stream,s,0,13,Packets.ItemMain13Town((uint)Math.Max(0,CharStore.GetGold(updated)),
                    CharStore.GetInventory(updated),CharStore.GetExpansionExtraSlots(updated),CharStore.GetUnsealed(updated),
                    CharStore.GetDurability(updated)),"pcroom-daily-bag13");
        }
        if(questsChanged && s.Phase=="Town"){
            await SendAsync(stream,s,0,342,QuestCatalog.Completed(updated),"daily-quests342",compressed:true);
            await SendAsync(stream,s,0,21,Packets.QuestList(updated.Level,QuestCatalog.Available(updated, Activities)),"daily-quests21");
        }
    }
}

