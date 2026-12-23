#nullable enable
using System;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Threading.Tasks;

namespace FreshRoot;

public sealed partial class GameServer
{
    // Only a valid transition from the layout given to this character can
    // advance a run. A report for the last node is a retry, never a second kill.
    private sealed record DestinyStep(int Stage,int Node,int Kind,int Points,int Chaos);

    private sealed partial class DestinyTrip
    {
        public int Owner { get; }
        public int School { get; set; }
        public int Sins { get; }
        public int[] Bless { get; }
        public long Entered;
        public bool Loaded,Ended;
        public int Stage=-1,Node=-1,Kind;
        public int StagePoints,Earned,Chests;
        public int Chaos;
        public bool Rerolled;
        public readonly byte[] Layout=new byte[4+DestinyBoard.Stages*2];

        public DestinyTrip(int owner,int school,DestinyBook book)
        {
            Owner=owner;
            School=school;
            Sins=DestinyBoard.Total(book.Sins,true);
            if (Sins==DestinyBoard.MaxSins)
                RelicBoss=RandomNumberGenerator.GetInt32(DestinyBoard.Stages);
            Bless=(int[])book.Bless.Clone();
            // Draw without replacement, then select one preset for each
            // grid. Do not redraw when the start request is repeated.
            Span<byte> ids=[0,1,2,3,4];
            RandomNumberGenerator.Shuffle(ids);
            for (int i=0;i<ids.Length;i++)
            {
                Layout[4+2*i]=ids[i];
                Layout[5+2*i]=(byte)RandomNumberGenerator.GetInt32(DestinyBoard.Layouts[ids[i]].Presets.Length);
            }
        }

        public bool FullClear => Stage==DestinyBoard.Stages-1 && Kind==DestinyBoard.Boss;
        public int Finished => Math.Max(0,Stage+(Kind==DestinyBoard.Boss ? 1 : 0));

        public DestinyStep? Next(int phase,int node,int balance)
        {
            if (!Loaded || Ended || FullClear || (uint)phase>=DestinyBoard.Stages || balance<0)
                return null;
            bool first=phase!=Stage;
            if (first && (phase!=Stage+1 || Stage!=-1 && Kind!=DestinyBoard.Boss)) return null;
            int from=first ? 0 : Node;
            var grid=DestinyBoard.Layouts[Layout[4+phase*2]];
            if ((uint)node>=grid.Exits.Length ||
                !(first && node==0) && !grid.Exits[from].Contains((byte)node)) return null;
            int type=grid.Presets[Layout[5+phase*2]][node]-'0';
            // The game also reports the non-combat starting cell. Some
            // transitions go straight to an exit of that cell.
            if (type==DestinyBoard.Start && !first) return null;
            int points=(first ? 0 : StagePoints)+DestinyBoard.Points(phase,type);
            return new(phase,node,type,points,balance);
        }

        public void FinishStep(DestinyStep step,int earned,bool chest)
        {
            Stage=step.Stage; Node=step.Node; Kind=step.Kind;
            StagePoints=step.Points;
            Earned+=earned;
            if (chest) Chests|=1<<Stage;
            Chaos=step.Chaos;
            Rerolled=false;
            ClearRoomChoices();
        }

        public byte[] Results()
        {
            var result=new byte[57];
            result[0]=1;
            WriteDestiny(result,1,Finished);
            WriteDestiny(result,5,Earned);
            for (int i=0;i<DestinyBoard.Stages;++i)
            {
                bool paid=(Chests&(1<<i))!=0;
                WriteDestiny(result,9+8*i,paid ? (int)DestinyBoard.PhaseChest(i) : -1);
                WriteDestiny(result,13+8*i,paid ? 1 : 0);
            }
            return result;
        }
    }

    private bool DestinySolo(GameSession s) => s.SpecialRunKind==0 && s.SpecialRunPartyId==0 &&
        (s.PartyId==0 || _parties.Members(s.PartyId).Count<=1);

    private bool AtDestinyGate(GameSession s) =>
        DestinyCN.AtChapel(s) && DestinyAccess(s) && DestinySolo(s);

    private async Task PrepareDestinyAsync(Stream stream,GameSession s,byte[] body)
    {
        if (body.Length!=0 || !AtDestinyGate(s) || s.Selected is not {} row ||
            await ReadDestinyAsync(s) is not {} book || !AtDestinyGate(s) || s.Selected!=row)
        {
            await SendAsync(stream,s,1,1920,Packets.Fail(20),"destiny-not-ready1920");
            return;
        }
        var seat=DestinyFor(s);
        var run=seat.Pending ??= new DestinyTrip(row.Id,seat.School,book);
        run.MoreGrace=ValidRelics(book,row.AccountId).Contains(400311044);
        var reply=new byte[1+run.Layout.Length];
        reply[0]=1;
        run.Layout.CopyTo(reply,1);
        await SendAsync(stream,s,1,1920,reply,"destiny-grid1920");
    }

    private DestinyTrip? SelectDestiny(GameSession s,byte difficulty)
    {
        if (difficulty!=0 || !AtDestinyGate(s)) return null;
        var seat=DestinyFor(s);
        if (seat.Pending is not { Entered:0 } run || run.Owner!=s.Selected?.Id) return null;
        run.School=seat.School;
        return run;
    }

