#nullable enable
using System;
using System.IO;
using System.Linq;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;

namespace FreshRoot;

internal sealed class OrdinaryPartyRun(uint party,GameSession[] members,DateTimeOffset entered)
{
    internal readonly Guid Token=Guid.NewGuid();
    internal readonly uint Party=party;
    internal readonly List<GameSession> Members=[..members];
    internal readonly DateTimeOffset Entered=entered;
}

public sealed partial class GameServer
{
    private sealed class OrdinaryEntryBatch(OrdinaryPartyRun run)
    {
        internal readonly OrdinaryPartyRun Run=run;
        internal bool Preparing=true;
        internal readonly Dictionary<GameSession,CharRow> Plans=[];
        internal readonly Dictionary<GameSession,SirocoQuestChain.Layout[]> Routes=[];
        internal SirocoQuestChain.Layout? Route;
        internal uint WisdomBossMap;
    }
    private readonly AsyncLocal<OrdinaryEntryBatch?> _ordinaryEntry=new();
    private readonly AsyncLocal<GameSession?> _ordinaryDispatch=new();

    // The dedicated runs retain their own admissions and mechanics. This path
    // supplies the missing shared scene for the ordinary CN100 WDM/DGN routes.
    private static bool OrdinaryPartySelection(GameSession s,uint dungeon) =>
        s.SpecialRunKind==0 && s.SpecialRunPartyId==0 &&
        (dungeon is 10 or 11 || StoryEntry.ForSelection(s.Selected,dungeon)!=null || StoryEntry.Linked(dungeon)!=null) &&
        SpecialDungeons.Find(dungeon)==null && !TutorialCatalog.IsTutorial(dungeon) &&
        !ExileRun.IsExileDungeon(dungeon) && !BlackCrowRun.IsBlackCrowDungeon(dungeon) &&
        !AntonRaidCatalog.IsAntonRaidDungeon((int)dungeon) && !RubyFloor03.Managed(dungeon) &&
        !WatcherDungeons.Handles(dungeon) && !Sanctuary.Handles(dungeon) &&
        !NeoDimensionCN.Dungeon(dungeon) && !AbaddonCN.Is(dungeon) && !GriefTowerCN.Handles(dungeon) &&
        !DazzlementCN.Handles(dungeon) && !DarkDimensionCN.Selectable(dungeon) &&
        ElfForest.Find(dungeon)==null && !GrowthCommand.IsDungeon(dungeon) && LevelAcceleration.Find(dungeon)==null &&
        !BladeSongDungeons.IsBladeSongDungeon(dungeon) && AeternaStory.Linked(dungeon)==null &&
        MiangCatalog.Current.FindDungeon(dungeon)==null &&
        dungeon is not (CharStore.HopeDungeon or CharStore.RevelationDungeon or LostLandCN.Dungeon or
            GraveTowerCN.Dungeon or SoulRushCN.Dungeon or GatheringRun.Dungeon or DestinyCN.Dungeon or 11006 or 11007) &&
        SoulTournament.Find(dungeon)==null && SoulTournament.PublicEvent(dungeon)==null;

    private bool PlanOrdinaryEntry(GameSession s,CharRow before,EpicQuests.Entry? rule,StoryEntry.Door? door,bool ringStone)
    {
        if(_ordinaryEntry.Value is not {Preparing:true} batch)return false;
        byte difficulty=rule is {Difficulty:>=0}?checked((byte)rule.Difficulty):s.DungeonDifficulty;
        var plan=_store.PlanOrdinaryPartyAdmission(before,s.DungeonId,difficulty,rule,door,Activities,batch.Run.Entered,
            batch.Run.Token,FestivalDiscount(s),ringStone);
        if(plan!=null)
        {
            batch.Plans[s]=plan;
            var accepted=CharStore.GetAcceptedQuests(plan);
            batch.Routes[s]=rule!=null ? rule.Mazes.Where(maze=>maze.Quest==0 || accepted.Contains(maze.Quest)).ToArray()
                : SirocoQuestChain.ForDungeon(s.DungeonId,accepted,plan) is {} story ? [story] : [];
        }
        return true;
    }

