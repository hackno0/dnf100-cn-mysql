#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading.Tasks;

namespace FreshRoot;

public sealed partial class CharStore
{
    internal static AuctionEdit? PayAbaddon(CharRow row,AbaddonCN.Run run,int cost,DateTimeOffset now,ActivityControl activities)
    {
        if(row.Id!=run.Character || row.AccountId!=run.Account || cost<0 ||
           row.Level<(run.Source.Deep?96:95) || !QuestCatalog.EffectiveCompleted(row).Contains(6071u) ||
           (cost>0 && GetFatigueAt(row,now)<GmPanelRates.Cost(cost))) return null;
        var charge=ChargeFatigueInState(row.StateJson,cost,now);
        if(charge.Remaining!=GetFatigueAt(row,now)-GmPanelRates.Cost(cost)) return null;
        var pending=EpicQuests.OnEntry(row,run.Source.Dungeon,run.Route.Maze,activities);
        var saved=pending.Count==0 ? charge.State :
            WithAcceptedQuests(charge.State,GetAcceptedQuests(row).Union(pending).ToList());
        return new(row,row with {StateJson=saved});
    }

    internal static AuctionEdit? DebitAbaddonTicket(CharRow row,ushort slot)
    {
        var root=PrepareBagRemoval(row,[(0u,slot,10316420L,1L)],out var bag);
        if(root==null || WriteReceivedItems(row,root.ToJsonString(),bag) is not {} saved) return null;
        return new(row,row with {StateJson=saved});
    }
}

public sealed partial class GameServer
{
    private sealed partial record Festival
    {
        public AbaddonBook Abaddon {get;init;}=new();
    }

    // 前两狱按账号绑定至多三人，共用当日层数；后三狱每角色共用一次扣费和奖励。
    private sealed record PitMember(string Name,int Depth=0,bool Paid=false,bool Received=false);
    private sealed record AbaddonBook
    {
        public int Day {get;init;}=-1;
        public Dictionary<int,PitMember> Shallow {get;init;}=new();
        public Dictionary<int,PitMember> Deep {get;init;}=new();
        public Dictionary<uint,int> Best {get;init;}=new();
        public Guid OpenEntry {get;init;}
        public AbaddonBook? On(int today) => Day>today ? null :
            Day==today ? this : new AbaddonBook {Day=today,Best=Best};
    }

    private sealed record AbaddonEntry(AbaddonCN.Run Run,CharRow After);
    private bool AtAbaddon(GameSession s) => !_store.PostgresUp && CurrentPlayer(s) &&
        s.Phase=="Town" && s.Town==38 && s.Area==5 && s.PartyId==0 && s.SpecialRunKind==0 &&
        s.SpecialRunPartyId==0 && s.Selected is {} row && s.Account==row.AccountId;

    private async Task<AbaddonEntry?> EnterAbaddonAsync(GameSession s,AbaddonCN.Area area)
    {
        if(!AtAbaddon(s) || s.Selected is not {} row || s.DungeonId!=area.Dungeon) return null;
        var state=await EnsureAuctionStateAsync();
        await _auctionLock.WaitAsync();
        try
        {
            if(!AtAbaddon(s) || row!=s.Selected) return null;
            var before=ReadFestival(state,row.AccountId);
            var now=DateTimeOffset.UtcNow;
            if(before.Abaddon.On(FestivalDay(now)) is not {} book) return null;
            var roster=new Dictionary<int,PitMember>(area.Deep ? book.Deep : book.Shallow);
            if(!roster.TryGetValue(row.Id,out var member))
            {
                if(roster.Count>=(area.Deep?255:3)) return null;
                member=new(row.Name);
            }
            int cost=member.Paid ? 0 : area.Fatigue;
            var run=new AbaddonCN.Run(area,row.Id,row.AccountId,book.Day,s.DungeonDifficulty){Persisted=member.Depth};
            var debit=CharStore.PayAbaddon(row,run,cost,now,Activities);
            if(debit==null) return null;
            roster[row.Id]=member with {Name=row.Name,Paid=true};
            book=area.Deep ? book with {Deep=roster} : book with {Shallow=roster};
            var change=BeginAuctionChange(state);
            change.Added.Festivals[row.AccountId]=before with {Abaddon=book with {OpenEntry=run.Entry}};
            if(!(debit.Before==debit.After ? CommitAuctionChange(state,change) :
                 CommitAuctionChange(state,change,debit))) return null;
            return new(run,debit.After);
        }
        finally { _auctionLock.Release(); }
    }

