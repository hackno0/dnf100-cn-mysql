#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;

namespace FreshRoot;

// FIX-0001. Store a floor and its unpaid contents in a single change. Only the
// character who cleared the floor can turn those contents into a mailbox entry.
public sealed partial class GameServer
{
    private sealed partial record Festival
    {
        public GraveBook Grave {get;init;}=new();
    }

    private sealed record GraveRole(string Name,Guid Entry,int Best=0,int BonusVisits=0);
    private sealed record GraveDue(int Amount,uint Jar);
    private sealed record GraveBook
    {
        public int Week {get;init;}=-1;
        public int Total {get;init;}
        public Dictionary<int,GraveRole> Members {get;init;}=new();
        public Dictionary<int,int> Previous {get;init;}=new();
        public Dictionary<int,GraveDue> Due {get;init;}=new();

        // Unmailed items are debts to their original recipients, independent of
        // this week's six seats and coin allowance.
        public GraveBook? On(int week) => Week>week ? null : Week==week ? this :
            new GraveBook { Week=week,Due=Due,Previous=Week==week-1 ?
                Members.ToDictionary(p=>p.Key,p=>p.Value.Best) : new() };
    }

    private static int GraveWeek() => (FestivalDay(DateTimeOffset.UtcNow)-3)/7;

    private bool AtGraveGate(GameSession s) =>
        AtAbaddon(s) && s.Selected is { Level: >=100 } row && !IsAnyRaidChannel(s) &&
        QuestCatalog.EffectiveCompleted(row).Contains(3280u);

    private async Task<GraveTowerCN.Run?> EnterGraveAsync(Stream stream,GameSession s)
    {
        if(!AtGraveGate(s) || s.Selected is not {} row || s.DungeonId!=GraveTowerCN.Dungeon)
            return null;
        if(!await DeliverGraveAsync(stream,s,null)) return null;
        var state=await EnsureAuctionStateAsync();
        await _auctionLock.WaitAsync();
        try
        {
            if(!AtGraveGate(s) || s.Selected!=row) return null;
            var before=ReadFestival(state,row.AccountId);
            if(before.Grave.On(GraveWeek()) is not {} book || book.Due.ContainsKey(row.Id)) return null;
            if(!book.Members.TryGetValue(row.Id,out var member))
            {
                if(book.Members.Count>=GraveTowerCN.Seats) return null;
                member=new(row.Name,Guid.Empty);
            }
            var run=new GraveTowerCN.Run(row.Id,row.AccountId,book.Week);
            var changed=book with {Members=new(book.Members)
                {[row.Id]=member with {Name=row.Name,Entry=run.Entry}}};
            var change=BeginAuctionChange(state);
            change.Added.Festivals[row.AccountId]=before with {Grave=changed};
            return CommitAuctionChange(state,change) ? run : null;
        }
        finally { _auctionLock.Release(); }
    }

    private async Task PublishGraveAsync(Stream stream,GameSession s,bool recover=false)
    {
        if(_store.PostgresUp || !CurrentPlayer(s) || s.Selected is not {Level:>=100} row) return;
        if(recover && s.Grave==null && !await DeliverGraveAsync(stream,s,null))
            await ActivityFeedbackAsync(stream,s,"冥灵之塔奖励已保留，重新进入角色时会再次投递。");
        var state=await EnsureAuctionStateAsync();
        GraveBook? book;
        await _auctionLock.WaitAsync();
        try { book=ReadFestival(state,row.AccountId).Grave.On(GraveWeek()); }
        finally { _auctionLock.Release(); }
        if(book==null || !CurrentPlayer(s) || s.Selected?.Id!=row.Id || s.Account!=row.AccountId) return;
        var packet=new byte[243];
        int offset=0;
        foreach(var member in book.Members.Values.Take(GraveTowerCN.Seats))
        {
            GraveTowerCN.Name(packet,offset,member.Name);
            packet[offset+37]=(byte)Math.Clamp(member.Best,0,GraveTowerCN.Max);
            offset+=40;
        }
        BitConverter.GetBytes((ushort)book.Total).CopyTo(packet,240);
        if(!book.Members.ContainsKey(row.Id))
            packet[242]=(byte)Math.Clamp(book.Previous.GetValueOrDefault(row.Id),0,GraveTowerCN.Max);
        await SendAsync(stream,s,0,2052,packet,"grave-roster2052");
    }

