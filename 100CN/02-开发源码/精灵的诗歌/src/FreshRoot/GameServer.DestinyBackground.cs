#nullable enable
using System;
using System.Buffers.Binary;
using System.IO;
using System.Linq;
using System.Threading.Tasks;

namespace FreshRoot;

public sealed partial class CharStore
{
    internal static AuctionEdit? PlanRosterImage(CharRow row,int slot,uint item)
    {
        if (item is not (DestinyCN.DestinyImageVoucher or ForestFestival.Background) ||
            !AllowedBagPosition(row,item,slot)) return null;
        var root=PrepareBagRemoval(row,[(0u,slot,item,1L)],out var bag);
        if (root==null) return null;
        var next=WriteReceivedItems(row,root.ToJsonString(),bag);
        return next==null ? null : new AuctionEdit(row,row with { StateJson=next });
    }
}

public sealed partial class GameServer
{
    // selectcharacterver2_cn.etc: basic group 0 is built in. The CN
    // "Gate of Chaos" voucher grants group 1, image 5. Learning and
    // selecting it are separate account operations in the native UI.
    private const byte DestinyImageGroup=1;
    private const ushort DestinyImageNumber=5;
    private const ushort ForestImageNumber=8;
    private const uint LearnRosterImage=242;
    private sealed partial record Festival
    {
        public long DestinyImageUntil {get;init;}
        public bool HasForestImage {get;init;}
        public byte RosterImageGroup {get;init;}
        public ushort RosterImageNumber {get;init;}

        internal bool HasDestinyImage(long now) =>
            DestinyImageUntil>now && DestinyImageUntil<=int.MaxValue;

        internal bool CanSelectImage(byte group,ushort image,long now) =>
            group==0 && image<=5 ||
            group==DestinyImageGroup && (ModCatalog.GalleryEnabled && image<=ForestImageNumber ||
                image==DestinyImageNumber && HasDestinyImage(now) ||
                image==ForestImageNumber && HasForestImage);

        internal byte[] Images1767(long now)
        {
            // Chosen group:u8, image:i16, count:u8, then each extra
            // image as group:u8 + image:i16 + absolute end:i32.
            bool destiny=HasDestinyImage(now);
            bool gallery=ModCatalog.GalleryEnabled;
            int count=gallery ? ForestImageNumber+1 : (destiny ? 1 : 0)+(HasForestImage ? 1 : 0);
            var packet=new byte[4+7*count];
            if (CanSelectImage(RosterImageGroup,RosterImageNumber,now))
            {
                packet[0]=RosterImageGroup;
                BinaryPrimitives.WriteUInt16LittleEndian(packet.AsSpan(1),RosterImageNumber);
            }
            void Append(ushort number,int until)
            {
                int offset=4+7*packet[3]++;
                packet[offset]=DestinyImageGroup;
                BinaryPrimitives.WriteUInt16LittleEndian(packet.AsSpan(offset+1),number);
                BinaryPrimitives.WriteInt32LittleEndian(packet.AsSpan(offset+3),until);
            }
            // 100CN selectcharacterver2_cn.etc group 1 is zero-based. Only the
            // view changes. Voucher ownership and actual deadlines stay separate.
            if (gallery)
            {
                for(ushort i=0;i<=ForestImageNumber;i++)Append(i,int.MaxValue);
                return packet;
            }
            if (destiny) Append(DestinyImageNumber,(int)DestinyImageUntil);
            // The permanent unlock is a bool. The native field is a signed absolute time.
            if (HasForestImage) Append(ForestImageNumber,int.MaxValue);
            return packet;
        }
    }

    private async Task SendRosterImagesAsync(Stream stream,GameSession s)
    {
        if (!s.Authed || s.Account is not {} account) return;
        byte[] data=new byte[4];
        if (!_store.PostgresUp)
        {
            var state=await EnsureAuctionStateAsync();
            await _auctionLock.WaitAsync();
            try { data=ReadFestival(state,account).Images1767(DateTimeOffset.UtcNow.ToUnixTimeSeconds()); }
            finally { _auctionLock.Release(); }
        }
        await SendAsync(stream,s,0,1767,data,"roster-images1767");
    }