    private static void PitName(List<byte> output,string name)
    {
        // 原窗读四字节长度，接收区 30 字节，给末尾零留位。
        var bytes=new byte[29];
        Encoding.UTF8.GetEncoder().Convert(name.AsSpan(),bytes.AsSpan(),true,out _,out int count,out _);
        Wire.PutI32(output,count);
        output.AddRange(bytes.Take(count));
    }

    private async Task PublishAbaddonAsync(Stream stream,GameSession s)
    {
        if(_store.PostgresUp || !CurrentPlayer(s) || s.Selected is not {Level:>=95} row) return;
        var state=await EnsureAuctionStateAsync();
        AbaddonBook? book;
        await _auctionLock.WaitAsync();
        try { book=ReadFestival(state,row.AccountId).Abaddon.On(FestivalDay(DateTimeOffset.UtcNow)); }
        finally { _auctionLock.Release(); }
        if(book==null || !CurrentPlayer(s) || s.Selected?.Id!=row.Id) return;
        var early=new List<byte>{(byte)book.Shallow.Count};
        foreach(var (id,member) in book.Shallow)
        {
            Wire.PutI32(early,id);
            PitName(early,member.Name);
            early.Add((byte)Math.Clamp(member.Depth,0,10));
            early.Add((byte)(s.Roster.Any(c=>c.Id==id && c.AccountId==row.AccountId)?0:1));
        }
        await SendAsync(stream,s,0,1722,early.ToArray(),"abaddon-roster1722");
        var deep=new List<byte>();
        Wire.PutU16(deep,(ushort)book.Deep.Count);
        byte key=0;
        foreach(var member in book.Deep.Values)
        {
            deep.Add(key++);
            PitName(deep,member.Name);
            deep.Add((byte)(member.Paid?1:0));
            deep.Add((byte)(member.Received?1:0));
        }
        await SendAsync(stream,s,0,1772,deep.ToArray(),"abaddon-roster1772");
    }

    private async Task<bool> FinishAbaddonAsync(Stream stream,GameSession s,bool final)
    {
        if(s.Abaddon is not {} run || s.Selected is not {} row || !CurrentPlayer(s) ||
           row.Id!=run.Character || row.AccountId!=run.Account || !AbaddonCN.Is(s.DungeonId)) return false;
        if(final)
        {
            if(run.Published) return true;
            if(!s.SettlementStarted || s.SettlementPublished || !run.Won(s)) return false;
        }
        else
        {
            if(run.Source.Deep || run.Elapsed>0 || s.SettlementStarted) return false;
            if(run.Depth<=run.Persisted) return true;
            if(s.Phase is not ("Dungeon" or "DungeonSelect") || s.ActiveDungeonRoute!=run.Route) return false;
        }
        var state=await EnsureAuctionStateAsync();
        uint item=0;
        int count=0,extra=0,best=0;
        bool record=false;
        await _auctionLock.WaitAsync();
        try
        {
            if(!CurrentPlayer(s) || s.Selected?.Id!=row.Id || s.Abaddon!=run) return false;
            var before=ReadFestival(state,row.AccountId);
            var book=before.Abaddon;
            if(book.Day!=run.Day || book.OpenEntry!=run.Entry) return false;
            var change=BeginAuctionChange(state);
            if(run.Source.Deep)
            {
                if(!book.Deep.TryGetValue(row.Id,out var member) || !member.Paid) return false;
                if(!member.Received)
                {
                    item=10313060;
                    count=run.Source.Stage switch {3=>14,4=>18,5=>20,_=>0};
                    if(count==0) return false;
                    if(AbaddonPrivilege(s,before)) extra=run.Source.Stage;
                    count+=extra;
                    book=book with {Deep=new(book.Deep){[row.Id]=member with {Received=true}}};
                }
            }
            else
            {
                if(!book.Shallow.TryGetValue(row.Id,out var member)) return false;
                // 1..4 的 equip_4/6 只有 0 占位，不能把 0 当作物品编号。
                for(int n=member.Depth+1;n<=run.Depth;n++)
                    count+=n switch {>=9=>20,>=5=>10,_=>0};
                if(count>0) item=490014289;
                book=book with {Shallow=new(book.Shallow){[row.Id]=member with {Depth=Math.Max(member.Depth,run.Depth)}}};
            }
            if(final)
            {
                int prior=book.Best.GetValueOrDefault(run.Source.Dungeon);
                record=prior<=0 || run.Elapsed<prior;
                best=record ? run.Elapsed : prior;
                book=book with {Best=new(book.Best){[run.Source.Dungeon]=best},OpenEntry=Guid.Empty};
            }
            if(count>0)
            {
                string title=run.Source.Deep ? $"无相冥渊第{run.Source.Stage}狱奖励" :
                    run.Depth switch {10=>"无相冥渊最深层奖励",>=8=>"无相冥渊深层奖励",_=>"无相冥渊中层奖励"};
                string detail=extra>0 ? $"含优享礼遇特权额外奖励 {extra} 个。" :
                    run.Source.Deep ? "获得无相冥渊通关奖励。" : $"已通过无相冥渊第 {run.Depth} 层。";
                QueueAuctionMail(change.Added,row.Id,row.AccountId,"无相冥渊",title,detail,0,0,[(item,(long)count)]);
            }
            change.Added.Festivals[row.AccountId]=before with {Abaddon=book};
            // Record only a winning stage, in the same transaction as its result and mail.
            string next=final ? TitleBook.Advance(row,row.StateJson,7011u+run.Source.Stage) : row.StateJson;
            if(next!=row.StateJson)
            {
                var edit=new CharStore.AuctionEdit(row,row with {StateJson=next});
                if(!CommitAuctionChange(state,change,edit)) return false;
                ApplyTicketRow(s,edit.After);
            }
            else if(!CommitAuctionChange(state,change)) return false;
            run.Persisted=Math.Max(run.Persisted,run.Depth);
            if(final) run.Published=true;
        }
        finally { _auctionLock.Release(); }
        if(count>0)
        {
            await AlarmMailboxAsync(row.Id);
            var notice=new byte[84];
            BitConverter.GetBytes(item).CopyTo(notice,0);
            BitConverter.GetBytes(count).CopyTo(notice,4);
            await SendAsync(stream,s,0,1723,notice,"abaddon-mail1723");
            string more=extra>0 ? $"（含礼遇 {extra} 个）" : "";
            await ActivityTextAsync(stream,s,$"无相冥渊 · {FestivalName((int)item)} ×{count}{more} 已寄到邮箱");
        }
        if(final)
        {
            var clear=new byte[12];
            BitConverter.GetBytes(run.Elapsed).CopyTo(clear,0);
            BitConverter.GetBytes(best).CopyTo(clear,4);
            clear[8]=(byte)(record?1:0);
            await SendAsync(stream,s,0,1724,clear,"abaddon-result1724");
            if(count==0) await ActivityTextAsync(stream,s,"无相冥渊 · 今日相应奖励已领，本次保留通关记录。");
        }
        await PublishAbaddonAsync(stream,s);
        return true;
    }