    private async Task<bool> DeliverGraveAsync(Stream stream,GameSession s,GraveTowerCN.Run? run)
    {
        if(!CurrentPlayer(s) || _store.PostgresUp || s.Selected is not {} row ||
            (run!=null && !run.Matches(s))) return false;
        var state=await EnsureAuctionStateAsync();
        GraveDue? paid=null;
        await _auctionLock.WaitAsync();
        try
        {
            if(!CurrentPlayer(s) || s.Selected?.Id!=row.Id || s.Account!=row.AccountId ||
                s.Grave!=run) return false;
            var before=ReadFestival(state,row.AccountId);
            var book=before.Grave;
            if(run!=null && book.Week==run.Week &&
                (!book.Members.TryGetValue(row.Id,out var owner) || owner.Entry!=run.Entry)) return false;
            if(!book.Due.TryGetValue(row.Id,out paid)) return true;
            var items=new List<(long,long)>();
            if(paid.Amount>0) items.Add((GraveTowerCN.Coins,paid.Amount));
            if(paid.Jar>0) items.Add((paid.Jar,1));
            if(items.Count==0) return false;
            var due=new Dictionary<int,GraveDue>(book.Due);
            due.Remove(row.Id);
            var change=BeginAuctionChange(state);
            QueueAuctionMail(change.Added,row.Id,row.AccountId,"希莫娜","冥灵之塔",
                "冥灵之塔通关奖励已送达， 请查收~",0,0,items);
            change.Added.Festivals[row.AccountId]=before with {Grave=book with {Due=due}};
            if(!CommitAuctionChange(state,change)) return false;
        }
        finally { _auctionLock.Release(); }
        await AlarmMailboxAsync(row.Id);
        if(CurrentPlayer(s) && s.Selected?.Id==row.Id && s.Account==row.AccountId)
        {
            var list=new List<string>();
            if(paid.Amount>0) list.Add($"古旧的金色硬币 ×{paid.Amount}");
            if(paid.Jar>0) list.Add($"{FestivalName((int)paid.Jar)} ×1");
            await ActivityTextAsync(stream,s,$"冥灵之塔 · {string.Join("、",list)} 已寄至本角色邮箱。");
        }
        return true;
    }

    private async Task LoadGraveAsync(Stream stream,GameSession s)
    {
        if(!CurrentPlayer(s) || s.Grave is not {} run || !run.Matches(s) || run.Ended) return;
        s.Phase="Dungeon";
        run.OnLoad();
        await SendAsync(stream,s,1,37,Packets.Ack(),"grave-load37");
        await SendAsync(stream,s,0,30,new byte[5],"grave-ready30");
        if(run.PendingObject is {} report && run.Floor==0 && !s.PlayerDead)
        {
            run.PendingObject=null;
            await HandleGraveTowerQuestAsync(stream,s,GraveTowerCN.Dummy,report);
        }
    }

