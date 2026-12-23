#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;

namespace FreshRoot;

public sealed partial class GameServer
{
    // N2162: twenty individual clear flags, then a four-byte reward count.
    // The selector highlights the first zero and shows at most three icons.
    private async Task PublishForestAsync(Stream stream,GameSession s)
    {
        if (_store.PostgresUp || !CurrentPlayer(s) || s.Selected is not {Level:>=1} row ||
            !VisibleTogether(WorldTreeStory.PortalEvent,4188))return;
        var state=await EnsureAuctionStateAsync();
        var data=new byte[24];
        await _auctionLock.WaitAsync();
        try
        {
            if (s.Selected!=row || !CurrentPlayer(s) ||
                !VisibleTogether(WorldTreeStory.PortalEvent,4188))return;
            var record=ReadFestival(state,row.AccountId);
            var forest=record.Forest;
            int day=FestivalDay(DateTimeOffset.UtcNow);
            if (forest.Day>day || forest.Chances is <0 or >ElfForest.Capacity) return;
            if (forest.Day<0 && forest.Revision==0 && forest.Cleared==0 &&
                forest.FirstSent==0 && forest.Chances==0 && forest.LastRun==Guid.Empty &&
                s.Phase=="Town" && s.ForestRun==null)
            {
                // Start accumulating on first display, even when the first
                // visit doesn't result in a clear. This is not a paid entry.
                var change=BeginAuctionChange(state);
                forest=forest with { Day=day,Chances=ElfForest.Daily };
                change.Added.Festivals[row.AccountId]=record with {Forest=forest};
                if (!VisibleTogether(WorldTreeStory.PortalEvent,4188) ||
                    !CommitAuctionChange(state,change))return;
            }
            for (int stage=0;stage<20;stage++)
                if ((forest.Cleared & (1u<<stage))!=0) data[stage]=1;
            BitConverter.GetBytes(forest.Available(day)).CopyTo(data,20);
        }
        finally { _auctionLock.Release(); }
        if (s.Selected==row && CurrentPlayer(s) && VisibleTogether(WorldTreeStory.PortalEvent,4188))
            await SendAsync(stream,s,0,2162,data,"forest-progress2162");
    }

    private async Task<ElfForest.Run?> BeginForestAsync(GameSession s, ElfForest.Stage stage, byte difficulty)
    {
        if (!CurrentPlayer(s) || !InElfTown(s) || s.Selected is not { Level: >=1 } row ||
            row.AccountId != s.Account || difficulty != 0 || s.PartyId != 0 || s.SpecialRunKind != 0 ||
            s.SpecialRunPartyId != 0 || s.MiangRun != null || s.GrowthRun != null ||
            s.AccelerationRun != null || s.ForestRun != null || _store.PostgresUp) return null;
        var state = await EnsureAuctionStateAsync();
        await _auctionLock.WaitAsync();
        try
        {
            if (s.Selected != row || !InElfTown(s) || !CurrentPlayer(s) ||
                !VisibleTogether(WorldTreeStory.PortalEvent,4188)) return null;
            var old = ReadFestival(state,row.AccountId).Forest;
            if (!stage.Unlocked(old.Cleared) || old.Day > FestivalDay(DateTimeOffset.UtcNow)) return null;
            return new(row.AccountId,row.Id,stage,old.Revision);
        }
        finally { _auctionLock.Release(); }
    }

    private bool ForestActive(GameSession s, ElfForest.Run run) =>
        s.Phase == "Dungeon" && CurrentPlayer(s) && run.Matches(s) && run.Timely &&
        !s.PlayerDead && !s.SettlementStarted && VisibleTogether(WorldTreeStory.PortalEvent,4188);

