#nullable enable
using System;
using System.Collections.Generic;
using System.Linq;

namespace FreshRoot;

internal static partial class AeternaCN
{
    // The offline channel keeps its previously displayed points while the player walks
    // between regions. A town refresh is not a new random draw.
    internal sealed class View(int character,long opened)
    {
        internal readonly int Character=character;
        internal uint Shown=uint.MaxValue;
        internal int Revision=-1;
        internal long RefreshAfter;
        internal int HardUntil;
        internal long OnlineFrom=-1;
        internal long SampleAt=long.MaxValue;
        internal int DailyAnchor;
        internal bool OnlineFull;
        internal AeternaCollection? LastBook;
        internal Disguise? PendingDisguise;
        internal Disguise? CurrentDisguise;
        internal (int Slot,int Amount,long Time)? LastCatalyst;
        private readonly Dictionary<uint,Field> _fields=new();

        internal Field Get(uint area)
        {
            if(!_fields.TryGetValue(area,out var field)) _fields[area]=field=new Field(area,opened);
            return field;
        }
    }

    internal sealed class Run
    {
        internal readonly int Character;
        internal readonly string Account;
        internal readonly string Token=Guid.NewGuid().ToString("N");
        internal readonly Encounter Pick;
        internal readonly Maze Route;
        internal readonly SirocoQuestChain.Layout Layout;
        private readonly (ushort Actor,uint Code,byte Level,byte Kind,byte Special,byte Sub)[] _terminal;
        private long _deadline;
        private bool _cleared;
        internal bool Warned;

        internal Run(CharRow row,Encounter pick)
        {
            Character=row.Id;
            Account=row.AccountId;
            Pick=pick;
            Route=pick.Arena.Routes[Random.Shared.Next(pick.Arena.Routes.Length)];
            Layout=Route.Layout(pick.Arena);
            // [mob list] default contains the ordered event-position indices. Boss rooms
            // instead have the single fixed [boss] placement in the actual MAP.
            _terminal=pick.Group.Target!=0 ?
                [((ushort)403,pick.Group.Target,(byte)100,(byte)3,(byte)0,(byte)255)] :
                pick.Group.Actors.Select((code,i)=>
                    (checked((ushort)(403+i)),code,(byte)100,(byte)0,(byte)0,(byte)255)).ToArray();
        }

        internal byte[] Selection()
        {
            var body=new byte[5];
            BitConverter.GetBytes(Pick.Arena.Id).CopyTo(body,0);
            body[4]=Pick.Arena.Difficulty;
            return body;
        }

        internal void Begin() => _deadline=Environment.TickCount64+Pick.Arena.Seconds*1000L;
        internal bool Expired => !_cleared && _deadline!=0 && Environment.TickCount64>=_deadline;
        internal bool Matches(GameSession s) =>
            s.Expedition==this && s.Selected?.Id==Character && s.Account==Account && s.SpecialRunKind==0 &&
            s.ActiveDungeonRoute==Layout && s.DungeonId==Pick.Arena.Id &&
            s.DungeonDifficulty==Pick.Arena.Difficulty && SirocoQuestChain.CurrentRoom(Layout,s)!=null;

        private bool Active(GameSession s) => Matches(s) && s.Phase=="Dungeon" &&
            !s.SettlementPublished && !s.SettlementStarted && !s.PlayerDead && !_cleared &&
            _deadline!=0 && !Expired && CharStore.ExpeditionPaid(s.Selected!,this);

        internal bool CanUseSupply(GameSession s) => Active(s);
        internal bool CanPickUp(GameSession s,uint key) =>
            Matches(s) && s.Phase=="Dungeon" && !s.PlayerDead && !Expired &&
            (s.SettlementPublished || CharStore.ExpeditionPaid(s.Selected!,this)) &&
            s.GroundDrops.TryGetValue(key,out var drop) && drop.Map==s.MapId;

        internal bool CanMove(GameSession s,SirocoQuestChain.Room target) =>
            Active(s) && Route.Connects(s.MapId,target.Id) &&
            (Pick.Group.Target!=0 || s.MapId==Route.Start && target.Id==Route.Final);

        internal (ushort,uint,byte,byte,byte,byte)[] Placements(uint map) =>
            map==Route.Final ? _terminal : [];

        internal byte[] Map(GameSession s)
        {
            var cell=SirocoQuestChain.CurrentRoom(Layout,s);
            s.KilledByMap.TryGetValue(s.MapId,out var dead);
            var data=Packets.StartMap(s.MapId,523124044u,dead,placements:Placements(s.MapId));
            data[0]=cell.X; data[1]=cell.Y;
            return data;
        }

        internal bool CanDefeat(GameSession s,uint actor) => Active(s) && s.MapId==Route.Final &&
            _terminal.Any(e=>e.Actor==actor) &&
            (!s.KilledByMap.TryGetValue(s.MapId,out var killed) || !killed.Contains(actor));

        internal void Defeated(GameSession s)
        {
            // Latch a timely last kill. Packet processing and choosing a free card
            // after the timer expires must not turn a real victory into a retreat.
            if(Matches(s) && s.MapId==Route.Final && _terminal.Length>0 &&
                s.KilledByMap.TryGetValue(s.MapId,out var dead) && _terminal.All(m=>dead.Contains(m.Actor)))
                _cleared=true;
        }

        internal bool Won(GameSession s) => _cleared && Matches(s) && s.Phase=="Dungeon" &&
            s.MapId==Route.Final && CharStore.ExpeditionPaid(s.Selected!,this);

        // secretshop.etc explicitly lists Talin for 59 of the 60 arenas.
        // She is an [item shop] NPC. Only the current clear can expose her stock.
        private bool _talinShown;
        internal bool ShowTalin(GameSession s)
        {
            if(_talinShown || Pick.Arena.Id==400001302 || !Won(s)) return false;
            _talinShown=true;
            return true;
        }

        internal bool AtTalin(GameSession s) => _talinShown && _cleared && Matches(s) &&
            s.Phase=="Dungeon" && s.MapId==Route.Final &&
            (s.SettlementPublished || CharStore.ExpeditionPaid(s.Selected!,this));
    }
}