    private async Task OrdinaryDispatchAsync(GameSession s,string remote,ushort op,byte[] body)
    {
        var previous=_ordinaryDispatch.Value;_ordinaryDispatch.Value=s;
        try{await DispatchCoreAsync(s.Stream!,s,remote,op,body);}
        finally{_ordinaryDispatch.Value=previous;}
    }

    private async Task<bool> RouteOrdinaryPartyAsync(Stream stream,GameSession s,string remote,ushort op,byte[] body)
    {
        if(_ordinaryDispatch.Value==s || s.PartyId==0 || !CurrentPlayer(s))return false;
        if(op==16 && body.Length>=5 && OrdinaryPartySelection(s,BitConverter.ToUInt32(body,0)) &&
            _parties.Members(s.PartyId).Count>1)
        {
            await _partyGate.WaitAsync();
            try
            {
                var people=SpecialMembers(s);
                if(people.Length is <2 or >4 || people[0]!=s || people.Any(p=>p.SpecialRunKind!=0 ||
                    p.SpecialRunPartyId!=0 || p.Phase!="Town" || p.Town!=s.Town || p.Area!=s.Area))
                {
                    // Repeated leader selection and the native follower's own
                    // selection acknowledge the same paid run without a debit.
                    if(s.OrdinaryRun is {} existing && existing.Members.Contains(s) &&
                        people.All(p=>ReferenceEquals(p.OrdinaryRun,existing) && p.Phase is "DungeonSelect" or "Dungeon" &&
                            p.DungeonId==BitConverter.ToUInt32(body,0) && p.DungeonDifficulty==s.DungeonDifficulty))
                        await SendAsync(stream,s,1,16,OrdinarySelectionAck(s),"ordinary-entry-replay16");
                    else await SendAsync(stream,s,1,16,Packets.Fail(20),"ordinary-party-not-ready16");
                    return true;
                }
                var run=new OrdinaryPartyRun(s.PartyId,people,DateTimeOffset.UtcNow);
                var batch=new OrdinaryEntryBatch(run);
                var originals=people.Select(p=>p.Selected!).ToArray();
                var previous=_ordinaryEntry.Value;_ordinaryEntry.Value=batch;
                try
                {
                    foreach(var player in people)
                    {
                        var saved=(player.DungeonId,player.DungeonDifficulty,player.PreDungeonTown,player.PreDungeonArea,
                            player.PreDungeonX,player.PreDungeonY,player.PreDungeonDir);
                        try{await OrdinaryDispatchAsync(player,remote,16,body);}
                        finally{(player.DungeonId,player.DungeonDifficulty,player.PreDungeonTown,player.PreDungeonArea,
                            player.PreDungeonX,player.PreDungeonY,player.PreDungeonDir)=saved;}
                    }
                    if(batch.Plans.Count!=people.Length)return await DenyOrdinaryAdmissionAsync(stream,s,"ordinary-party-member-rule16");
                    var choices=batch.Routes[people[0]];
                    if(choices.Length>0)
                    {
                        var common=choices.Where(route=>people.All(p=>batch.Routes[p].Any(candidate=>
                            candidate.Quest==route.Quest && candidate.First==route.First && candidate.Boss==route.Boss && candidate.Maze==route.Maze))).ToArray();
                        if(common.Length==0)return await DenyOrdinaryAdmissionAsync(stream,s,"ordinary-party-route16");
                        batch.Route=common[Random.Shared.Next(common.Length)];
                    }
                    else if(people.Any(p=>batch.Routes[p].Length!=0))return await DenyOrdinaryAdmissionAsync(stream,s,"ordinary-party-route16");
                    var rows=_store.CommitOrdinaryPartyAdmission(originals,people.Select(p=>batch.Plans[p]).ToArray());
                    if(rows==null)return await DenyOrdinaryAdmissionAsync(stream,s,"ordinary-party-save16");
                    for(int i=0;i<people.Length;i++){batch.Plans[people[i]]=rows[i];people[i].OrdinaryRun=run;}
                    batch.Preparing=false;
                    foreach(var player in people)
                    {
                        await OrdinaryConnectionStepAsync(player,async ()=>
                        {
                            await SendAsync(player.Stream!,player,0,27,new byte[47],"ordinary-party-selector27");
                            if(!player.TransportFailed)await OrdinaryDispatchAsync(player,remote,16,body);
                        });
                        await RetireOrdinaryTransportsAsync(run);
                    }
                    _log.Write($"ordinary-party-enter party={run.Party} dungeon={BitConverter.ToUInt32(body,0)} members={run.Members.Count} admitted={people.Length} token={run.Token:N}");
                    return true;
                }
                finally{_ordinaryEntry.Value=previous;}
            }
            finally{_partyGate.Release();}
        }
        if(s.OrdinaryRun is not {} active || active.Party!=s.PartyId || op is not (37 or 39 or 45 or 46 or 42 or 72))return false;
        await _partyGate.WaitAsync();
        bool released=false;
        try
        {
            await RetireOrdinaryTransportsAsync(active);
            active.Members.RemoveAll(p=>p.PartyId!=active.Party || !ReferenceEquals(p.OrdinaryRun,active));
            var people=active.Members.ToArray();
            if(!people.Contains(s))return true;
            if(op==37)return false;
            bool together=people.All(p=>p.Phase=="Dungeon" && p.DungeonId==s.DungeonId && p.MapId==s.MapId);
            if(op is 42 or 72)
            {
                bool valid=op==42?body.Length==0:body.Length is 2 or 3 && body[0] is 1 or 2 && body[1]<=3 && (body[0]==1 || body.Length==3 && body[2]==1);
                if(!valid){await SendAsync(stream,s,1,op,Packets.Fail(20),"ordinary-return-invalid");return true;}
                if(op==72 && body[0]==2)
                {await OrdinaryDispatchAsync(s,remote,72,body);return true;}
                bool retry=op==72 && body[1]==0 && s.DungeonId==CharStore.WisdomDungeon;
                if(retry && (people[0]!=s || !together || people.Any(p=>!p.SettlementPublished || !CanRetryWisdom(p))))
                {await SendAsync(stream,s,1,72,new byte[]{0,22,0,0},"ordinary-retry-denied72");return true;}
                var selection=new byte[25];BitConverter.GetBytes(s.DungeonId).CopyTo(selection,0);selection[4]=s.DungeonDifficulty;
                var leaving=people[0]==s?people:[s];
                foreach(var player in leaving)
                {
                    if(retry)
                    {
                        await OrdinaryConnectionStepAsync(player,async ()=>
                        {
                            await SendAsync(player.Stream!,player,1,72,new byte[]{1,1,0},"ordinary-retry72");
                            await OrdinaryDispatchAsync(player,remote,42,[]);
                        });
                    }
                    else await OrdinaryConnectionStepAsync(player,()=>OrdinaryDispatchAsync(player,remote,op,body));
                }
                await RetireOrdinaryTransportsAsync(active);
                if(leaving.Any(p=>!p.TransportFailed && p.Phase!="Town"))return true;
                foreach(var player in leaving.Where(p=>!p.TransportFailed))
                {
                    player.OrdinaryRun=null;active.Members.Remove(player);
                    if(leaving.Length==1 && people.Length>1)
                    {
                        uint party=player.PartyId;_parties.Leave(party,player.Account!);player.PartyId=0;
                        await SendToSessionAsync(player,0,9,NativePartyRemoval(player,party),"ordinary-left9");
                        foreach(var other in people.Where(p=>p!=player))await SendToSessionAsync(other,0,9,NativePartyInfo(other),"ordinary-roster9");
                    }
                }
                if(retry)
                {
                    _partyGate.Release();released=true;
                    return await RouteOrdinaryPartyAsync(stream,s,remote,16,selection);
                }
                return true;
            }
            if(!together || body.Length<(op==39?4:op==45?2:0))
            {
                if(op!=39)await SendAsync(stream,s,1,op,Packets.Fail(20),"ordinary-party-scene-denied");
                return true;
            }
            if(op==45)
            {
                var target=OrdinaryRoomAt(s,body[0],body[1]);
                if(target.MapId==s.MapId && target.Index==s.Room){await SendAsync(stream,s,1,45,Packets.Ack(),"ordinary-room-replay45");return true;}
                if(people[0]!=s || people.Any(p=>p.SettlementStarted || !RoomClearedFor(p)) || target.Index<0 ||
                    !OrdinaryAdjacent(s,body[0],body[1]))
                {await SendAsync(stream,s,1,45,Packets.Fail(20),"ordinary-room-denied45");return true;}
            }
            if(op==39 && s.PlayerDead)return true;
            foreach(var player in people)await OrdinaryConnectionStepAsync(player,()=>OrdinaryDispatchAsync(player,remote,op,body));
            await RetireOrdinaryTransportsAsync(active);
            return true;
        }
        finally{if(!released)_partyGate.Release();}
    }

