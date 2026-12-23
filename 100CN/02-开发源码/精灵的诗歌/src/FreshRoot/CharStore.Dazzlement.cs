#nullable enable
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace FreshRoot;

internal static partial class DazzlementCN
{
    internal static int Week(int day) => (day-3)/7; // Thursday, server day starts 06:00 CN
    // A claimed pick retains its original place in both lists.
    internal sealed record Slot(int Item,int Count,int ClaimedSlot=0)
    {
        [System.Text.Json.Serialization.JsonIgnore] public bool Taken => ClaimedSlot>0;
    }
    internal sealed record Page(string Account,int Character,int Day,int Week,int Depth,int Fixed,int Left)
    {
        internal bool Matches(CharRow row,int day,Box box) => Account==row.AccountId &&
            Character==row.Id && Day==day && Depth==box.Depth && Fixed==box.Fixed && Left==box.Available;
    }
    internal sealed class Box
    {
        public int LastDay {get;set;}=-1;
        public int Depth {get;set;}
        public int Fixed {get;set;}
        public List<Slot> Items {get;set;}=new();
        [System.Text.Json.Serialization.JsonIgnore] public int Available => Keys(Depth)-Items.Count(x=>x.Taken);
        public bool Collectible(int week,int today) => week<Week(today) || Depth==Limit;
        [System.Text.Json.Serialization.JsonIgnore] public bool Pending => Fixed>0 || Available>0;
    }

    internal sealed class Record
    {
        public Dictionary<int,Box> Boxes {get;set;}=new();
        public HashSet<uint> Tasks {get;set;}=new();
        public int Last {get;set;}=-1;
        public Box? Current(int day) => Boxes.GetValueOrDefault(Week(day));
        internal int DisplayWeek(int day)
        {
            int now=Week(day);
            return Boxes.Where(p=>p.Key<now && p.Value.Pending).Select(p=>p.Key).DefaultIfEmpty(now).Min();
        }
        public bool CanEnter(int day) => Last<day && (Current(day)?.Depth ?? 0)<Limit;
        public void Mark(CharRow row,uint id)
        {
            if(row.Level>=95 && CharStore.GetAcceptedQuests(row).Contains(id) &&
               !CharStore.GetCompletedQuests(row).Contains(id) && QuestCatalog.RequirementsMet(row,id))
                Tasks.Add(id);
        }
    }
    internal static Record Read(CharRow row) =>
        JsonNode.Parse(row.StateJson)?["tower_dazzlement"]?.Deserialize<Record>() ?? new();

}

public sealed partial class CharStore
{
    private CharRow? SaveDazzlement(CharRow row,DazzlementCN.Record log,
        List<(long Item,long Count)>? items=null)
    {
        if(PostgresUp || row.Level<95) return null;
        var root=JsonNode.Parse(row.StateJson)!.AsObject();
        root["tower_dazzlement"]=JsonSerializer.SerializeToNode(log);
        string state=root.ToJsonString();
        if(items!=null && !AddQuestItems(row,GetInventory(row),items,ref state)) return null;
        return CommitCharacterState(row,state);
    }

    internal CharRow? FinishDazzlement(GameSession s,DazzlementCN.Run run)
    {
        if(s.Selected is not {} row || !run.Won(s)) return null;
        var log=DazzlementCN.Read(row);
        if(!log.CanEnter(run.Day)) return null;
        int week=DazzlementCN.Week(run.Day);
        var box=log.Current(run.Day) ?? new DazzlementCN.Box();
        if(box.Depth!=run.Depth-1 || box.LastDay>=run.Day) return null;
        int keysBefore=DazzlementCN.Keys(box.Depth);
        foreach(var old in log.Boxes.Where(p=>p.Key<week && !p.Value.Pending).Select(p=>p.Key).ToArray())
            log.Boxes.Remove(old);
        log.Boxes[week]=box;
        log.Last=box.LastDay=run.Day;
        box.Depth=run.Depth;
        box.Fixed+=DazzlementCN.FixedCount();
        foreach(var pick in DazzlementCN.Draw(run.Floor))
            box.Items.Add(new(pick.Item,pick.Count));
        log.Mark(row,6400);
        if(DazzlementCN.Keys(box.Depth)>keysBefore) log.Mark(row,6402);
        return SaveDazzlement(row,log);
    }

    internal CharRow? ViewDazzlement(CharRow row)
    {
        var log=DazzlementCN.Read(row);
        if(log.Tasks.Contains(6401)) return row;
        log.Mark(row,6401);
        return log.Tasks.Contains(6401) ? SaveDazzlement(row,log) : row;
    }

    // C1584 carries four (inventory position, item id) pairs, no count or week.
    // Only accept choices from the last inventory sent for this character and day.
    // Mutate a detached record. Nothing is persisted unless the whole bag update fits.
    internal CharRow? TakeDazzlement(CharRow row,int day,DazzlementCN.Page page,byte[] body,out string reason)
    {
        reason="贮藏箱内容已更新，请重新选择。";
        int start=body.Length==46 ? 13 : 0;
        if(body.Length-start!=33 || body[start]!=4 || PostgresUp || row.Level<95) return null;
        var log=DazzlementCN.Read(row);
        if(page.Week!=log.DisplayWeek(day) || !log.Boxes.TryGetValue(page.Week,out var box) ||
            !page.Matches(row,day,box) ||
            page.Week>DazzlementCN.Week(day) || !box.Pending) return null;
        if(!box.Collectible(page.Week,day))
        {
            reason="请在通关第 7 层或周四早上 6 点后领取。";
            return null;
        }
        var items=new List<(long Item,long Count)>();
        bool selected=false;
        for(int slot=0;slot<4;slot++)
        {
            int pos=start+1+slot*8;
            int index=BitConverter.ToInt32(body,pos),item=BitConverter.ToInt32(body,pos+4);
            if(index==-1 && item is 0 or -1) continue;
            if(slot==0)
            {
                if(index is not (0 or -1) || item!=DazzlementCN.FixedItem) return null;
                if(box.Fixed==0 && index==-1) continue; // client fills an empty fixed slot with its template
                if(box.Fixed<=0) return null;
                items.Add((item,box.Fixed));
                box.Fixed=0;
                continue;
            }
            var prior=box.Items.FindIndex(x=>x.ClaimedSlot==slot);
            if(prior>=0)
            {
                if(index!=-1 || item!=box.Items[prior].Item) return null;
                continue;
            }
            if(slot>DazzlementCN.Keys(box.Depth) || box.Available<1 || index<0 || index>=box.Items.Count)
                return null;
            // N1593 starts the selectable list at zero. The fixed slot is separate.
            var pick=box.Items[index];
            if(pick.Taken || pick.Item!=item || pick.Count<=0) return null;
            items.Add((item,pick.Count));
            box.Items[index]=pick with {ClaimedSlot=slot};
            selected=true;
        }
        if(items.Count==0) { reason="没有新的可领取奖励，请检查钥匙和所选物品。";return null; }
        if(selected) log.Mark(row,6403);
        if(!box.Pending && page.Week<DazzlementCN.Week(day)) log.Boxes.Remove(page.Week);
        reason="奖励未领取，请检查背包空位和锁定状态，稍后重试。";
        return SaveDazzlement(row,log,items);
    }
}
