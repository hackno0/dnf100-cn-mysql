#nullable enable
using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json.Nodes;
using System.Threading.Tasks;
namespace FreshRoot;

public sealed partial class CharStore
{
    internal const string MiangReturns="miang_unfinished_compasses";

    private static bool Recoverable(MiangCatalog.CompassDef ticket) =>
        !ticket.Damaged && (!ticket.Special || ticket.Party);

    private static MiangCatalog.CompassDef? RecoveryTicket(MiangCatalog.CompassDef ticket)
    {
        if (!Recoverable(ticket) ||
            MiangCatalog.Current.FindCompass(ticket.DamagedItemId) is not {Party:false} replacement ||
            replacement.Floor!=ticket.Floor || ticket.Special!=replacement.Special ||
            replacement.Damaged==ticket.Special)return null;
        // The eighteen party trial tickets point to same-tier solo trials.
        // A solo trial, like a broken regular ticket, is the final attempt.
        return replacement;
    }

    // The ticket and the right to recover it change in the same entry commit.
    // Unacknowledged letters can coexist with a new admission.
    private static bool ReserveCompass(JsonObject root,Guid token,MiangCatalog.CompassDef def,byte[] raw)
    {
        if(!Recoverable(def))return true;
        if(RecoveryTicket(def)==null)return false;
        if((root[MiangReturns]??=new JsonObject()) is not JsonObject queue)return false;
        string key=token.ToString("N");
        if(queue.ContainsKey(key))return false;
        queue[key]=new JsonObject{["item"]=def.ItemId,["data"]=Convert.ToBase64String(raw,128,12)};
        return true;
    }

    internal static byte[]? ReturnedCompass(JsonNode? node)
    {
        if(node is not JsonObject record || record["item"] is not JsonValue id || !id.TryGetValue<int>(out int item) ||
           MiangCatalog.Current.FindCompass(item) is not {} def || RecoveryTicket(def) is not {} dest ||
           record["data"] is not JsonValue data || !data.TryGetValue<string>(out var text))return null;
        var raw=new byte[153];
        if(!Convert.TryFromBase64String(text,raw.AsSpan(128,12),out int size) || size!=12)return null;
        BinaryPrimitives.WriteInt32LittleEndian(raw.AsSpan(2),dest.ItemId);
        raw[6]=1;
        return raw;
    }

    private static void RemoveCompass(JsonObject root,JsonObject queue,string key)
    {
        queue.Remove(key);
        if(queue.Count==0)root.Remove(MiangReturns);
    }

    // Called only for an actual actor in the current cell, before its loot is visible.
    internal CharRow? RecordMiangDefeat(GameSession s,ushort actor)
    {
        if(s.MiangRun is not {} run || !run.Active(s) || s.Selected is not {} row ||
           !run.MonsterRoles[s.Room].TryGetValue(actor,out var role) ||
           s.KilledByMap[s.MapId].Contains(actor) || s.SettlementStarted || run.Cleared)return null;
        bool finished=run.EndsWith(s,actor);
        bool refundable=Recoverable(run.Compass) && row.Id==run.OwnerCharId;
        if(refundable && row.AccountId!=run.OwnerAccount)return null;
        if(!refundable && !finished)return row;
        if(!finished && role is not ("common" or "follower" or "villain"))return row;
        var root=JsonNode.Parse(row.StateJson)!.AsObject();
        string key=run.Admission.ToString("N");
        // All admitted members have a personal win. Only the original owner
        // of a recoverable compass has a pending return to cancel.
        if(!refundable)return CommitMiangFinish(s,row,root,key);
        if(root[MiangReturns] is not JsonObject pending || pending[key] is not JsonObject rec ||
           ReturnedCompass(rec) is not {} raw || rec["item"]!.GetValue<int>()!=run.Compass.ItemId ||
           !raw.AsSpan(128,8).SequenceEqual(run.Options) || raw[136]!=run.RemainingFollower ||
           raw[137]!=run.RemainingNormal || BitConverter.ToUInt16(raw,138)!=run.FusionPower)return null;
        if(finished)
        {
            RemoveCompass(root,pending,key);
            return CommitMiangFinish(s,row,root,key);
        }
        if(role=="villain")
        {
            uint monster=run.RoomMonsters[s.Room].Single(x=>x.Actor==actor).Code;
            int index=Array.FindIndex(raw,128,8,option=>MiangRunState.VillainCode(option)==monster);
            if(index<0)return null;
            // Never restore a displaced follower on a damaged ticket.
            int beasts=run.Options.Count(v=>MiangRunState.VillainCode(v)!=0);
            raw[136]=(byte)Math.Min(raw[136],Math.Max(0,run.Floor.AlterCount-beasts));
            Array.Copy(raw,index+1,raw,index,135-index);
            raw[135]=0;
        }
        else
        {
            int index=role=="common"?137:136;
            if(raw[index]==0)return null;
            raw[index]--;
        }
        rec["data"]=Convert.ToBase64String(raw,128,12);
        var updated=CommitCharacterState(row,root.ToJsonString());
        if(updated!=null)
        {
            raw.AsSpan(128,8).CopyTo(run.Options);
            run.RemainingFollower=raw[136];
            run.RemainingNormal=raw[137];
        }
        return updated;
    }

