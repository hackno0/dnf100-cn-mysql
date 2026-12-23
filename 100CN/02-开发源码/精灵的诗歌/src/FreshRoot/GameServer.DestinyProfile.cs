#nullable enable
using System;
using System.Buffers.Binary;
using System.IO;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Threading.Tasks;

namespace FreshRoot;

public sealed partial class GameServer
{
    private sealed partial record Festival
    {
        public DestinyBook Destiny { get; init; }=new();
    }

    // Persistent rewards and allocations are account-wide. Room selection,
    // chaos points, purchases and cards are local to one attempt.
    private sealed partial record DestinyBook
    {
        public int Day { get; init; }=-1;
        public int Paid { get; init; }
        public int Angel { get; init; }
        public int[] Bless { get; init; }=new int[DestinyBoard.Traits];
        public int[] Sins { get; init; }=new int[DestinyBoard.Traits];
        public bool FinalCleared { get; init; }
        public bool AuraPaid { get; init; }
        public int StoryWeek { get; init; }=-1;
        public int Chapters { get; init; }
        public int StoryViewed { get; init; }
        public bool BookPaid { get; init; }

        public bool Valid()
        {
            if (Angel is <0 or >DestinyBoard.MaxBlessing || Paid is <0 or >31 ||
                Bless==null || Sins==null || Chapters is <0 or >DestinyBoard.StoryCount ||
                StoryViewed<0 || StoryViewed>Chapters) return false;
            int spent=DestinyBoard.Total(Bless,false), sin=DestinyBoard.Total(Sins,true);
            return spent>=0 && spent<=Angel && sin is >=0 and <=DestinyBoard.MaxSins &&
                (FinalCleared || sin==0);
        }

        public DestinyBook? Allocate(int action,int id)
        {
            bool sins=action>=4;
            if (!Valid() || action is <1 or >6 || sins && !FinalCleared) return null;
            var levels=(int[])(sins ? Sins : Bless).Clone();
            if (action is 3 or 6) Array.Clear(levels);
            else
            {
                if ((uint)id>=DestinyBoard.Traits) return null;
                levels[id]+=action is 1 or 4 ? 1 : -1;
            }
            var next=sins ? this with {Sins=levels} : this with {Bless=levels};
            return next.Valid() ? next : null;
        }
    }

    private sealed class DestinySeat
    {
        internal int Character;
        internal int School=-1;
        internal DestinyTrip? Pending;
        internal DestinyTrip? Run;
    }

    private readonly ConditionalWeakTable<GameSession,DestinySeat> _destinySeats=new();

    private DestinySeat DestinyFor(GameSession s)
    {
        var seat=_destinySeats.GetValue(s,_=>new DestinySeat());
        int current=s.Selected?.Id ?? -1;
        if (seat.Character!=current)
        {
            seat.Character=current;
            seat.School=-1;
            seat.Pending=seat.Run=null;
        }
        return seat;
    }

    private static void WriteDestiny(byte[] bytes,int offset,int value) =>
        BinaryPrimitives.WriteInt32LittleEndian(bytes.AsSpan(offset,4),value);

    private async Task<DestinyBook?> ReadDestinyAsync(GameSession s)
    {
        if (_store.PostgresUp || !CurrentPlayer(s) || s.Selected is not {Level:>=100} row ||
            !VisibleTogether(DestinyCN.Event)) return null;
        var state=await EnsureAuctionStateAsync();
        await _auctionLock.WaitAsync();
        try
        {
            if (!CurrentPlayer(s) || s.Selected?.Id!=row.Id || s.Account!=row.AccountId ||
                !VisibleTogether(DestinyCN.Event)) return null;
            var book=ReadFestival(state,row.AccountId).Destiny;
            return book is not null && book.Valid() ? book : null;
        }
        finally { _auctionLock.Release(); }
    }

