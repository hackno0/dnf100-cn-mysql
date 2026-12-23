#nullable enable
using System;
using System.Linq;
using System.Text;

namespace FreshRoot;

// FIX-0001. The opening room owns the quest object. Ten ordinary maps supply the
// anchor at (680,300). A reused map is a new encounter, with a distinct actor.
internal static partial class GraveTowerCN
{
    internal const uint Opening=100003239, Summit=100003254, Dummy=109079575;
    internal const int Seats=6;
    private const int RateBase=100000; // 适配，原 ETC 只给权重。
    internal static bool Roll(int rate) => Random.Shared.Next(RateBase)<rate;
    internal static readonly SirocoQuestChain.Layout Route=new(0,Dungeon,Opening,Summit,0,
        Enumerable.Range(0,12).Select(i=>new SirocoQuestChain.Room(
            i==11 ? Summit : Opening+(uint)i,0,(byte)(11-i),false)).ToArray(),0);

    internal sealed class Run(int character,string account,int week)
    {
        internal int Character {get;}=character;
        internal string Account {get;}=account;
        internal int Week {get;}=week;
        internal Guid Entry {get;}=Guid.NewGuid();
        internal byte[]? PendingObject;
        internal byte[]? Result;
        internal int[] Rank {get;}=new int[6];
        internal int Floor {get;private set;}
        internal int Cleared {get;private set;}
        internal bool Bonus {get;private set;}
        internal bool Ended;
        internal bool Loaded {get;private set;}
        internal long Deadline {get;private set;}
        internal int RoomIndex => Floor==0 ? 0 : Floor==Max ? 11 : (Floor-1)%10+1;
        internal SirocoQuestChain.Room Room => Route.Rooms[RoomIndex];
        internal ushort Actor => checked((ushort)(402+Floor));
        internal (ushort,uint,byte,byte,byte,byte)[] Actors {get;private set;}=[];
        internal bool Matches(GameSession s) =>
            s.Grave==this && s.DungeonId==Dungeon && s.DungeonDifficulty==2 &&
            s.Selected?.Id==Character && s.Selected.AccountId==Account && s.Account==Account &&
            s.PartyId==0 && s.SpecialRunKind==0 && s.SpecialRunPartyId==0 &&
            s.ActiveDungeonRoute==Route && s.MapId==Room.Id && s.Room==RoomIndex &&
            s.Phase is "DungeonSelect" or "Dungeon";
        internal bool CanAdvance(GameSession s,byte[] body) =>
            Matches(s) && !Ended && !s.PlayerDead && !s.SettlementStarted && Loaded &&
            s.Phase=="Dungeon" && Floor==Cleared && Floor<Max && body.Length>=2 &&
            body[0]==0 && body[1]==Room.Y-1;

        internal void EnterNext(GameSession s,bool bonus)
        {
            Floor++;
            Bonus=bonus;
            Loaded=false;
            Deadline=0;
            byte kind=(Floor%10) switch { 0=>3,3 or 6 or 9=>2,_=>0 };
            uint code=bonus ? BonusMonster : Monsters[Random.Shared.Next(Monsters.Length)];
            Actors=[(Actor,code,135,kind,0,255)];
            s.Room=RoomIndex;
            s.MapId=Room.Id;
            s.RoomKills.Clear();
            s.KilledByMap.Remove(Room.Id);
            s.Phase="DungeonSelect";
        }

        internal void OnLoad()
        {
            if(Loaded || Ended) return;
            Loaded=true;
            if(Floor>0) Deadline=Environment.TickCount64+Time*1000L;
        }

        internal bool Expired => Loaded && Floor>Cleared && Environment.TickCount64>Deadline;
        internal void MarkClear(GameSession s)
        {
            Cleared=Floor;
            s.KilledByMap[Room.Id]=[Actor];
            s.RoomKills.Add(Actor);
            if(Cleared==Max) Ended=true;
        }

        internal byte[] Map()
        {
            byte[] packet=Packets.StartMap(Room.Id,523124044u,null,0,Floor==Cleared ? [] : Actors);
            packet[0]=Room.X;
            packet[1]=Room.Y;
            return packet;
        }
    }

    internal static void Name(byte[] packet,int offset,string name)
    {
        // N2052/2053 use a fixed field, not the length-prefixed pit name.
        Encoding.UTF8.GetEncoder().Convert(name.AsSpan(),packet.AsSpan(offset,30),true,out _,out _,out _);
    }

    internal static byte[] StagePacket(string name,int floor,int best,int total,int normal,int bonus,uint jar)
    {
        var data=new byte[60];
        Name(data,0,name);
        data[36]=(byte)floor;
        data[37]=(byte)best;
        BitConverter.GetBytes((ushort)total).CopyTo(data,40);
        int slot=0;
        void Add(uint item,int amount)
        {
            if(item==0 || amount<=0) return;
            BitConverter.GetBytes(item).CopyTo(data,42+4*slot);
            BitConverter.GetBytes((ushort)amount).CopyTo(data,54+2*slot++);
        }
        Add(Coins,normal);
        Add(Coins,bonus);
        Add(jar,1);
        return data;
    }

    internal static byte[] ResultPacket(int[] earned)
    {
        var data=new byte[1+6*9];
        data[0]=1;
        for(int i=0;i<6;i++)
        {
            int at=1+i*9;
            data[at]=255;
            if(earned[i]<=0) continue;
            data[at]=(byte)i;
            BitConverter.GetBytes(Coins).CopyTo(data,at+1);
            BitConverter.GetBytes(earned[i]).CopyTo(data,at+5);
        }
        return data;
    }
}