    private async Task SelectRosterImageAsync(Stream stream,GameSession s,byte[] body)
    {
        if (body.Length!=3 || _store.PostgresUp || !s.Authed || s.Account is not {} account ||
            s.Selected!=null || s.Phase!="CharacterList") return;
        byte group=body[0];
        ushort number=BitConverter.ToUInt16(body,1);
        var state=await EnsureAuctionStateAsync();
        await _auctionLock.WaitAsync();
        try
        {
            if (s.Account!=account || !s.Authed || s.Selected!=null || s.Phase!="CharacterList") return;
            var old=ReadFestival(state,account);
            if (old.CanSelectImage(group,number,DateTimeOffset.UtcNow.ToUnixTimeSeconds()) &&
                (old.RosterImageGroup!=group || old.RosterImageNumber!=number))
            {
                var change=BeginAuctionChange(state);
                change.Added.Festivals[account]=old with {RosterImageGroup=group,RosterImageNumber=number};
                if (!CommitAuctionChange(state,change)) _log.Write("roster-image-save-failed");
            }
        }
        finally { _auctionLock.Release(); }
        // Reread the stored choice on invalid, stale or failed requests.
        await SendRosterImagesAsync(stream,s);
    }

    private async Task<bool> UseDestinyImageAsync(Stream stream,GameSession s,byte[] body)
    {
        if (body.Length!=19 || s.Selected is not {} row) return false;
        ushort slot=BitConverter.ToUInt16(body,0);
        uint action=BitConverter.ToUInt32(body,7);
        long item=CharStore.GetInventory(row).FirstOrDefault(i=>i.Slot==slot).ItemId;
        bool forest=item==ForestFestival.Background;
        if (action!=LearnRosterImage && !forest && item!=DestinyCN.DestinyImageVoucher) return false;
        bool valid=action==LearnRosterImage && body[2]==0 && BitConverter.ToUInt32(body,3)==0 &&
            BitConverter.ToUInt32(body,11)==0 && BitConverter.ToUInt32(body,15)==0;
        CharStore.AuctionEdit? saved=null;
        bool Allowed()=>!DestinyCN.AtInn(s) && (forest ? InForestShopTown(s) :
            item==DestinyCN.DestinyImageVoucher && DestinyInTown(s));
        if (valid && Allowed())
        {
            var state=await EnsureAuctionStateAsync();
            await _auctionLock.WaitAsync();
            try
            {
                var now=DateTimeOffset.UtcNow;
                var old=ReadFestival(state,row.AccountId);
                DateTimeOffset stop=default;
                bool learn=forest ? !old.HasForestImage :
                    !old.HasDestinyImage(now.ToUnixTimeSeconds()) &&
                    Activities.DestinyBackgroundUntil(now,out stop) && stop.ToUnixTimeSeconds()<=int.MaxValue;
                if (row==s.Selected && Allowed() && learn &&
                    CharStore.PlanRosterImage(row,slot,(uint)item) is {} edit)
                {
                    // Save the original use-time deadline with payment. Reopening
                    // or rescheduling this event must never extend an old image.
                    var change=BeginAuctionChange(state);
                    var next=forest ? old with {HasForestImage=true} : old with {DestinyImageUntil=stop.ToUnixTimeSeconds()};
                    if (!forest && old.RosterImageGroup==DestinyImageGroup && old.RosterImageNumber==DestinyImageNumber)
                        next=next with {RosterImageGroup=0,RosterImageNumber=0};
                    change.Added.Festivals[row.AccountId]=next;
                    if (CommitAuctionChange(state,change,edit))
                    {
                        saved=edit;
                        ApplyTicketRow(s,edit.After);
                    }
                }
            }
            finally { _auctionLock.Release(); }
        }
        if (saved==null)
        {
            await SendTicket507FailAsync(stream,s,slot,action);
            if (forest) await ActivityTextAsync(stream,s,"请在赛丽亚房间外的普通城镇使用，已获得的特殊背景无法重复学习。");
            return true;
        }
        // The native 507 handler still looks up the voucher by slot.
        var ack=new byte[8];
        ack[0]=1;
        BinaryPrimitives.WriteUInt16LittleEndian(ack.AsSpan(1),slot);
        BinaryPrimitives.WriteUInt32LittleEndian(ack.AsSpan(4),action);
        await SendAsync(stream,s,1,507,ack,"destiny-image-learn507");
        await SendQuestInventoryChangesAsync(stream,s,saved.Before,saved.After);
        if (forest) await ActivityFeedbackAsync(stream,s,"已获得精灵咏叹调背景。返回角色选择，在设置的特殊背景画面中选择使用。");
        return true;
    }
}