    private async Task<bool> DenyOrdinaryAdmissionAsync(Stream stream,GameSession s,string reason)
    {
        var batch=_ordinaryEntry.Value;
        if(batch!=null)batch.Preparing=false;
        await SendAsync(stream,s,1,16,Packets.Fail(20),reason);
        return true;
    }
    private async Task OrdinaryConnectionStepAsync(GameSession player,Func<Task> operation)
    {
        if(player.TransportFailed || player.Stream==null)return;
        try{await operation();}
        catch(Exception error)when(error is IOException or ObjectDisposedException && player.TransportFailed)
        {_log.Write($"ordinary-peer-retired char={player.Selected?.Id} type={error.GetType().Name}");}
    }
    private async Task RetireOrdinaryTransportsAsync(OrdinaryPartyRun run)
    {
        var gone=run.Members.Where(p=>p.TransportFailed || p.Stream==null || !CurrentPlayer(p)).ToArray();
        if(gone.Length==0)return;
        foreach(var player in gone)
        {
            if(player.PartyId==run.Party && _parties.Members(run.Party).Any(m=>m.Item1==player.Account && m.Item2==player.Selected?.Id))
                _parties.Leave(run.Party,player.Account!);
            player.PartyId=0;player.OrdinaryRun=null;run.Members.Remove(player);
        }
        foreach(var player in run.Members.Where(CurrentPlayer))
        {
            await SendToSessionAsync(player,0,9,NativePartyInfo(player),"ordinary-connected-roster9");
            await SendPartyHostAsync(player,_parties.Members(run.Party));
        }
    }
    private static byte[] OrdinarySelectionAck(GameSession s)=>[1,3,(byte)s.Selected!.Id,(byte)(s.Selected.Id>>8)];
    private uint OrdinaryWisdomBossMap()
    {
        uint Pick()=>new uint[]{100000222u,100000491u,100000492u,100000493u}[Random.Shared.Next(4)];
        if(_ordinaryEntry.Value is not {Preparing:false} batch)return Pick();
        if(batch.WisdomBossMap==0)batch.WisdomBossMap=Pick();
        return batch.WisdomBossMap;
    }
    private static (uint MapId,int Index) OrdinaryRoomAt(GameSession s,byte x,byte y)
    {
        if(s.ActiveDungeonRoute is {} route)
        {
            int index=Array.FindIndex(route.Rooms,room=>room.X==x && room.Y==y && !room.Layer);
            return index<0?(0,-1):(route.Rooms[index].Id,index);
        }
        return Packets.RoomAt(s.DungeonId,x,y);
    }
    private static bool OrdinaryAdjacent(GameSession s,byte x,byte y)
    {
        if(s.ActiveDungeonRoute is {} route)
        {
            var here=SirocoQuestChain.CurrentRoom(route,s);
            return here!=null && Math.Abs(here.X-x)+Math.Abs(here.Y-y)==1;
        }
        return Packets.TryOrdinaryRoomCoordinates(s.DungeonId,s.Room,s.MapId,out var hx,out var hy) &&
            Math.Abs(hx-x)+Math.Abs(hy-y)==1;
    }
}

public static partial class Packets
{
    internal static bool TryOrdinaryRoomCoordinates(uint dungeon,int index,uint map,out byte x,out byte y)
    {
        foreach(var reused in new (uint Dungeon,byte X,byte Y)[]{(40,2,0),(50,1,3),(77,2,2)})
            if(reused.Dungeon==dungeon && ReusedOrdinaryCell(dungeon,reused.X,reused.Y)==map &&
                Array.LastIndexOf(DungeonRooms(dungeon),map)==index)
            {x=reused.X;y=reused.Y;return true;}
        if(StartMapRooms.TryGetValue(map,out var room)){x=room.Item1;y=room.Item2;return true;}
        x=y=0;return false;
    }
}
