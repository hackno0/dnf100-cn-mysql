#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;

namespace FreshRoot;

public sealed partial class CharStore
{
    // Seria.npc 的商店 15。三个礼盒先按需要材料换取，开盒时再按 booster info 产生两个实物。
    internal static long SeriaDanjinPrice(uint box) => box switch
    {
        490711078=>490708133,490711079=>490708134,490711080=>490708135,_=>0
    };

    internal static (uint Product,int Quantity) DanjinContents(long source) => source switch
    {
        490711013=>(490711015,1),_=>(0,0)
    };

    internal NpcBuyResult? ConvertDanjin(CharRow row,uint box,uint quantity)
    {
        long price=SeriaDanjinPrice(box);
        if(price==0 || quantity is 0 or >1000 || row.Level<1) return null;
        var edit=FestivalExchange(row,[(price,(int)quantity,null)],box,(int)quantity);
        if(edit==null || edit.FestivalCost!=null) return null;
        var bag=GetInventory(row);
        var gains=GetInventory(edit.After).Where(i=>i.ItemId==box && !bag.Contains(i)).ToArray();
        if(gains.Length!=1 || gains[0].Count>1000) return null;
        var next=CommitCharacterState(row,edit.After.StateJson);
        return next==null ? null : new(next,gains[0].Slot,box,gains[0].Count);
    }

    internal NpcBuyResult? UnpackDanjin(CharRow row,ushort slot,long source)
    {
        var (item,quantity)=DanjinContents(source);
        if(quantity<=0 || row.Level<1) return null;
        var edit=FestivalExchange(row,[(source,1,slot),(490711014,1,null)],item,quantity);
        if(edit==null || edit.FestivalCost!=null) return null;
        var bag=GetInventory(row);
        var gains=GetInventory(edit.After).Where(i=>i.ItemId==item && !bag.Contains(i)).ToArray();
        if(gains.Length!=1) return null;
        var next=CommitCharacterState(row,edit.After.StateJson);
        return next==null ? null : new(next,gains[0].Slot,item,gains[0].Count);
    }
}

public sealed partial class GameServer
{
    private bool CanUseDanjin(GameSession s) =>
        CurrentPlayer(s) && s.Phase=="Town" && s.Selected?.AccountId==s.Account &&
        s.Selected!=null && s.SpecialRunKind==0 && s.SpecialRunPartyId==0 &&
        VisibleTogether(2636) && !_store.PostgresUp;

    private async Task OpenDanjinItemAsync(Stream stream,GameSession s,ushort slot,long source,byte[]? use)
    {
        var row=s.Selected;
        // 笔记本的 C27 与 C44 共用同一份普通城镇使用限制。
        var result=row!=null && CanUseDanjin(s) && SupplyAvailable(s,source)
            ? _store.UnpackDanjin(row,slot,source) : null;
        if(row==null || result==null)
        {
            await SendAsync(stream,s,1,(ushort)(use==null?27:44),Packets.Fail(20),"danjin-conversion-rejected");
            if (row!=null && CurrentPlayer(s))
                await ActivityFeedbackAsync(stream,s,!Activities.Enabled(DanjinClassic.Event)
                    ? "土罐活动当前未开启，材料已保留。"
                    : IsAnyRaidChannel(s) ? "土罐合成 · 请回到普通城镇再使用，笔记本和钥匙已保留。"
                    : "土罐合成未成功。请在城镇准备未锁定的笔记本和钥匙各1份，给消耗品栏留出位置。");
            return;
        }
        ApplyTicketRow(s,result.Row);
        if(use==null)
        {
            var ack=new List<byte>{1};
            Wire.PutU16(ack,slot);
            int received=CharStore.DanjinContents(source).Quantity;
            ack.AddRange(Packets.UpdateItem14(result.Slot,result.Item,received).AsSpan(3).ToArray());
            Wire.PutU32(ack,0);
            await SendAsync(stream,s,1,27,ack.ToArray(),"danjin-conversion27");
        }
        else await SendGrowthUseAckAsync(stream,s,slot,source,use);
        await SendQuestInventoryChangesAsync(stream,s,row,result.Row);
        await PublishBagReceiptAsync(stream,s,"土罐合成 · 笔记本和钥匙各用1份",row,result.Row,DanjinRewardName);
    }

