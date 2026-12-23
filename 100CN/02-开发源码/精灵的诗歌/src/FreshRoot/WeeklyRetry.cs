#nullable enable
using System;
using System.Linq;
using System.Text.Json.Nodes;
using System.Threading.Tasks;

namespace FreshRoot;

public sealed partial class CharStore
{
    internal const string WeeklyRetries="pending_weekly_retries";
    private static uint RetryItem(int kind) => kind switch
    {
        5=>10310974, 6=>10313050, 7=>10318001, 11=>10319668, _=>0
    };

    // The four CN100 semiraid tables specify a 300 s disconnect wait.
    // Only an actual lost session with an unfinished, paid solo run can
    // create a receipt. Never issue a reward ticket or touch reward counts.
    internal CharRow? QueueWeeklyRetry(GameSession s,DateTimeOffset now)
    {
        if (s.Selected is not {} row || s.Stream!=null || s.Account!=row.AccountId ||
            s.PartyId==0 || s.PartyId!=s.SpecialRunPartyId || s.SpecialRunStartedMembers!=1 ||
            s.SettlementStarted || RetryItem(s.SpecialRunKind)==0) return null;
        var root=JsonNode.Parse(row.StateJson)!.AsObject();
        int kind=s.SpecialRunKind;
        if (kind==6 && root["oculus_entry_unlimited"]!=null ||
            kind==7 && root["exile_entry_unlimited"]!=null ||
            kind==11 && root["blackcrow_entry_unlimited"]!=null) return null;
        DateTimeOffset started;
        switch (kind)
        {
            case 5 when s.Evildom is { Completed:false } war && now<war.ExpiresAt &&
                EvildomPaid(row,war) && CloseEvildomEntry(root):
                started=war.StartedAt;
                break;
            case 6 when s.Oculus is { Completed:false } eye && eye.Rules.Mode!=3 &&
                !eye.Expired(now) && OculusPaid(row,eye,open:true):
                started=eye.StartedAt;
                root.Remove("special_entry_kind"); root.Remove("special_entry_fatigue");
                root.Remove("special_entry_day"); root.Remove("special_entry_week");
                break;
            case 7 when s.Exile is { IsTerminal:false } exile && now<exile.ExpiresAt &&
                ExilePaid(root,exile) && ReadCount(root,"exile_entry_fatigue")==ExileRun.FatigueCost:
                started=exile.StartsAt;
                break;
            case 11 when s.BlackCrow is {} crow && BlackCrowRun.IsChargedDungeon(crow.EntryDungeon) &&
                crow.InTime(now) && CrowPaid(row,crow,open:true):
                started=crow.StartedAt;
                break;
            default:return null;
        }
        string week=DungeonCountsWeek(started);
        if (now<started || DungeonCountsWeek(now)!=week) return null;
        var queue=(root[WeeklyRetries]??=new JsonObject()).AsObject();
        string key=$"{kind}/{started.UtcTicks}";
        if (queue.ContainsKey(key)) return null;
        queue.Add(key,new JsonObject { ["week"]=week,["due"]=now.AddSeconds(300).UtcTicks,
            ["kind"]=kind,["entry"]=started.UtcTicks });
        return CommitCharacterState(row,root.ToJsonString());
    }

    // A delayed ticket and the existing same-mode timeout restart must
    // not both restore the same admission. A failed entry plan is discarded.
    private static void CancelReplacedRetry(JsonObject root,string prefix,int kind)
    {
        if (root[WeeklyRetries] is not JsonObject queue) return;
        queue.Remove($"{kind}/{root[prefix+"id"]!.GetValue<long>()}");
        if (queue.Count==0) root.Remove(WeeklyRetries);
    }

    private static bool TakeRetryCredit(JsonObject root,string prefix,DateTimeOffset now,
        string field,int mode,bool solo,int daily)
    {
        return root.Remove(prefix+"prepaid") && solo && daily==0 &&
            root[prefix+"day"]?.GetValue<string>()==DungeonCountsDay(now) && ReadCount(root,prefix+field)==mode;
    }

    internal CharRow? DeliverWeeklyRetry(CharRow row,DateTimeOffset now,out int slot,out uint item)
    {
        slot=-1;item=0;
        var root=JsonNode.Parse(row.StateJson)!.AsObject();
        if (root[WeeklyRetries] is not JsonObject queue) return null;
        string week=DungeonCountsWeek(now);
        bool expired=false;
        foreach (var pair in queue.ToArray())
        {
            if (pair.Value is not JsonObject entry || entry["week"]?.GetValue<string>()!=week)
            {
                expired|=queue.Remove(pair.Key);
                continue;
            }
            if (entry["due"]!.GetValue<long>()>now.UtcTicks) continue;
            int kind=ReadCount(entry,"kind");
            uint ticket=RetryItem(kind);
            var bag=GetInventory(row);
            if (!PlaceInBag(row,bag,ticket,1,out var grant) || LockedInBag(row,grant.Slot)) continue;
            // Seal only the matching open debit. Keep the same-day fatigue
            // credit, usable once on the same map/mode after C44 reopens it.
            if (kind is 7 or 11)
            {
                string prefix=kind==7?"exile_entry_":"blackcrow_entry_";
                if (root[prefix+"id"]?.GetValue<long>()==entry["entry"]!.GetValue<long>())
                {
                    root.Remove(prefix+"fatigue");
                    root[prefix+"prepaid"]=true;
                }
            }
            queue.Remove(pair.Key);
            if (queue.Count==0) root.Remove(WeeklyRetries);
            if (WriteReceivedItems(row,root.ToJsonString(),bag) is not {} state) return null;
            item=ticket;slot=grant.Slot;
            return CommitCharacterState(row,state);
        }
        if (!expired) return null;
        if (queue.Count==0) root.Remove(WeeklyRetries);
        return CommitCharacterState(row,root.ToJsonString());
    }
}

public sealed partial class GameServer
{
    private void SaveWeeklyRetry(GameSession s)
    {
        if (s.Stream!=null || !CurrentPlayer(s)) return;
        try
        {
            if (_store.QueueWeeklyRetry(s,DateTimeOffset.UtcNow) is {} saved)
            {
                ApplyTicketRow(s,saved);
                _log.Write($"DIAG weekly-retry-pending id={saved.Id} kind={s.SpecialRunKind}");
            }
        }
        catch (Exception ex) { _log.Write("weekly-retry-close "+ex.GetType().Name); }
    }

    private async Task MaybeDeliverWeeklyRetryAsync(GameSession s,DateTimeOffset now)
    {
        if (s.Phase!="Town" || s.SpecialRunKind!=0 || s.Stream is not {} stream ||
            s.Selected is not {} row || !row.StateJson.Contains(CharStore.WeeklyRetries,StringComparison.Ordinal) ||
            !CurrentPlayer(s)) return;
        var saved=_store.DeliverWeeklyRetry(row,now,out int slot,out uint item);
        if (saved==null) return;
        ApplyTicketRow(s,saved);
        if (slot<0) return;
        await SendAsync(stream,s,0,14,Packets.UpdateItem14(slot,item,1),"weekly-disconnect-retry14");
        await ActivityFeedbackAsync(stream,s,"周常地下城断线补偿已放入背包，请在周四早上6点前使用入场券。");
    }
}
