#nullable enable
using System;
using System.Collections.Generic;
using System.Linq;

namespace FreshRoot;

// FIX-0001. Quest 13601..13613 share the same open map, including the
// second [map specification] from the jungle. Room visits never re-roll it.
internal static partial class LostLandCN
{
    internal const uint Dungeon=4000, Start=11200, Doctor=11250;
    internal const int Duration=30*60*1000, Period=120000;
    internal sealed record Monster(uint Code,byte Level,byte Kind);
    internal sealed record Cell(uint Id,byte X,byte Y,ushort First,Monster[] Actors);
    internal static bool Guard(uint code) => code is >=69700 and <=69704 or 69708;
    internal static bool Captain(uint code) => code is 69646 or 69584 or 69591 or 69625 or 69660 or 69619;
    internal static bool Tower(uint map) => map is 11247 or 11248 or 11249;
    internal static bool Ticket(long item) => item is 10093452 or 10147358;
    internal static bool Crystal(long item) => item is >=10092844 and <=10092849;
    internal static bool ForestElixir(long item) => item is 10092741 or 10092764;
    internal static bool ForestRoom(uint map) => map==11204 || map is >=38030 and <=38048 and not (38045 or 38047);
    internal static bool Capsule(long item) => item is >=10093342 and <=10093346;
    internal static bool Recovery(long item) => item is >=10093469 and <=10093472 or >=10092913 and <=10092942;
    internal static bool Element(long item) => item is >=10092955 and <=10092958;
    internal static bool Supply(long item) => ForestElixir(item) || Capsule(item) || Recovery(item) || Element(item) || item is 10093341 or 10093473;
    internal static int Timer(long item) => Capsule(item)?3:Recovery(item)?0:Element(item)?10:checked(-(int)item);
    internal static int Delay(long item) => ForestElixir(item) || Recovery(item) ? 10000 : 60000;
    // The MAP object 37245 controls the gates and observes the local summon
    // from ChaserCreator 37246. Do not manufacture a hunter on a night tick.
    private static bool HunterRoom(uint map) => map is 11200 or 11202 or 11203 or 11204 or 11251
        or >=11220 and <=11228 or 38000 or 38001 or 38003 or 38004 or >=38006 and <=38008
        or >=38011 and <=38019 or >=38030 and <=38044 or >=38051 and <=38053
        or >=38055 and <=38057 or >=38059 and <=38061;
    internal sealed record WarpRequest(long Item,ushort Slot,Cell Origin,Cell Destination,long Until);

    internal sealed partial class Run
    {
        internal int Character { get; }
        internal string Account { get; }
        internal Guid Entry { get; }=Guid.NewGuid();
        internal SirocoQuestChain.Layout Route { get; }
        private readonly Cell[] places;
        private readonly HashSet<uint> defeated=new();
        private long start;
        internal int PeriodSeen;
        internal int MinutesWarning;
        internal bool IsNew => start==0;
        internal long Elapsed => IsNew ? 0 : Math.Max(0,Environment.TickCount64-start);
        internal bool Expired => Elapsed>=Duration;
        internal bool Night => (Elapsed/Period)%2==1;
        internal bool OpenGuard => defeated.Contains(69646) && (defeated.Contains(69584) || defeated.Contains(69591))
            && defeated.Contains(69625) && defeated.Contains(69660) && defeated.Contains(69619);
        internal bool TowerOpen { get;private set; }
        internal uint TowerFrom { get;private set; }
        internal WarpRequest? Pending { get;private set; }
        internal sealed record Spawn(byte[] Request,ushort First,byte Count,uint Code,ushort Level);
        private readonly Dictionary<uint,Spawn> waves=new();
        private readonly HashSet<uint> retired=new();
        private readonly Dictionary<uint,long[]> timers=new();
        private long loadedAt;
        private int summoned;
        private Spawn? hunter;
        private long hunterNight;
        internal bool ChaserPresent => Night && hunter!=null && hunterNight==Elapsed/Period;
        internal bool IsHunter(uint actor) => hunter?.First==actor;
        internal void RemoveHunter() => hunter=null;