    // 只在原生单开或十连得到确认后调用。跳过动画和重发结果均只读 LastClassic。
    private sealed record ClassicBatch(int Character,long Revision,LuckyResult[] Draws)
    {
        public ulong[] MailIds { get; init; }=[];
    }
    private sealed partial record Festival
    {
        public ClassicBatch? LastClassic { get; init; }
    }

    // Entry reminder only. No roll, inventory, state transition or new letter.
    private async Task RemindClassicMailAsync(Stream stream,GameSession s)
    {
        if (!CanUseDanjin(s) || s.Selected is not {} owner) return;
        var clock=Clock03(s,owner.Id);
        var state=await EnsureAuctionStateAsync();
        string message;
        await _auctionLock.WaitAsync();
        try
        {
            if (!CanUseDanjin(s) || s.Selected!=owner ||
                ReadFestival(state,owner.AccountId).LastClassic is not {} batch ||
                batch.Character!=owner.Id || batch.Revision<=clock.ClassicReminder ||
                batch.Draws is not { Length:1 or 10 } || batch.MailIds==null ||
                batch.MailIds.Length!=batch.Draws.Length*2) return;
            var ids=batch.MailIds.ToHashSet();
            if (ids.Count!=batch.MailIds.Length) return;
            long now=AuctionNow();
            int pending=state.Mails.Count(m=>ids.Contains(m.Id) &&
                IsRecipient(m,owner.Id,owner.AccountId,now) && !m.Claimed && m.Items.Any(i=>!i.Claimed));
            if (pending==0) return;
            clock.ClassicReminder=batch.Revision;
            message=$"土罐 · 上次开罐记录（第 {batch.Revision} 批）共 {batch.Draws.Length} 罐，已寄给「{owner.Name}」{ids.Count} 封信，还有 {pending} 封待领。";
        }
        finally { _auctionLock.Release(); }
        if (CanUseDanjin(s) && s.Selected?.Id==owner.Id)
            await ActivityTextAsync(stream,s,message);
    }

    // The native button stays disabled until the previous result arrives.
    // Do not deduplicate equal bodies. They are legitimate after that result.
    private static void MarkClassicReply(Stream stream,ActivityClock03 clock)
    {
        clock.ClassicQueuedBytes=0;
        if (stream is not System.Net.Sockets.NetworkStream link) return;
        try { clock.ClassicQueuedBytes=link.Socket.Available; }
        catch (System.Net.Sockets.SocketException) { }
        catch (ObjectDisposedException) { }
    }