    // N3 updates the registered player (309506C). A zero state stops the
    // native room request before C45 (2A9220E). C191 can supply it first.
    private async Task PublishForestUserStateAsync(Stream stream, GameSession s, ElfForest.Run run)
    {
        if (run.UserStatePublished || !ReferenceEquals(s.ForestRun,run) ||
            !CurrentPlayer(s) || !run.Matches(s) || s.Phase is not ("DungeonSelect" or "Dungeon")) return;
        var state = S100LogBytes.DungeonOp3.ToArray();
        System.Buffers.Binary.BinaryPrimitives.WriteUInt16LittleEndian(state.AsSpan(1), (ushort)run.Character);
        await SendAsync(stream,s,0,3,state,"forest-user-state3");
        run.UserStatePublished = true;
    }

    private async Task MoveForestAsync(Stream stream, GameSession s, byte[] body)
    {
        if (body.Length >= 2 && s.ForestRun is {} run && ForestActive(s,run))
        {
            var rooms = run.Stage.Rooms;
            int index = run.Stage.Destination(s.Room,body[0],body[1]);
            var here = rooms[s.Room];
            bool cleared = here.Monster == 0 ||
                (s.KilledByMap.TryGetValue(here.Map,out var done) && done.Contains(ElfForest.Actor(s.Room)));
            if (index >= 0 && cleared)
            {
                s.Room = index;
                s.MapId = rooms[index].Map;
                run.ThrownAt = 0;
                s.RoomKills.Clear();
                s.KilledByMap.TryGetValue(s.MapId,out var killed);
                await SendAsync(stream,s,1,45,Packets.Ack(),"forest-move45");
                await SendAsync(stream,s,0,29,StartMapFor(s,s.MapId,killed),"forest-map29");
                return;
            }
        }
        await SendAsync(stream,s,1,45,Packets.Fail(20),"forest-no-move45");
    }

    // 不给普通经验、翻牌、战令击杀或关卡掉落。终点用本关 .map 的 dummy + boss。
    private async Task ForestDeathAsync(Stream stream, GameSession s, byte[] body)
    {
        if (s.ForestRun is not {} run || body.Length < 4 || !run.Matches(s) ||
            !CurrentPlayer(s) || s.Phase != "Dungeon") return;
        uint actor = BitConverter.ToUInt32(body,0);
        if (actor==ElfForest.SpiceObject)
        {
            await CollectForestSpiceAsync(stream,s,run,body);
            return;
        }
        var room = run.Stage.Rooms[s.Room];
        if (actor != ElfForest.Actor(s.Room) || room.Monster == 0 || QuestObjects.IsObjectReport(body)) return;
        if (room.Monster==ElfForest.SpiceMonster && run.ThrownAt!=s.MapId)
        {
            if (ForestActive(s,run))
                await ActivityFeedbackAsync(stream,s,"精灵之森 · 这只怪物需要精灵香料，请先在有宝罐的房间取得。");
            return;
        }
        if (!s.KilledByMap.TryGetValue(s.MapId,out var dead))
            s.KilledByMap[s.MapId] = dead = new HashSet<uint>();
        if (!dead.Contains(actor))
        {
            if (!ForestActive(s,run)) return;
            dead.Add(actor);
            s.RoomKills.Add(actor);
            await DirectModDropsAsync(stream,s,actor);
            if (room.Goal && room.Map == run.Stage.Finish)
            {
                run.Clock.Stop();
                run.Won = true;
                s.SettlementStarted = true;
            }
        }
        if (run.Won && !run.Paid && !await SaveForestClearAsync(s,run))
        {
            if (CurrentPlayer(s))await ActivityFeedbackAsync(stream,s,run.Won
                ? "精灵之森 · 本次结算尚未保存，请重试结算。"
                : "精灵之森 · 活动或账号进度已变化，本次未扣奖励次数，请返回城镇。");
            return;
        }
        await SendAsync(stream,s,0,38,[(byte)actor,(byte)(actor>>8),0,0,0,0,255,0,0],"forest-defeat38");
        if (!run.Won || s.Op31Sent) return;
        await SendAsync(stream,s,0,31,new byte[1],"forest-finish31");
        s.Op31Sent = true;
        if (run.Paid) await PublishWorldTree03Async(stream,s);
    }