    private CharRow? CommitMiangFinish(GameSession s,CharRow row,JsonObject root,string key)
    {
        if(s.DungeonEnteredAt==default || root["miang_completed_admission"]?.GetValue<string>()==key)
            return null;
        root["miang_completed_admission"]=key;
        if(!PostgresUp && ActivitySwitches.Enabled(2615))
            CreditMiangWeek(root,FestivalRules.ThursdayWeek(DateTimeOffset.UtcNow));
        string state=root.ToJsonString();
        if (PostgresUp || s.MiangRun is not { Compass: {Party:true,Damaged:false} } run)
            return CommitWithPassFact(row,59,1,()=>CommitCharacterState(row,state),
                raidEntry:s.DungeonEnteredAt.UtcTicks);

        // The four account currencies are awarded on a successful clear
        // with a party ticket, including an ungrouped player using one.
        var (item,grade)=run.Compass.Floor switch
        {
            <=5=>(490017334,"A"),<=8=>(490017335,"S"),<=13=>(490017336,"SS"),_=>(490017337,"SSS")
        };
        lock(_gate)
        {
            int count=1;
            if(!run.Compass.Special)
            {
                count=Random.Shared.Next(1,3);
                int rolls=MiangCatalog.Current.AdditionalDropRolls(run.Options,item,Random.Shared);
                for(int i=0;i<rolls;i++) count+=Random.Shared.Next(1,3);
            }
            var team=AdventureData(row.AccountId);
            if(!team.Materials.ChangeFragment(item,count,out var left))return null;
            var saved=CommitWithPassFact(row,59,1,
                ()=>CommitTeamAndCharacter(row,team with {Materials=left},state,row.Level),
                raidEntry:s.DungeonEnteredAt.UtcTicks);
            if(saved!=null)run.FragmentAward=(grade,count);
            return saved;
        }
    }

    internal CharRow? ConfirmCompassMail(CharRow row,string[] keys)
    {
        var root=JsonNode.Parse(row.StateJson)!.AsObject();
        if(root[MiangReturns] is not JsonObject queue || keys.Length==0 || keys.Any(k=>!queue.ContainsKey(k)))return null;
        foreach(string key in keys)RemoveCompass(root,queue,key);
        return CommitCharacterState(row,root.ToJsonString());
    }
}

public sealed partial class MiangRunState
{
    internal (string Grade,int Count)? FragmentAward {get;set;}
    internal bool EndsWith(GameSession s,ushort actor)=>IsBoss(s.Room) &&
        MonsterRoles[s.Room].ContainsValue("boss") &&
        RoomMonsters[s.Room].All(m=>m.Actor==actor || s.KilledByMap[s.MapId].Contains(m.Actor));
}

public sealed partial class GameServer
{
    private async Task TryIssueDamagedCompassMailAsync(GameSession s)
    {
        if(s.MiangRun is not {} run)return;
        s.MiangRun=null;
        if(s.Selected?.Id==run.OwnerCharId && s.Account==run.OwnerAccount && !run.Cleared)
            await DeliverCompassReturnsAsync(s);
    }

    private async Task DeliverCompassReturnsAsync(GameSession s)
    {
        if(s.Selected is not {} row || row.AccountId!=s.Account || s.MiangRun!=null ||
           !row.StateJson.Contains(CharStore.MiangReturns,StringComparison.Ordinal))return;
        try
        {
            var state=await EnsureAuctionStateAsync();
            bool sent=false;
            await _auctionLock.WaitAsync();
            try
            {
                if(s.Selected!=row || s.MiangRun!=null ||
                   _online.TryGetValue(row.Id,out var live) && live!=s ||
                   _store.FindCharacter(row.Id)?.StateJson!=row.StateJson ||
                   JsonNode.Parse(row.StateJson)?[CharStore.MiangReturns] is not JsonObject pending)return;
                var confirmed=new Dictionary<string,string>();
                foreach(var (key,record) in pending)
                {
                    if(!Guid.TryParseExact(key,"N",out var id) || id==Guid.Empty ||
                       CharStore.ReturnedCompass(record) is not {} raw)continue;
                    int item=BitConverter.ToInt32(raw,2);
                    var replacement=MiangCatalog.Current.FindCompass(item)!;
                    string label=replacement.Special ? "单人试炼司南" : "损坏的司南";
                    string receipt=$"{row.AccountId}/{row.Id}/miang:{key}";
                    if(!state.StoryCardDeliveries.Contains(receipt))
                    {
                        var mail=QueueAuctionMail(state,row.Id,row.AccountId,"未央幻境",label+"补偿",
                            $"未央幻境 {replacement.Floor} 阶挑战中断，随信退回该阶{label}。",0,0,[(item,1)]);
                        // Generic auction mail saves raw jade instances only.
                        mail.Items[0].RawItem=raw;
                        state.StoryCardDeliveries.Add(receipt);
                        if(!SaveAuctionState(state))
                        {
                            state.Mails.Remove(mail);
                            state.StoryCardDeliveries.Remove(receipt);
                            break;
                        }
                        sent=true;
                    }
                    confirmed.Add(key,receipt);
                }
                if(confirmed.Count>0 && _store.ConfirmCompassMail(row,confirmed.Keys.ToArray()) is {} saved)
                {
                    if(s.Selected==row)ApplyTicketRow(s,saved);
                    foreach(var key in confirmed.Values)state.StoryCardDeliveries.Remove(key);
                }
            }
            finally{_auctionLock.Release();}
            if(sent)await AlarmMailboxAsync(row.Id);
        }
        catch(Exception ex){_log.Write($"DIAG miang-return-pending char={row.Id} reason={ex.GetType().Name}");}
    }
}