    // C1956 has a 13-byte client prefix followed by mode, bag slot and
    // item. The native inventory view chooses the first slot and separately
    // checks the full stack total. Never accept the submitted item as a draw.
    private async Task HandleDanjinJarAsync(Stream stream,GameSession s,byte[] body)
    {
        if (body.Length!=20 || body[13]>1 || BitConverter.ToUInt32(body,16)!=DanjinClassic.Jar ||
            !CanUseDanjin(s) || s.Selected is not {} owner)
        {
            await SendAsync(stream,s,1,1956,Packets.Fail(20),"danjin-jar-invalid1956");
            if (CurrentPlayer(s)) await ActivityFeedbackAsync(stream,s,!Activities.Enabled(DanjinClassic.Event)
                ? "土罐活动当前未开启，袖珍罐已保留。"
                : "未能开罐。请在普通城镇重新选择土罐的袖珍罐。");
            return;
        }
        var clock=Clock03(s,owner.Id);
        if (clock.ClassicBeforeReply)
        {
            await SendAsync(stream,s,1,1956,Packets.Fail(20),"danjin-before-reply1956");
            await ActivityTextAsync(stream,s,"土罐 · 上一批结果发出前已收到这次请求，本次未再扣罐或寄信。");
            return;
        }
        byte mode=body[13];
        ushort slot=BitConverter.ToUInt16(body,14);
        int count=mode==0 ? 1 : 10;
        string reason="开罐未成功。请确认账号状态并重试。";
        long schedule=Activities.Read().Revision;
        ClassicBatch? batch=null;
        bool ok=await FestivalOperationAsync(stream,s,DanjinClassic.Event,(row,current,day)=>
        {
            long revision=current.LastClassic?.Revision??0;
            reason="请回到普通城镇，确认袖珍罐所在栏位和道具锁后重试。";
            if (revision is <0 or long.MaxValue || owner!=row || schedule!=Activities.Read().Revision ||
                !CanUseDanjin(s) || IsAnyRaidChannel(s) || CharStore.LockedInBag(row,slot) ||
                !CharStore.AllowedBagPosition(row,DanjinClassic.Jar,slot)) return null;
            var inventory=CharStore.GetInventory(row);
            if (inventory.Count(i=>i.Slot==slot)!=1 ||
                !inventory.Any(i=>i.Slot==slot && i.ItemId==DanjinClassic.Jar && i.Count>0)) return null;
            reason=$"需要{count}个可用的土罐袖珍罐，请核对数量和道具锁。";
            var edit=_store.FestivalExchange(row,[(DanjinClassic.Jar,count,(int?)slot)]);
            if (edit==null || edit.FestivalCost!=null) return null;
            reason="奖励未保存，请检查活动状态后重试。";
            var results=RollClassicJars(count);
            if (results.Length!=count) return null;
            var letters=new List<Letter>(count*2);
            foreach (var pair in results)
            {
                if (GradeCode(pair.Grade)==0) return null;
                foreach (var gift in new[]{pair.Goods,pair.Item})
                {
                    if (gift.Item<=0 || gift.Count<=0 ||
                        (DanjinClassic.Box(gift.Item) &&
                         !GiftCatalog.Contains(gift.Item))) return null;
                    letters.Add(new("土罐","土罐的袖珍罐","土罐的袖珍罐开启奖励已送达。",gift.Item,gift.Count));
                }
            }
            if (schedule!=Activities.Read().Revision || !CanUseDanjin(s)) return null;
            batch=new ClassicBatch(row.Id,revision+1,results);
            return new(current with {LastClassic=batch},edit,letters.ToArray());
        });
        if (!ok || batch==null)
        {
            await SendAsync(stream,s,1,1956,Packets.Fail(20),"danjin-jar-denied1956");
            if (s.Selected?.Id==owner.Id && CurrentPlayer(s))
                await ActivityFeedbackAsync(stream,s,"本次未消耗袖珍罐。"+reason);
            return;
        }
        // The display is built solely from the committed results, never
        // from a second run of the weighted pools. Ten rows even for single.
        var reply=new byte[176];
        reply[0]=1;
        reply[1]=mode;
        for (int i=0;i<batch.Draws.Length;i++)
        {
            var pair=batch.Draws[i];
            int pos=6+i*17;
            reply[pos]=GradeCode(pair.Grade);
            BitConverter.TryWriteBytes(reply.AsSpan(pos+1,4),checked((uint)pair.Goods.Item));
            BitConverter.TryWriteBytes(reply.AsSpan(pos+5,4),checked((uint)pair.Item.Item));
            BitConverter.TryWriteBytes(reply.AsSpan(pos+9,4),pair.Goods.Count);
            BitConverter.TryWriteBytes(reply.AsSpan(pos+13,4),pair.Item.Count);
        }
        clock.ClassicReminder=batch.Revision;
        MarkClassicReply(stream,clock);
        await SendAsync(stream,s,1,1956,reply,"danjin-jar1956");
    }

    private static byte GradeCode(string grade) => grade switch {"b"=>1,"a"=>2,"s"=>3,_=>0};
}
