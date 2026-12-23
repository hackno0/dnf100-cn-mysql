#nullable enable
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading.Tasks;
namespace FreshRoot;

internal static class SoulRushCN
{
    internal const uint Dungeon=337;
    internal const int Limit=120000;
    internal static string Today() => CharStore.FatigueDay(DateTimeOffset.UtcNow);
    internal static byte Rank(int p) => p switch {>=100=>4, >=65=>3, >=40=>2, >=20=>1, _=>0};

    // N1475. Both difficulty buttons compare the same first byte with ranks 1..4.
    internal sealed record State(string Day="", byte Paid=0, int Score=0, int Best=0, int HardScore=0, int HardBest=0)
    {
        internal State? On(string day)
        {
            if(Paid>4 || string.CompareOrdinal(Day,day)>0) return null;
            return Day==day ? this : this with {Day=day,Paid=0};
        }

        internal State Add(Run run)
        {
            int BestMs(int prior) => run.Grade<4 ? prior : prior==0 ? run.Millis : Math.Min(prior,run.Millis);
            var next=this with {Paid=Math.Max(Paid,run.Grade)};
            return run.Difficulty==1 ? next with {HardScore=Math.Max(HardScore,run.Points),HardBest=BestMs(HardBest)}
                : next with {Score=Math.Max(Score,run.Points),Best=BestMs(Best)};
        }

        internal byte[] Info()
        {
            var b=new List<byte>{Paid};
            foreach(int k in new[]{Score,Best,HardScore,HardBest}) b.AddRange(BitConverter.GetBytes(k));
            return b.ToArray();
        }
    }

    private readonly record struct Prize(uint Item,uint Count,int Weight);
    private static readonly Prize[][] Pools=[
        [new(10309100,10,3500),new(10309100,15,3000),new(10309100,20,2000),new(10309100,30,1500)],
        [new(10309100,10,1790),new(10309100,15,1500),new(10309100,20,1000),new(10309100,30,700),new(10309093,1,2570),new(10309098,1,2440)],
        [new(10309100,10,900),new(10309100,15,850),new(10309100,20,500),new(10309100,30,250),new(10309093,1,2670),new(10309098,1,2540),new(10309095,1,1130),new(10309096,1,270),new(10309097,1,890)],
        [new(10309093,1,3000),new(10309099,1,1400),new(10309098,1,2950),new(10309095,1,1310),new(10309096,1,310),new(10309097,1,1030)],
        [new(10309100,15,3500),new(10309100,20,3000),new(10309100,25,2000),new(10309100,35,1500)],
        [new(10309100,15,1790),new(10309100,20,1500),new(10309100,25,1000),new(10309100,35,700),new(10309093,1,2570),new(10309098,1,2440)],
        [new(10309100,15,900),new(10309100,20,850),new(10309100,25,500),new(10309100,35,250),new(10309093,1,2670),new(10309098,1,2540),new(10309095,1,1130),new(10309096,1,270),new(10309097,1,890)],
        [new(10309093,1,3000),new(10309099,1,1400),new(10309098,1,2790),new(10309095,1,1310),new(10309096,1,310),new(10313342,1,160),new(10309097,1,1030)],
    ];
    internal static (uint Item,uint Count) Pick(byte diff,int grade,int roll)
    {
        foreach(var p in Pools[diff*4+grade-1])
            if((roll-=p.Weight)<0) return (p.Item,p.Count);
        throw new InvalidDataException("bossrush weight");
    }

    internal readonly record struct Room(uint Mob,byte Type,uint Passive);
    private static Room[] Layout()
    {
        // MAP ids run down columns. N1476 and the client's soul counter index by y*5+x.
        uint[] mobs=[109007051,109007052,109007053,109007054,109007055,109007056,109007057,109007058,109007059,109007060,109007061,109007062,109007064,109007065,109007066,109007067,109007068,109007069,109007070,109007071,109007072,109007073,109007074,109007075];
        int[] places=Enumerable.Range(0,25).Where(i=>i!=12).ToArray();
        Random.Shared.Shuffle(mobs);
        Random.Shared.Shuffle(places);
        var rooms=new Room[25];
        for(int i=0;i<mobs.Length;i++)
            rooms[places[i]]=new(mobs[i],(byte)(i<4?2:i<12?1:0),i>=22 ? 109037848u : 0u);
        return rooms;
    }