        // CN100 C520 groups identical requests from the same passive object.
        // Reserve one independent cooldown for each actual placement in the MAP.
        internal Spawn? Summon(GameSession s,byte[] body)
        {
            if(body.Length!=19 || BitConverter.ToUInt16(body,0)!=0 || !Playing(s) || loadedAt==0) return null;
            uint code=BitConverter.ToUInt32(body,2),token=BitConverter.ToUInt32(body,6);
            uint source=BitConverter.ToUInt32(body,10);
            byte count=body[18];
            if(count==0 || retired.Contains(token)) return null;
            if(waves.TryGetValue(token,out var previous))
            {
                if(!body.AsSpan().SequenceEqual(previous.Request)) return null;
                if(code==59822) return ChaserPresent && previous==hunter ? previous : null;
                if(s.KilledByMap.TryGetValue(Here.Id,out var old) &&
                    Enumerable.Range(previous.First,count).Any(id=>old.Contains((uint)id))) return null;
                return previous;
            }
            if(summoned+count>3000) return null;
            var wave=new Spawn(body.ToArray(),checked((ushort)(8000+summoned)),count,code,code==59822?(ushort)85:(ushort)20);
            if(code==59822)
            {
                if(source!=37246 || count!=1 || !HunterRoom(Here.Id) || !Night || ChaserPresent) return null;
                hunter=wave;
                hunterNight=Elapsed/Period;
            }
            else
            {
                if(!Respawns.TryGetValue(source,out var rule) || rule.Code!=code || (rule.NightOnly && !Night) ||
                    !SpawnPoints.TryGetValue((Here.Id,source),out var points) || count>points) return null;
                s.KilledByMap.TryGetValue(Here.Id,out var dead);
                if(Actors.Count(a=>a.Item2==code && dead?.Contains(a.Item1)!=true)>rule.MaxBefore) return null;
                if(!timers.TryGetValue(source,out var due))
                    timers[source]=due=Enumerable.Repeat(loadedAt+rule.Interval,(int)points).ToArray();
                long now=Environment.TickCount64;
                Array.Sort(due);
                // A client can start counting during the room's final loading frame.
                if(due[count-1]>now+250) return null;
                var actors=Actors.Where(m=>dead?.Contains(m.Item1)!=true).ToList();
                for(int i=0;i<count;i++)
                {
                    due[i]=Math.Max(now,due[i])+rule.Interval;
                    actors.Add((checked((ushort)(wave.First+i)),code,(byte)wave.Level,0,0,255));
                }
                Actors=actors.ToArray();
            }
            waves.Add(token,wave);
            summoned+=count;
            return wave;
        }
        internal Cell Here { get;private set; }
        internal (ushort,uint,byte,byte,byte,byte)[] Actors {get;private set;}=[];

        internal Run(CharRow row)
        {
            Character=row.Id;
            Account=row.AccountId;
            uint temple=(uint)Random.Shared.Next(11247,11250);
            places=Cells.Where(c=>!Tower(c.Id) || c.Id==temple).OrderBy(c=>c.Id==Start?0:1).ToArray();
            Route=new(0,Dungeon,Start,temple,0,
                places.Select(c=>new SirocoQuestChain.Room(c.Id,c.X,c.Y,false)).ToArray(),0);
            Here=places[0];
            Actors=Placements(Here,row.Level);
        }

        private static (ushort,uint,byte,byte,byte,byte)[] Placements(Cell cell,int level) =>
            cell.Actors.Select((actor,i)=>(checked((ushort)(cell.First+i)),actor.Code,
                actor.Level==0 ? checked((byte)Math.Clamp(level,1,100)) : actor.Level,
                actor.Kind,(byte)0,(byte)255)).ToArray();

        internal bool Matches(GameSession s) => s.Land==this && s.Selected?.Id==Character &&
            s.Account==Account && s.Selected.AccountId==Account && s.DungeonId==Dungeon &&
            s.DungeonDifficulty==0 && s.PartyId==0 && s.SpecialRunKind==0 && s.SpecialRunPartyId==0 &&
            s.ActiveDungeonRoute==Route && s.MapId==Here.Id && (uint)s.Room<(uint)places.Length &&
            places[s.Room]==Here && s.Phase is "DungeonSelect" or "Dungeon";
        internal bool Playing(GameSession s) => Matches(s) && s.Phase=="Dungeon" && !s.PlayerDead &&
            !s.SettlementStarted && !s.SettlementPublished && !IsNew && !Expired;

