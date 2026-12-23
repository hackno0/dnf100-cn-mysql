#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Threading.Tasks;

namespace FreshRoot;

internal static partial class NeoDimensionCN
{
    internal static readonly uint[] Quests=[8891,8892,8893];
    internal static bool Jar(long id) => id is BeginnerJar or ShopJar;
    internal static Relic OpenJar(long source)
    {
        if (source==BeginnerJar) return Items[RandomNumberGenerator.GetInt32(28)];
        if (source!=ShopJar) throw new ArgumentOutOfRangeException(nameof(source));
        int ticket=RandomNumberGenerator.GetInt32(Items.Sum(r=>r.Weight));
        foreach (var relic in Items)
            if ((ticket-=relic.Weight)<0) return relic;
        throw new InvalidDataException("无可用的次元罐奖励");
    }
}

public sealed partial class CharStore
{
    internal bool CanSelectNeo(CharRow? row) => !PostgresUp && row is {Level:>=100} &&
        ActivitySwitches.Enabled(NeoDimensionCN.Event) && AccountCompletedQuests(row).Contains(8891u);
    internal static AuctionEdit? UseNeoItem(CharRow row,ushort slot,long item)
    {
        if ((!NeoDimensionCN.Jar(item) && !NeoDimensionCN.Tickets.ContainsKey(item)) ||
            !AllowedBagPosition(row,item,slot) || LockedInBag(row,slot)) return null;
        var root=PrepareBagRemoval(row,[(0u,slot,item,1L)],out var bag);
        if (root==null || WriteReceivedItems(row,root.ToJsonString(),bag) is not {} saved) return null;
        return new(row,row with { StateJson=saved });
    }
}

public sealed partial class GameServer
{
    private sealed partial record Festival
    {
        public NeoDimensionCN.Book? Neo {get;init;}
    }
    private bool NeoChannel(GameSession s) => _table?.Endpoints.Any(e=>
        e.Port==s.GamePort && e.Def.Type==NeoDimensionCN.Channel)==true;
    private bool NeoOpen(GameSession s) => !_store.PostgresUp && CurrentPlayer(s) &&
        s.Selected is {Level:>=100} && Activities.Enabled(NeoDimensionCN.Event);
    private bool NeoUnlocked(GameSession s) => NeoOpen(s) && s.Selected is {} row &&
        CharStore.GetCompletedQuests(row).Contains(8891u);
    private bool NeoConversation(GameSession s,uint quest,bool accepting=false)
    {
        // 第二段在旅馆接取，在船中完成。等级变化后按原版替代 NPC 表保持同一进度。
        bool ship=quest==8893 || quest==8892 && !accepting;
        return NeoOpen(s) && s.Selected is {} owner && QuestCatalog.RequirementsMet(owner,quest) &&
            NeoDimensionCN.AtCaptain(s,ship) && (!ship || NeoChannel(s));
    }

    private async Task<NeoDimensionCN.Book?> CurrentNeoBookAsync(GameSession s)
    {
        if (!NeoUnlocked(s) || s.Selected is not {} row) return null;
        var state=await EnsureAuctionStateAsync();
        await _auctionLock.WaitAsync();
        try
        {
            if (s.Selected!=row || !NeoUnlocked(s)) return null;
            var old=ReadFestival(state,row.AccountId);
            int day=FestivalDay(DateTimeOffset.UtcNow);
            if (old.Neo is {} saved && saved.Day>day) return null;
            if (old.Neo is {} current && current.Day==day) return current;
            var book=(old.Neo ?? new NeoDimensionCN.Book()).ForDay(day);
            var change=BeginAuctionChange(state);
            change.Added.Festivals[row.AccountId]=old with {Neo=book};
            return CommitAuctionChange(state,change) ? book : null;
        }
        finally { _auctionLock.Release(); }
    }

    private async Task PublishNeoAsync(Stream stream,GameSession s)
    {
        if (s.Selected is not {} row || !NeoUnlocked(s)) return;
        if (await CurrentNeoBookAsync(s) is {} book && s.Selected==row && NeoUnlocked(s))
            await SendAsync(stream,s,0,2144,book.Info(row.Id),"neo-dimension2144");
    }