    internal sealed class Run(CharRow row,byte difficulty,State entry)
    {
        private readonly Stopwatch clock=new();
        private readonly HashSet<int> cleared=new();
        internal readonly Room[] Rooms=Layout();
        internal readonly byte Difficulty=difficulty;
        internal readonly State Start=entry;
        internal int Index {get;private set;}=12;
        internal byte X => (byte)(Index%5);
        internal byte Y => (byte)(Index/5);
        internal uint MapId => 550125u+5u*X+Y;
        internal Room Here => Rooms[Index];
        internal ushort Actor => (ushort)(402+Index);
        internal bool Alive => Here.Mob!=0 && !cleared.Contains(Index);
        internal bool Loaded {get;private set;}
        internal int Points {get;private set;}
        internal byte Grade => Rank(Points);
        internal int Millis => (int)Math.Clamp(clock.ElapsedMilliseconds,1L,Limit);
        internal bool Ended => Grade==4 || clock.ElapsedMilliseconds>=Limit;
        internal (uint Item,uint Count)[]? Awards {get; private set;}
        internal bool ReportedFailure;
        internal bool Matches(GameSession s) => s.SoulRush==this && s.Selected?.Id==row.Id &&
            s.Account==row.AccountId && s.PartyId==0 && s.SpecialRunKind==0 && s.DungeonId==Dungeon &&
            s.DungeonDifficulty==Difficulty && s.MapId==MapId && s.Phase is "DungeonSelect" or "Dungeon";

        internal void Load()
        {
            if(!clock.IsRunning) clock.Start();
            Loaded=true;
        }

        internal bool Move(GameSession s,byte[] body)
        {
            if(!Matches(s) || !Loaded || Alive || s.PlayerDead || s.SettlementStarted || Ended ||
                body.Length<2 || body[0]>4 || body[1]>4 || Math.Abs(X-body[0])+Math.Abs(Y-body[1])!=1)
                return false;
            Index=body[0]+body[1]*5;
            s.MapId=MapId;
            s.Room=Index;
            s.RoomKills.Clear();
            Loaded=false;
            return true;
        }

        internal bool Defeat(GameSession s,byte[] body)
        {
            if(!Matches(s) || s.Phase!="Dungeon" || !Loaded || !Alive || s.PlayerDead || s.SettlementStarted ||
               body.Length<38 || BitConverter.ToUInt32(body)!=Actor || body[37]!=0 ||
               (body.Length>68 && body[68]==7 && BitConverter.ToUInt16(body,4)==ushort.MaxValue) ||
               Ended || !cleared.Add(Index)) return false;
            Points+=5*(Here.Type+1);
            s.RoomKills.Add(Actor);
            s.KilledByMap[MapId]=new(){Actor};
            s.Kills++;
            if(Grade==4) clock.Stop();
            return true;
        }

        internal void Plan()
        {
            clock.Stop();
            Awards??=Enumerable.Range(Start.Paid+1,Math.Max(0,Grade-Start.Paid))
                .Select(n=>Pick(Difficulty,n,Random.Shared.Next(10000))).ToArray();
        }

        internal byte[] DungeonInfo()
        {
            var b=new List<byte>(BitConverter.GetBytes(Rooms.Length));
            foreach(var r in Rooms)
            {
                Wire.PutU32(b,r.Mob);
                b.Add(r.Type);
                Wire.PutU32(b,r.Passive);
                Wire.PutU32(b,0); // reserved tail in each 13-byte record
            }
            return b.ToArray();
        }

        internal byte[] Map()
        {
            var b=Packets.StartMap(MapId,(uint)Random.Shared.Next(),null,placements:Alive ?
                [(Actor,Here.Mob,130,(byte)(Here.Type==2?3:Here.Type),0,255)] : []);
            b[0]=X;b[1]=Y;
            return b;
        }

        internal byte[] Result()
        {
            var b=new List<byte>{Difficulty,Grade};
            Wire.PutU32(b,(uint)Points);
            b.Add((byte)Awards!.Length);
            foreach(var p in Awards){Wire.PutU32(b,p.Item); Wire.PutU32(b,p.Count);}
            return b.ToArray();
        }
    }
}

public sealed partial class CharStore
{
    private const string SoulRushKey="soul_rush_cn";
    internal static SoulRushCN.State? SoulRushState(CharRow c,string day)
    {
        using var doc=JsonDocument.Parse(c.StateJson);
        var state=doc.RootElement.TryGetProperty(SoulRushKey,out var raw)
            ? raw.Deserialize<SoulRushCN.State>() : new SoulRushCN.State();
        return state?.On(day);
    }