    private async Task<bool> NextGraveAsync(GameSession s,byte[] body)
    {
        if(!CurrentPlayer(s) || s.Grave is not {} run || !run.CanAdvance(s,body)) return false;
        var state=await EnsureAuctionStateAsync();
        await _auctionLock.WaitAsync();
        try
        {
            if(!CurrentPlayer(s) || !run.CanAdvance(s,body) || run.Week!=GraveWeek()) return false;
            var before=ReadFestival(state,run.Account);
            var book=before.Grave;
            if(book.Week!=run.Week || !book.Members.TryGetValue(run.Character,out var member) ||
               member.Entry!=run.Entry) return false;
            bool bonus=member.BonusVisits<GraveTowerCN.BonusChance && GraveTowerCN.Roll(GraveTowerCN.Chance);
            if(bonus)
            {
                // Once encountered, leaving the room cannot roll the encounter again.
                var next=book with {Members=new(book.Members)
                    {[run.Character]=member with {BonusVisits=member.BonusVisits+1}}};
                var change=BeginAuctionChange(state);
                change.Added.Festivals[run.Account]=before with {Grave=next};
                if(!CommitAuctionChange(state,change)) return false;
            }
            run.EnterNext(s,bonus);
            return true;
        }
        finally { _auctionLock.Release(); }
    }

    private async Task MoveGraveAsync(Stream stream,GameSession s,byte[] body)
    {
        if(!await NextGraveAsync(s,body) || s.Grave is not {} run)
        {
            await SendAsync(stream,s,1,45,Packets.Fail(20),"grave-denied45");
            if(s.Grave is {} old && old.Week!=GraveWeek() && CurrentPlayer(s))
                await ActivityFeedbackAsync(stream,s,"冥灵之塔已跨周，请回城领取已结算的奖励后重新进入。");
            return;
        }
        await SendAsync(stream,s,1,45,Packets.Ack(),"grave-move45");
        await SendAsync(stream,s,0,29,run.Map(),"grave-map29");
    }

    private async Task<byte[]?> SaveGraveFloorAsync(GameSession s,GraveTowerCN.Run run)
    {
        var state=await EnsureAuctionStateAsync();
        await _auctionLock.WaitAsync();
        try
        {
            if(!CurrentPlayer(s) || s.Selected is not {} row || !run.Matches(s) || run.Week!=GraveWeek() ||
                !run.Loaded || run.Floor!=run.Cleared+1 || s.PlayerDead || run.Ended) return null;
            var before=ReadFestival(state,row.AccountId);
            var book=before.Grave;
            if(book.Week!=run.Week || !book.Members.TryGetValue(row.Id,out var member) ||
                member.Entry!=run.Entry) return null;
            int floor=run.Floor;
            int room=Math.Max(0,GraveTowerCN.Limit-book.Total);
            int Credit(int amount)
            {
                int count=Math.Min(room,amount);
                room-=count;
                return count;
            }
            var choices=GraveTowerCN.FloorCoins[floor];
            bool fresh=floor>member.Best;
            int ordinary=fresh ? Credit(choices[Random.Shared.Next(choices.Length)]) : 0;
            int bonus=run.Bonus ? Credit(GraveTowerCN.BonusCoins) : 0;
            uint jar=run.Bonus && GraveTowerCN.Roll(GraveTowerCN.JarChance) ?
                GraveTowerCN.Jars[Random.Shared.Next(GraveTowerCN.Jars.Length)] : 0;
            int rank=floor/10-1;
            int extra=fresh && floor%10==0 && rank>=0 && rank<GraveTowerCN.RankCoins.Length ?
                Credit(GraveTowerCN.RankCoins[rank]) : 0;
            int count=ordinary+bonus+extra;
            var pending=book.Due.GetValueOrDefault(row.Id) ?? new GraveDue(0,0);
            if(jar!=0 && pending.Jar!=0) return null;
            var due=new Dictionary<int,GraveDue>(book.Due);
            if(count>0 || jar!=0)
                due[row.Id]=new(pending.Amount+count,jar!=0 ? jar : pending.Jar);
            var updated=member with {Best=Math.Max(floor,member.Best)};
            string next=floor%10==0 ?
                TitleBook.Advance(row,row.StateJson,7016u+(uint)floor/10) : row.StateJson;
            var change=BeginAuctionChange(state);
            change.Added.Festivals[row.AccountId]=before with {Grave=book with {
                Total=book.Total+count,Due=due,Members=new(book.Members){[row.Id]=updated}}};
            if(next!=row.StateJson)
            {
                var edit=new CharStore.AuctionEdit(row,row with {StateJson=next});
                if(!CommitAuctionChange(state,change,edit)) return null;
                ApplyTicketRow(s,edit.After);
            }
            else if((fresh || count>0 || jar!=0) && !CommitAuctionChange(state,change)) return null;
            if(extra>0) run.Rank[rank]=extra;
            run.MarkClear(s);
            return GraveTowerCN.StagePacket(row.Name,floor,updated.Best,book.Total+count,ordinary,bonus,jar);
        }
        finally { _auctionLock.Release(); }
    }