    private async Task UseAbaddonTicketAsync(Stream stream,GameSession s,ushort slot,uint instance)
    {
        CharRow? saved=null;
        if(!_store.PostgresUp && CurrentPlayer(s) && s.Phase=="Town" && s.SpecialRunPartyId==0 &&
           s.SpecialRunKind==0 && s.Selected is {} row)
        {
            var state=await EnsureAuctionStateAsync();
            await _auctionLock.WaitAsync();
            try
            {
                var before=ReadFestival(state,row.AccountId);
                var book=before.Abaddon.On(FestivalDay(DateTimeOffset.UtcNow));
                if(CurrentPlayer(s) && row==s.Selected && book!=null &&
                   book.Deep.TryGetValue(row.Id,out var member) && member.Received && member.Paid &&
                   CharStore.DebitAbaddonTicket(row,slot) is {} debit)
                {
                    var change=BeginAuctionChange(state);
                    var reset=member with {Paid=false,Received=false};
                    change.Added.Festivals[row.AccountId]=before with {Abaddon=book with {Deep=new(book.Deep){[row.Id]=reset}}};
                    if(CommitAuctionChange(state,change,debit))
                    {
                        saved=debit.After;
                        ApplyTicketRow(s,saved);
                    }
                }
            }
            finally { _auctionLock.Release(); }
        }
        if(saved==null)
        {
            await SendAsync(stream,s,1,44,Packets.Fail(20),"abaddon-ticket-unavailable44");
            await ActivityFeedbackAsync(stream,s,"无相冥渊 · 当天领取第3至5狱通关奖励后，才能在城镇使用。未扣除入场券。");
            return;
        }
        var packet=new List<byte>{1};
        Wire.PutU16(packet,slot);
        packet.Add(0);
        Wire.PutU32(packet,instance);
        Wire.PutU32(packet,10316420);
        await SendAsync(stream,s,1,44,packet.ToArray(),"abaddon-ticket44");
        long left=CharStore.GetInventory(saved).FirstOrDefault(i=>i.Slot==slot && i.ItemId==10316420).Count;
        await SendAsync(stream,s,0,14,Packets.UpdateItem14(slot,left>0?10316420L:uint.MaxValue,left),"abaddon-ticket14");
        await PublishAbaddonAsync(stream,s);
        await ActivityFeedbackAsync(stream,s,"无相冥渊 · 第3至5狱已追加1次奖励机会，下次入场消耗10点疲劳值。");
    }
}