    internal CharRow? FinishSoulRush(GameSession s,SoulRushCN.Run run)
    {
        if(PostgresUp || !run.Matches(s) || !run.Ended || run.Grade==0 || s.SettlementPublished ||
           s.Selected is not {} row || run.Awards==null || SoulRushState(row,run.Start.Day)!=run.Start)
            return null;
        // Persist the clear, received slots and paid rank together. Replays cannot redraw a paid tier.
        var state=PlanQuestAndTitleClear(row,s.DungeonId,s.DungeonDifficulty,
            EpicQuests.RaidResult.From(s),s.RaidTitles?.Finish(s),s.EntryPetSerial);
        state=PetProgress.Grow(row,state,s.EntryPetSerial,s.PetFatiguePaid);
        var list=run.Awards.Select(x=>((long)x.Item,(long)x.Count)).ToList();
        if(!AddQuestItems(row,GetInventory(row),list,ref state)) return null;
        var root=JsonNode.Parse(state)!.AsObject();
        root[SoulRushKey]=JsonSerializer.SerializeToNode(run.Start.Add(run));
        return CommitCharacterState(row,root.ToJsonString());
    }
}

public sealed partial class GameServer
{
    private bool MayEnterSoulRush(GameSession s,byte difficulty)
    {
        if(!AtAbaddon(s) || IsAnyRaidChannel(s) || s.Selected is not {Level:>=95} row || difficulty>1)
            return false;
        var done=QuestCatalog.EffectiveCompleted(row);
        return done.Contains(3280u) && done.Contains(6235u) &&
               (difficulty==0 || row.Level>=100 && done.Contains(6237u));
    }

    private async Task PublishSoulRushAsync(Stream stream,GameSession s)
    {
        if(s.Selected is {} row && MayEnterSoulRush(s,0) && CharStore.SoulRushState(row,SoulRushCN.Today()) is {} state)
            await SendAsync(stream,s,0,1475,state.Info(),"soul-rush-info1475");
    }

    private async Task LoadSoulRushAsync(Stream stream,GameSession s)
    {
        if(s.SoulRush is not {} run || !CurrentPlayer(s) || !run.Matches(s) ||
            s.SettlementStarted || run.Ended) return;
        s.Phase="Dungeon";
        run.Load();
        await SendAsync(stream,s,1,37,Packets.Ack(),"soul-rush-load37");
        await SendAsync(stream,s,0,30,new byte[5],"soul-rush-ready30");
    }

    private async Task MoveSoulRushAsync(Stream stream,GameSession s,byte[] body)
    {
        if(!CurrentPlayer(s) || s.SoulRush is not {} run || !run.Move(s,body))
        {
            await SendAsync(stream,s,1,45,Packets.Fail(20),"soul-rush-denied45");
            return;
        }
        await SendAsync(stream,s,1,45,Packets.Ack(),"soul-rush-move45");
        await SendAsync(stream,s,0,29,run.Map(),"soul-rush-map29");
    }

    private async Task DefeatSoulRushAsync(Stream stream,GameSession s,byte[] body)
    {
        if(!CurrentPlayer(s) || s.SoulRush is not {} run || !run.Defeat(s,body)) return;
        await SendAsync(stream,s,0,38,EnemyGround(s,true,run.Actor,0,[]),"soul-rush-death38");
        if(run.Ended) await SoulRushClockAsync(stream,s);
    }

    private async Task SoulRushClockAsync(Stream stream,GameSession s)
    {
        if(s.SoulRush is not {} run || !run.Ended || !run.Matches(s) || s.SettlementPublished ||
           s.Phase!="Dungeon" || !CurrentPlayer(s) || s.Selected is not {} row) return;
        s.SettlementStarted=true;
        run.Plan();
        if(run.Grade>0)
        {
            if(_store.FinishSoulRush(s,run) is not {} saved)
            {
                if(!run.ReportedFailure)
                {
                    run.ReportedFailure=true;
                    await ActivityFeedbackAsync(stream,s,"灵魂之冢 · 奖励未保存，请整理背包后再结算。直接回城将放弃本局。");
                }
                return;
            }
            ApplyTicketRow(s,saved);
            s.SettlementPublished=true;
            await SendQuestInventoryChangesAsync(stream,s,row,saved);
            await SendAsync(stream,s,0,561,Packets.ActiveQuestList(QuestCatalog.EffectiveAccepted(saved,s.AcceptedQuests),saved),"soul-rush-clear561");
        }
        s.SettlementPublished=true;
        s.FreeCardClaimed=true;
        s.CardRound=null;
        s.AutoCardDue=default;
        await SendAsync(stream,s,0,1477,run.Result(),"soul-rush-result1477");
        if(run.Grade>0)
            await SendAsync(stream,s,0,1475,run.Start.Add(run).Info(),"soul-rush-paid1475");
    }
}
