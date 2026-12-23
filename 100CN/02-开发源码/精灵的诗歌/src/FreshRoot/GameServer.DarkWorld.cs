#nullable enable
using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;

namespace FreshRoot;

public sealed partial class GameServer
{
    // 单机按账号模拟大区进度。目标等于原表一轮二十层的总贡献，与内置表的 110 一致。
    private static readonly int DarkTarget=DarkDimensionCN.Courtyard.Sum(x=>x.Group);
    private const int DarkVictoryBox=490016959, DarkAttendanceBox=490016960;
    private sealed record DarkRound(int Owner,int Points,bool Paid);

    private static int DarkNextFloor(DarkBook book,int week,int character)
    {
        int cleared=book.Characters.GetValueOrDefault(((long)week<<32)|(uint)character)?.Sequence??-1;
        if (cleared==-1)
            cleared=book.WindowWeek==week && book.WindowCharacter==character ? book.Completed : 0;
        return cleared switch { >=0 and <20=>cleared+1, 20=>1, _=>0 };
    }

    private static long DarkResetAt(int week)
    {
        var thursday=DateOnly.FromDayNumber((week+1)*7+3).ToDateTime(new TimeOnly(6,0));
        return new DateTimeOffset(thursday,TimeSpan.FromHours(8)).ToUnixTimeSeconds();
    }

    private static bool QueueDarkBox(AuctionState draft,CharRow recipient,long item)
    {
        var offer=DarkDimensionCN.Rewards.Single(x=>x.Item==item);
        var body=item switch
        {
            DarkVictoryBox=>"成功阻截黑色魔物，获得本周阻截成功奖励。",
            DarkAttendanceBox=>"上周参与了黑色魔物的庭院，获得阻截参与奖励。",
            _=>"突破黑色魔物的庭院获得的礼盒。"
        };
        var mail=QueueAuctionMail(draft,recipient.Id,recipient.AccountId,
            "冥域时空",FestivalName(item),body,0,0,[(offer.Item,(long)offer.Count)]);
        // 以投递时刻计算本次附件的周四删除线。跨周结算不能写一封已过期的信。
        var delivered=DateTimeOffset.FromUnixTimeSeconds(mail.CreatedAt);
        mail.ExpiresAt=Math.Min(DarkResetAt(DarkClock(delivered).Week),mail.CreatedAt+offer.Duration*86400L);
        return mail.ExpiresAt>mail.CreatedAt;
    }

    private async Task PublishDarkWorldAsync(Stream stream,GameSession s,bool closing=false)
    {
        if (!CurrentPlayer(s) || s.Selected is not {} row || _store.PostgresUp) return;
        if (closing && !VisibleTogether(2552))
        {
            if (DarkChannel(s))
                await SendAsync(stream,s,0,1933,new byte[20],"dark-world-closed1933");
            return;
        }
        if (!VisibleTogether(2552)) return;
        var state=await EnsureAuctionStateAsync();
        var mailed=new List<CharRow>();
        DarkBook? book;
        int week;
        await _auctionLock.WaitAsync();
        try
        {
            if (!CurrentPlayer(s) || s.Selected!=row || !VisibleTogether(2552)) return;
            var now=DateTimeOffset.UtcNow;
            week=DarkClock(now).Week;
            var before=ReadFestival(state,row.AccountId);
            book=before.Dark.On(FestivalDay(now));
            if (book==null) return;
            // 新周进城才结算未达标的旧周。战斗中不抢先结算，避免最后一层与跨周邮件相撞。
            if (s.Phase=="Town" && s.DarkRun==null)
            {
                var change=BeginAuctionChange(state);
                Dictionary<int,DarkRound>? rounds=null;
                foreach (var (prior,round) in book.Rounds)
                {
                    if (prior>=week || round.Paid || round.Points<=0 || round.Points>=DarkTarget) continue;
                    bool TookPart(CharRow c) => c.AccountId==row.AccountId &&
                        book.Characters.GetValueOrDefault(((long)prior<<32)|(uint)c.Id)?.Contribution>0;
                    var to=s.Roster.FirstOrDefault(c=>c.Id==round.Owner && TookPart(c)) ??
                        s.Roster.FirstOrDefault(TookPart);
                    if (to==null) continue;
                    if (!QueueDarkBox(change.Added,to,DarkAttendanceBox)) return;
                    rounds??=new Dictionary<int,DarkRound>(book.Rounds);
                    rounds[prior]=round with {Owner=to.Id,Paid=true};
                    mailed.Add(to);
                }
                if (rounds!=null) book=book with {Rounds=rounds};
                if (rounds!=null || (DarkShip(s) && book.Day!=before.Dark.Day))
                {
                    change.Added.Festivals[row.AccountId]=before with {Dark=book};
                    if (!CommitAuctionChange(state,change)) return;
                }
            }
        }
        finally { _auctionLock.Release(); }
        if (!CurrentPlayer(s) || s.Selected?.Id!=row.Id) return;
        foreach (var group in mailed.GroupBy(x=>x.Id))
        {
            await AlarmMailboxAsync(group.Key);
            await ActivityFeedbackAsync(stream,s,$"冥域时空 · 黑色魔物阻截参与礼盒 ×{group.Count()} 已寄到{group.First().Name}的邮箱");
        }
        if (!DarkShip(s) || s.Selected?.Id!=row.Id) return;
        int next=DarkNextFloor(book,week,row.Id);
        if (next==0) return;
        var current=book.Characters.GetValueOrDefault(((long)week<<32)|(uint)row.Id);
        int points=book.Rounds.GetValueOrDefault(week)?.Points??0;
        byte[] guard=new byte[2],board=new byte[20];
        BinaryPrimitives.WriteInt16LittleEndian(guard,(short)book.Guard);
        // 本版 N1933 依次为狩猎状态、该周结束秒、个人贡献、总进度、下一层号。
        BinaryPrimitives.WriteInt32LittleEndian(board,2);
        BinaryPrimitives.WriteUInt32LittleEndian(board.AsSpan(4),(uint)DarkResetAt(week));
        BinaryPrimitives.WriteInt32LittleEndian(board.AsSpan(8),(int)Math.Clamp(current?.Contribution??0,0,int.MaxValue));
        BinaryPrimitives.WriteInt32LittleEndian(board.AsSpan(12),Math.Clamp(points,0,DarkTarget));
        BinaryPrimitives.WriteInt32LittleEndian(board.AsSpan(16),next);
        await SendAsync(stream,s,0,1867,guard,"dark-guard1867");
        await SendAsync(stream,s,0,1933,board,"dark-world1933");
    }
}