    private async Task HandleNeoAsync(Stream stream,GameSession s,ushort command,byte[] body)
    {
        var owner=s.Selected;
        string message="请在魂·异界专属频道的城镇里操作。";
        string receipt="";
        bool allowed=NeoUnlocked(s) && NeoChannel(s) && s.Phase=="Town";
        bool ok=allowed && await FestivalOperationAsync(stream,s,NeoDimensionCN.Event,(row,old,day)=>
        {
            if (owner!=row || !NeoUnlocked(s) || !NeoChannel(s) || old.Neo==null || old.Neo.Day>day)
                return null;
            var result=NeoDimensionCN.Apply(old.Neo.ForDay(day),row.Id,command,body,out message);
            if (result==null) return null;
            receipt=result.Text;
            int fragments=result.Pieces;
            var credit=fragments==0 ? null : _store.FestivalCredit(row,NeoDimensionCN.Fragment,fragments);
            message="次元操作没有保存，请重新打开窗口后再试。";
            if (fragments>0 && credit==null) return null;
            return new(old with {Neo=result.After},credit,[]);
        });
        if (owner==null || !CurrentPlayer(s) || s.Selected?.Id!=owner.Id) return;
        // 1940、1941 直接用 N2144 刷新。另三条确认的首字节之后是业务结果和附加数据。
        if (command is 1938 or 1939 or 1942)
        {
            var answer=new byte[command switch {1938=>5,1939=>9,_=>6}];
            answer[0]=1;
            answer[1]=(byte)(ok?0:!NeoChannel(s)?1:s.Phase!="Town"?5:4);
            await SendAsync(stream,s,1,command,answer,"neo-action");
        }
        await PublishNeoAsync(stream,s);
        if (ok) message=receipt;
        if (s.Selected?.Id==owner.Id && !string.IsNullOrEmpty(message))
            await ActivityFeedbackAsync(stream,s,"魂·异界 · "+message);
    }

    private async Task OpenNeoRelicAsync(Stream stream,GameSession s,ushort slot,long item,byte[]? use)
    {
        var owner=s.Selected;
        string failure="请完成“圣者之鸣号的来访者”，在活动开放时回城使用。";
        NeoDimensionCN.Relic? prize=null;
        bool ok=NeoUnlocked(s) && await FestivalOperationAsync(stream,s,NeoDimensionCN.Event,(row,old,day)=>
        {
            if (row!=owner || old.Neo?.Day>day || !NeoUnlocked(s)) return null;
            failure="请确认所选物品仍在消耗品栏且未锁定。";
            var paid=CharStore.UseNeoItem(row,slot,item);
            if (paid==null) return null;
            var book=(old.Neo ?? new NeoDimensionCN.Book()).ForDay(day);
            prize=NeoDimensionCN.Jar(item) ? NeoDimensionCN.OpenJar(item) : NeoDimensionCN.Tickets[item];
            failure="该种遗物已满，请先在遗物栏整理，原物品已保留。";
            var next=book.Store(prize.Code);
            if (next==null) return null;
            failure="物品没有扣除，请回城后再试。";
            return new(old with {Neo=next},paid,[]);
        });
        if (!ok || prize==null)
        {
            await SendAsync(stream,s,1,(ushort)(use==null?27:44),Packets.Fail(20),"neo-jar-denied");
            if (owner!=null && CurrentPlayer(s) && s.Selected?.Id==owner.Id)
                await ActivityFeedbackAsync(stream,s,"魂·异界 · "+failure);
            return;
        }
        if (owner==null || s.Selected?.Id!=owner.Id || !CurrentPlayer(s)) return;
        // PVF [getitem use action]：用原消耗品显示开罐所得，只结算到账号遗物栏，不能再留一件可用的副本。
        if (use==null)
        {
            var result=new List<byte>{1};
            Wire.PutU16(result,slot);
            result.AddRange(Packets.UpdateItem14(slot,prize.Ticket,1).AsSpan(3).ToArray());
            Wire.PutU32(result,0);
            await SendAsync(stream,s,1,27,result.ToArray(),"neo-jar27");
        }
        else await SendGrowthUseAckAsync(stream,s,slot,item,use);
        await SendGrowthSupplyAsync(stream,s,slot,item);
        await PublishNeoAsync(stream,s);
        await ActivityFeedbackAsync(stream,s,$"魂·异界 · {prize.Name} ×1 已存入账号遗物栏。在专属频道按 M 查看。");
    }
}