    private async Task<bool> SaveForestClearAsync(GameSession s, ElfForest.Run run)
    {
        if (!run.Won || !run.Matches(s) || s.PlayerDead || s.Selected is not {} row ||
            row.AccountId != run.Account || s.MapId != run.Stage.Finish) return false;
        if (run.Paid) return true;
        var state = await EnsureAuctionStateAsync();
        long mailed = 0;
        await _auctionLock.WaitAsync();
        try
        {
            if (!CurrentPlayer(s) || s.Selected != row || s.ForestRun != run || !run.Matches(s)) return false;
            var current = ReadFestival(state,row.AccountId);
            var p = current.Forest;
            if (p.LastRun == run.Id) return run.Paid = true;
            int day = FestivalDay(DateTimeOffset.UtcNow);
            var visible = Activities.VisibleEventIds();
            // 另一个角色已结算、时钟回退或活动结束时不能覆盖新进度，也要允许返回城镇。
            bool CancelClear()
            {
                s.SettlementStarted = false;
                run.Won = false;
                s.PlayerDead = true;
                _log.Write($"forest-clear-cancelled dungeon={run.Stage.Dungeon} char={row.Id}");
                return false;
            }
            if (!visible.Contains((ushort)4188) || !visible.Contains(WorldTreeStory.PortalEvent) ||
                current.FinishForest(run,day,visible.Contains((ushort)4182)) is not {} award)
                return CancelClear();
            // Keep the account's stage, reward chance and mail in the same commit.
            var change = BeginAuctionChange(state);
            change.Added.Festivals[row.AccountId] = award.Next;
            if (award.Box>0)
            {
                long box=award.Box;
                var mail=QueueAuctionMail(change.Added,row.Id,row.AccountId,"格鲁芬","精灵之森大冒险",
                    $"第 {run.Stage.Index+1} 关的奖励已送达。",0,0,[(box,1L)]);
                if (!LimitActivityMail03(Activities.Read(),4188,box,mail)) return CancelClear();
            }
            if (!CommitAuctionChange(state,change)) return false;
            run.Paid = true;
            mailed = award.Box;
        }
        finally { _auctionLock.Release(); }
        if (mailed>0) await AlarmMailboxAsync(row.Id);
        if (s.Stream!=null && s.Selected?.Id==row.Id && CurrentPlayer(s))
        {
            await PublishForestAsync(s.Stream,s);
            await ActivityFeedbackAsync(s.Stream,s,mailed>0
                ? $"精灵之森 · {FestivalName(mailed)} ×1 已寄到邮箱"
                : $"精灵之森 · 第{run.Stage.Index+1}关已通过。奖励次数已用完，每天6点补1次，最多3次。");
        }
        return true;
    }

    private async Task FinishForestAsync(Stream stream, GameSession s)
    {
        if (s.ForestRun is not { Won:true } run || s.SettlementPublished || !s.SettlementStarted) return;
        bool retry=!run.Paid;
        if (!await SaveForestClearAsync(s,run))
        {
            if (CurrentPlayer(s)) await ActivityFeedbackAsync(stream,s,run.Won
                ? "精灵之森 · 奖励尚未保存，请再次结算或重试回城。"
                : "精灵之森 · 活动或账号进度已变化，本次未扣奖励次数，请返回城镇。");
            return;
        }
        if (retry) await PublishWorldTree03Async(stream,s);
        s.CardRound = null;
        s.AutoCardDue = default;
        s.FreeCardClaimed = true;
        s.SettlementPublished = true;
        // 本版 dgn 的 result board 和 reward card 均为 0。
        await SendAsync(stream,s,0,261,new byte[] {1},"forest-return261");
    }
}