    private static byte[] BuildDestinyStatus2055(DestinyBook book,int[] relics)
    {
        var status=new byte[178];
        // The native profile deducts Bless[] from the total for display.
        WriteDestiny(status,1,book.Angel);
        // Native profile lookups use traits 1..7; keep account arrays and rules zero-based.
        for (int id=0;id<DestinyBoard.Traits;++id)
        {
            WriteDestiny(status,0x11+8*id,id+1);
            WriteDestiny(status,0x15+8*id,book.Bless[id]);
            WriteDestiny(status,0x4d+8*id,id+1);
            WriteDestiny(status,0x51+8*id,book.Sins[id]);
        }
        WriteDestiny(status,0x49,DestinyBoard.Total(book.Sins,true));
        for (int i=0;i<relics.Length;++i) WriteDestiny(status,0x86+4*i,relics[i]);
        WriteDestiny(status,0xaa,book.FinalCleared ? 1 : 0);
        // 439/440 use 150-161 for the book. A six-chapter book still has index 5.
        status[150]=(byte)(book.BookPaid && book.StoryViewed==DestinyBoard.StoryCount ? 1 : 0);
        status[151]=(byte)(book.StoryViewed>=book.Chapters ? 1 : 0);
        WriteDestiny(status,152,Math.Clamp(book.Chapters-1,0,DestinyBoard.StoryCount-1));
        for(int i=0;i<book.Chapters;i++) status[156+i]=1;
        return status;
    }

    private async Task PublishDestinyAsync(Stream stream,GameSession s)
    {
        var book=await ReadDestinyAsync(s);
        if (book==null) return;
        var status=BuildDestinyStatus2055(book,ValidRelics(book,s.Selected!.AccountId));
        await SendAsync(stream,s,0,2055,status,"destiny-status2055");
    }

    // Action 7 carries no index. Acknowledge the last available chapter only.
    // Unlocks and the one-time book mail remain with the actual stage result.
    private async Task<bool> ReadDestinyChapterAsync(GameSession s)
    {
        bool Allowed()=>CurrentPlayer(s) && !_store.PostgresUp &&
            (DestinyAccess(s) || ActiveDestiny(s)!=null);
        if(!Allowed() || s.Selected is not {} row || row.AccountId!=s.Account) return false;
        var state=await EnsureAuctionStateAsync();
        await _auctionLock.WaitAsync();
        try
        {
            if(!Allowed() || s.Selected!=row || row.AccountId!=s.Account) return false;
            var festival=ReadFestival(state,row.AccountId);
            if(festival.Destiny is not {} book || !book.Valid()) return false;
            if(book.StoryViewed>=book.Chapters) return true;
            var change=BeginAuctionChange(state);
            change.Added.Festivals[row.AccountId]=festival with {Destiny=book with {StoryViewed=book.Chapters}};
            return CommitAuctionChange(state,change);
        }
        finally { _auctionLock.Release(); }
    }

    private static DestinyBook? AllocateNativeDestinyTrait(DestinyBook book,int action,int nativeTraitId)
    {
        // Reset carries no trait ID. Only +/- has one and it is the canonical
        // ID (1..7), not the zero-based display/rules index stored in the book.
        if (action is 3 or 6) return book.Allocate(action,-1);
        if (action is not (1 or 2 or 4 or 5) || nativeTraitId is <1 or >DestinyBoard.Traits) return null;
        return book.Allocate(action,nativeTraitId-1);
    }

    private async Task RequestDestinyAsync(Stream stream,GameSession s,byte[] body)
    {
        int action=body.Length>=8 ? BitConverter.ToInt32(body,4) : -1;
        int id=body.Length>=12 ? BitConverter.ToInt32(body,8) : -1;
        bool ok=false;
        if (action==7)
        {
            ok=body.Length==8 && await ReadDestinyChapterAsync(s);
            if(ok) await PublishDestinyAsync(stream,s);
            await ReplyActivity03Async(stream,s,DestinyCN.Event,body,ok,"destiny-chapter");
            return;
        }
        if (action==8)
        {
            await DestinyShopActionAsync(stream,s,body,action);
            return;
        }
        if (DestinyAccess(s) && DestinyCN.AtChapel(s))
        {
            var seat=DestinyFor(s);
            if (action==9 && body.Length==12 && id is 0 or 1)
            {
                // The two initial choices select basilica/cappella. No item
                // or permanent skill is granted by choosing a school.
                seat.School=id;
                ok=true;
            }
            else if (action is >=1 and <=6 && body.Length==(action is 3 or 6 ? 8 : 12))
            {
                ok=await FestivalOperationAsync(stream,s,DestinyCN.Event,(row,old,day)=>
                {
                    if (!DestinyAccess(s) || !DestinyCN.AtChapel(s) ||
                        old.Destiny is not {} book || AllocateNativeDestinyTrait(book,action,id) is not {} next) return null;
                    return new(old with {Destiny=next},null,[]);
                });
                if (ok) seat.Pending=null;
            }
        }
        await PublishDestinyAsync(stream,s);
        await ReplyActivity03Async(stream,s,DestinyCN.Event,body,ok,"destiny");
    }
}