        internal void Load()
        {
            if(IsNew) start=Environment.TickCount64;
            if(loadedAt==0) loadedAt=Environment.TickCount64;
        }

        // STK [move map] supplies the landing pixel and direction locally.
        // Match its destination grid to exactly one C45 from this visit.
        internal bool RequestWarp(long item,ushort slot)
        {
            if(Pending!=null && Pending.Until>Environment.TickCount64) return false;
            uint map=item switch
            {
                10093342=>11200, 10093343=>38039, 10093344=>38018,
                10093345=>38061, 10093346=>11220, _=>0
            };
            var next=places.FirstOrDefault(p=>p.Id==map);
            if(next==null || next==Here) return false;
            Pending=new(item,slot,Here,next,Environment.TickCount64+10000);
            return true;
        }

        internal void CancelWarp() => Pending=null;

        internal bool IsWarp(byte[] body) => Pending is {} request && request.Origin==Here &&
            body.Length is 64 or 100 && body[10]<=1 && body[0]==request.Destination.X && body[1]==request.Destination.Y;

        internal void CommitWarp(GameSession s,WarpRequest request) => EnterRoom(s,request.Destination);

        // LAST_KEY1, (2 or 6), 3, 4, 5 in kahil/Action/Hide_stay.act.
        // Both forest kills remain independently necessary for quest 13605.
        internal bool CanDefeat(GameSession s,uint actor)
        {
            if(!Playing(s)) return false;
            if(actor==37080 && Here.Id==11211) return true;
            var monster=Actors.FirstOrDefault(a=>a.Item1==actor);
            return monster.Item2!=0 && (!Guard(monster.Item2) || (OpenGuard && !TowerOpen));
        }

        internal void NoteKill(uint actor)
        {
            var code=Actors.FirstOrDefault(a=>a.Item1==actor).Item2;
            if(Captain(code)) defeated.Add(code);
            if(Guard(code) && OpenGuard && !TowerOpen)
            {
                TowerOpen=true;
                TowerFrom=Here.Id;
            }
        }

        private bool Door(Cell next)
        {
            int bit=(next.X-Here.X,next.Y-Here.Y) switch
            { (1,0)=>1,(0,-1)=>2,(-1,0)=>4,(0,1)=>8,_=>0 };
            int other=(bit>>2)|((bit&3)<<2);
            return ((Doors[Here.Y][Here.X]-'A')&bit)!=0 && ((Doors[next.Y][next.X]-'A')&other)!=0;
        }

        internal bool Move(GameSession s,byte[] body)
        {
            if(!Playing(s) || body.Length is not (64 or 100) || body[10]>1) return false;
            int x=body[0],y=body[1];
            var next=places.FirstOrDefault(p=>p.X==x && p.Y==y);
            if(next==null || next==Here) return false;
            bool warp=Warps.Contains((Here.X,Here.Y,x,y));
            if(Tower(next.Id) && (!TowerOpen || TowerFrom!=Here.Id || !warp)) return false;
            if(Tower(Here.Id) && (TowerFrom!=next.Id || !warp)) return false;
            if(!warp && !Door(next)) return false;
            // The DGN explicitly permits moving while enemies are alive.
            EnterRoom(s,next);
            return true;
        }

        private void EnterRoom(GameSession s,Cell cell)
        {
            Pending=null;
            hunter=null;
            retired.UnionWith(waves.Keys);
            timers.Clear();
            waves.Clear();
            loadedAt=0;
            Here=cell;
            Actors=Placements(cell,s.Selected!.Level);
            s.Room=Array.IndexOf(places,cell);
            s.MapId=cell.Id;
            s.RoomKills.Clear();
            s.Phase="DungeonSelect";
        }

        internal byte[] Map(GameSession s)
        {
            s.KilledByMap.TryGetValue(Here.Id,out var dead);
            var packet=Packets.StartMap(Here.Id,523124044u,dead,0,Actors);
            packet[0]=Here.X;
            packet[1]=Here.Y;
            return packet;
        }
    }
}