    private void BeginDestiny(GameSession s,DestinyTrip? trip)
    {
        if (trip==null)
        {
            _destinySeats.Remove(s);
            return;
        }
        var seat=DestinyFor(s);
        seat.Run=trip;
        seat.Pending=null;
        trip.Entered=s.DungeonEnteredAt.UtcTicks;
    }

    private DestinyTrip? ActiveDestiny(GameSession s,bool loading=false)
    {
        if (s.DungeonId!=DestinyCN.Dungeon || s.MapId!=DestinyBoard.StartMap ||
            s.Phase!="Dungeon" && !(loading && s.Phase=="DungeonSelect") ||
            s.PreDungeonTown!=DestinyCN.Town || s.PreDungeonArea!=0 || _store.PostgresUp ||
            !CurrentPlayer(s) || s.Selected is not {Level:>=100} row || !DestinySolo(s) ||
            !VisibleTogether(DestinyCN.Event)) return null;
        var run=DestinyFor(s).Run;
        return run!=null && run.Owner==row.Id && run.Entered!=0 &&
            run.Entered==s.DungeonEnteredAt.UtcTicks && (loading || run.Loaded) ? run : null;
    }

    // The DGN has one 0,0 BB room. Only its two original fixed actors
    // belong in N29; the event client owns all subsequent local waves.
    private static byte[] DestinyStartMap(int level)
    {
        byte basis=(byte)Math.Clamp(level,1,100);
        return Packets.StartMap(DestinyBoard.StartMap,523124044u,null,placements:
            [(400,407003951u,basis,3,0,255),(401,500000186u,basis,3,0,255)]);
    }

    private async Task DestinyRemovalAsync(Stream stream,GameSession s,byte[] body)
    {
        if (body.Length<4 || ActiveDestiny(s)==null ||
            BitConverter.ToUInt32(body) is not (400u or 401u)) return;
        ushort actor=BitConverter.ToUInt16(body);
        await SendAsync(stream,s,0,38,Packets.GroundDeath(actor,0,[]),"destiny-anchor38");
    }

    private async Task LoadDestinyAsync(Stream stream,GameSession s)
    {
        if (ActiveDestiny(s,loading:true) is not {Ended:false} run)
        {
            await SendAsync(stream,s,1,37,Packets.Fail(20),"destiny-no-load37");
            return;
        }
        run.Loaded=true;
        s.Phase="Dungeon";
        await SendAsync(stream,s,1,37,Packets.Ack(),"destiny-load37");
        await SendAsync(stream,s,0,30,new byte[5],"destiny-ready30");
        await PublishDestinyAsync(stream,s);
    }

    private async Task ReportDestinyAsync(Stream stream,GameSession s,byte[] body)
    {
        bool accepted=false;
        int recipient=s.Selected?.Id ?? 0;
        string? mail=null;
        int relic=0;
        if (body.Length==19 && !s.PlayerDead && ActiveDestiny(s) is {Ended:false} trip)
        {
            // Only the last six bytes are assigned by the 100CN completion
            // action. Its chaos points can only buy temporary shop cards.
            int phase=body[13],node=body[14],balance=BitConverter.ToInt32(body,15);
            if (trip.Stage==phase && trip.Node==node) accepted=true;
            else if (trip.Next(phase,node,balance) is {} step)
            {
                if (step.Kind is DestinyBoard.Boss or DestinyBoard.Elite)
                {
                    var outcome=await CommitDestinyStepAsync(s,trip,step);
                    accepted=outcome.Saved;
                    mail=outcome.Mail;
                    relic=outcome.Relic;
                }
                else
                {
                    trip.FinishStep(step,0,false);
                    accepted=true;
                }
            }
        }
        await SendAsync(stream,s,1,1921,accepted?Packets.Ack():Packets.Fail(20),
            accepted?"destiny-step1921":"destiny-unexpected-node1921");
        if (!accepted || recipient<=0 || !CurrentPlayer(s) || s.Selected?.Id!=recipient) return;
        if (mail!=null)
        {
            await AlarmMailboxAsync(recipient);
            await ActivityFeedbackAsync(stream,s,$"命运抉择Ⅱ · {mail} 已寄到当前角色邮箱。");
        }
        if (relic!=0)
            await ActivityTextAsync(stream,s,"命运抉择Ⅱ · 获得 1 件活动装备，已存入账号共用栏，回城后可在活动窗口佩戴。");
    }

    private async Task FinishDestinyAsync(Stream stream,GameSession s,byte[] body)
    {
        if (body.Length!=8 || BitConverter.ToInt32(body,4)!=0 || ActiveDestiny(s) is not {} run)
        {
            await SendAsync(stream,s,1,1894,Packets.Fail(20),"destiny-no-run1894");
            return;
        }
        // C1894 displays already saved receipts. It cannot create a clear
        // by reporting a higher phase, nor claim the same reward twice.
        run.Ended=true;
        await SendAsync(stream,s,1,1894,run.Results(),"destiny-result1894");
    }
}
