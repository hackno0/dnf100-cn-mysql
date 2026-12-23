#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;

namespace FreshRoot;

internal static partial class DazzlementCN
{
    internal sealed class Run
    {
        internal readonly int Day,Depth,Character;
        internal readonly string Account;
        internal readonly Floor Floor;
        internal (int Item,int Count)[] Prizes=Array.Empty<(int,int)>();
        internal int Elapsed;
        internal readonly SirocoQuestChain.Layout Route;
        internal Run(CharRow row,int day,int depth,Floor floor)
        {
            Day=day;
            Depth=depth;
            Character=row.Id;
            Account=row.AccountId;
            Floor=floor;
            Route=new(0,floor.Dungeon,floor.Start,floor.End,0,
                floor.Start==floor.End
                    ? [new(floor.Start,0,0,false)]
                    : [new(floor.Start,0,0,false),new(floor.End,1,0,false)],0);
        }
        internal bool Active(GameSession s) => s.Dazzle==this && s.Selected?.Id==Character &&
            s.Selected.AccountId==Account && s.Account==Account && !s.PlayerDead &&
            s.SpecialRunKind==0 && s.SpecialRunPartyId==0 && s.PartyId==0 &&
            s.Phase=="Dungeon" && s.DungeonId==Floor.Dungeon && s.ActiveDungeonRoute==Route &&
            (s.MapId==Floor.Start || s.MapId==Floor.End) && !s.SettlementStarted && !s.SettlementPublished;

        internal bool CanMove(GameSession s,SirocoQuestChain.Room target) =>
            Active(s) && s.MapId==Floor.Start && target.Id==Floor.End && Floor.Start!=Floor.End &&
            Packets.BaseRoomMonsters(s.MapId).All(x=>
                s.KilledByMap.TryGetValue(s.MapId,out var killed) && killed.Contains(x.Item1));

        internal bool Won(GameSession s)
        {
            if(!Active(s) || s.MapId!=Floor.End || !s.KilledByMap.TryGetValue(s.MapId,out var killed)) return false;
            // The multiple [boss] maps require every boss. Map 450102 has
            // two dummy supports. Map 450106 has one hostile [ai character].
            var bosses=Packets.BaseRoomMonsters(s.MapId).Where(x=>x.Item4==3 ||
                (s.MapId==450106 && x.Item4==5 && x.Item2==1250)).ToArray();
            return bosses.Length>0 && bosses.All(x=>killed.Contains(x.Item1));
        }
    }
}

public sealed partial class GameServer
{
    // The five weekly seats are account-wide. Each character keeps their own
    // unclaimed boxes. Re-entering a failed floor gets today's same roll.
    private sealed record DazzleSeat(int Day,uint Dungeon,string Name);
    private sealed partial record Festival
    {
        public int DazzleWeek {get;init;}=-1;
        public Dictionary<int,DazzleSeat> DazzleSeats {get;init;}=new();
    }
    private bool DazzleGate(GameSession s) => AtAbaddon(s) && !IsAnyRaidChannel(s) &&
        s.Selected is {Level: >=95} && s.Dazzle==null;

    private async Task<DazzlementCN.Run?> EnterDazzlementAsync(GameSession s)
    {
        if(!DazzleGate(s) || s.Selected is not {} row) return null;
        var state=await EnsureAuctionStateAsync();
        await _auctionLock.WaitAsync();
        try
        {
            if(!DazzleGate(s) || s.Selected!=row) return null;
            int day=FestivalDay(DateTimeOffset.UtcNow),week=DazzlementCN.Week(day);
            var log=DazzlementCN.Read(row);
            var before=ReadFestival(state,row.AccountId);
            if(!log.CanEnter(day) || before.DazzleWeek>week) return null;
            var seats=before.DazzleWeek==week ? new Dictionary<int,DazzleSeat>(before.DazzleSeats)
                : new Dictionary<int,DazzleSeat>();
            if(!seats.TryGetValue(row.Id,out var seat) && seats.Count>=5) return null;
            if(seat!=null && seat.Day>day) return null;
            var floor=seat?.Day==day ? DazzlementCN.ById(seat.Dungeon) : DazzlementCN.PickFloor();
            if(floor==null) return null;
            var run=new DazzlementCN.Run(row,day,(log.Current(day)?.Depth??0)+1,floor);
            if(seat?.Day==day) return run;
            seats[row.Id]=new(day,floor.Dungeon,row.Name);
            var change=BeginAuctionChange(state);
            change.Added.Festivals[row.AccountId]=before with {DazzleWeek=week,DazzleSeats=seats};
            return CommitAuctionChange(state,change) ? run : null;
        }
        finally { _auctionLock.Release(); }
    }