    private async Task GraveDefeatAsync(Stream stream,GameSession s,byte[] body)
    {
        if(body.Length<4 || s.Grave is not {} run || !CurrentPlayer(s) || !run.Matches(s) ||
            s.PlayerDead || s.SettlementStarted) return;
        uint actor=BitConverter.ToUInt32(body,0);
        if(QuestObjects.IsObjectReport(body))
        {
            if(run.Floor!=0 || actor!=GraveTowerCN.Dummy || !s.AcceptedQuests.Contains(12476u)) return;
            if(s.Phase=="DungeonSelect") run.PendingObject ??= body[..70];
            else await HandleGraveTowerQuestAsync(stream,s,actor,body);
            return;
        }
        if(!run.Loaded || s.Phase!="Dungeon" || run.Floor==0 || actor!=run.Actor ||
            run.Actors.Length!=1 || body.Length<38 || body[37]!=0) return;
        byte[]? stage=null;
        if(run.Cleared!=run.Floor)
        {
            if(run.Ended || run.Expired)
            {
                run.Ended=true;
                await ActivityFeedbackAsync(stream,s,"冥灵之塔 · 本层限时已到，已通关的楼层仍可结算。");
                return;
            }
            stage=await SaveGraveFloorAsync(s,run);
            if(stage==null)
            {
                await ActivityFeedbackAsync(stream,s,run.Week==GraveWeek() ?
                    "冥灵之塔 · 本层保存未完成，请重试。" : "冥灵之塔已跨周，请先回城结算。");
                return;
            }
        }
        await SendAsync(stream,s,0,38,[(byte)actor,(byte)(actor>>8),0,0,0,0,255,0,0],"grave-defeat38");
        // N2053 advances the client's floor. A replay must only acknowledge the actor.
        if(stage!=null)
        {
            await DirectModDropsAsync(stream,s,actor,run.Floor);
            await SendAsync(stream,s,0,2053,stage,"grave-floor2053");
        }
    }

    private async Task EndGraveAsync(Stream stream,GameSession s,byte[] body,bool results)
    {
        ushort command=(ushort)(results?1893:1892);
        if(s.Grave is not {} run || !CurrentPlayer(s) || !run.Matches(s) ||
            s.Phase!="Dungeon" || !run.Loaded ||
            (results ? body.Length!=13 : body.Length!=0))
        {
            await SendAsync(stream,s,1,command,Packets.Fail(20),"grave-end-denied");
            return;
        }
        // Neither death nor an early return can create a clear. Only already
        // committed floors contribute to the native score and the actual mail.
        run.Ended=true;
        if(!results)
        {
            await SendAsync(stream,s,1,1892,Packets.Ack(),"grave-end1892");
            return;
        }
        if(run.Result==null)
        {
            if(!await DeliverGraveAsync(stream,s,run))
            {
                await SendAsync(stream,s,1,1893,Packets.Fail(20),"grave-save-pending1893");
                await ActivityFeedbackAsync(stream,s,"冥灵之塔 · 奖励已保留，请重新结算或回城后重试。");
                return;
            }
            run.Result=GraveTowerCN.ResultPacket(run.Rank);
            s.SettlementStarted=true;
            s.SettlementPublished=true;
        }
        await SendAsync(stream,s,1,1893,run.Result,"grave-score1893");
    }
}