    private async Task DazzleDefeatAsync(Stream stream,GameSession s,byte[] body)
    {
        if(body.Length<38 || body[37]!=0 || !CurrentPlayer(s) || s.Selected is not {} entered || s.Dazzle is not {} run ||
            !run.Active(s) || QuestObjects.IsObjectReport(body)) return;
        uint actor=BitConverter.ToUInt32(body,0);
        if(!Packets.BaseRoomMonsters(s.MapId).Any(x=>x.Item1==actor)) return;
        if(!s.KilledByMap.TryGetValue(s.MapId,out var killed)) s.KilledByMap[s.MapId]=killed=new();
        bool fresh=killed.Add(actor);
        bool won=run.Won(s);
        if(!fresh && !won) return;
        if(won)
        {
            var saved=_store.FinishDazzlement(s,run);
            if(saved==null)
            {
                killed.Remove(actor);
                await ActivityFeedbackAsync(stream,s,"眩惑之塔 · 本层尚未保存，请重试。");
                return;
            }
            var before=DazzlementCN.Read(entered).Current(run.Day);
            var box=DazzlementCN.Read(saved).Current(run.Day)!;
            var prizes=new List<(int Item,int Count)> { (DazzlementCN.FixedItem,box.Fixed-(before?.Fixed??0)) };
            prizes.AddRange(box.Items.Skip(before?.Items.Count??0).Select(x=>(x.Item,x.Count)));
            if(DazzlementCN.Keys(run.Depth)>DazzlementCN.Keys(run.Depth-1))
                prizes.Add((DazzlementCN.KeyItem,1));
            run.Prizes=prizes.ToArray();
            run.Elapsed=(int)Math.Clamp((DateTimeOffset.UtcNow-s.DungeonEnteredAt).TotalMilliseconds,0,int.MaxValue);
            ApplyTicketRow(s,saved);
            s.SettlementStarted=true;
        }
        await SendAsync(stream,s,0,38,EnemyGround(s,fresh,(ushort)actor,0,[]),"dazzlement-die38");
        if(!won) return;
        await SendAsync(stream,s,0,31,new byte[1],"dazzlement-clear31");
        await PublishDazzlementAsync(stream,s);
        await RefreshTowerTasksAsync(stream,s);
        bool key=DazzlementCN.Keys(run.Depth)>DazzlementCN.Keys(run.Depth-1);
        await ActivityFeedbackAsync(stream,s,$"眩惑之塔 · 已通关地下 {run.Depth} 层。"+
            (key ? "获得 1 把死神之钥。" : "")+"物品已存入贮藏箱，请在眩惑之塔贮藏箱中查看。");
    }

    private async Task DazzleResultAsync(Stream stream,GameSession s)
    {
        if(!CurrentPlayer(s) || s.Dazzle is not {} run || s.Selected?.Id!=run.Character ||
            s.Account!=run.Account || !s.SettlementStarted || s.SettlementPublished ||
            s.DungeonId!=run.Floor.Dungeon || s.MapId!=run.Floor.End ||
            DazzlementCN.Read(s.Selected).Last!=run.Day) return;
        s.CardRound=null;
        s.AutoCardDue=default;
        s.FreeCardClaimed=true;
        s.SettlementPublished=true;
        // The tower has a dedicated result dialog. Do not also open the ordinary card window.
        var result=new List<byte>();
        Wire.PutU32(result,(uint)run.Elapsed);
        Wire.PutU32(result,0); // no secondary score provided for this run
        result.Add(checked((byte)run.Prizes.Length));
        foreach(var p in run.Prizes)
        {
            Wire.PutU32(result,(uint)p.Item);
            Wire.PutU32(result,(uint)p.Count);
        }
        await SendAsync(stream,s,0,1595,result.ToArray(),"dazzlement-result1595");
    }
}
