#nullable enable
using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;

namespace FreshRoot;

public sealed partial class GameServer
{
    internal sealed record JarView(int Character,int Day,long Schedule,long Revision,bool Free);
    private sealed record JarDraw(FestivalRules.Loot Picked,int[] Energy,int Coins,int Paid,int Left);

    private static uint JarEnergyMask(int paid)
    {
        uint mask=0;
        for (int i=0;i<FestivalRules.Energy.Length;i++)
            if (paid>=FestivalRules.Energy[i].Threshold)mask|=1u<<i;
        return mask;
    }

    // N2134: four per-pool bitmaps in script order, a used-free counter,
    // eligible purchases and the account's cumulative mail receipt mask.
    private static byte[] JarStatus(JarBook book,int day)
    {
        var body=new byte[28];
        for (int i=0;i<FestivalRules.Jars.Length;i++)
        {
            var pool=FestivalRules.Jars[i];
            if (pool.Unlimited || !book.Drawn.TryGetValue(pool.Id,out var used) || used==null) continue;
            uint mask=0;
            for (int slot=0;slot<pool.Items.Length;slot++)
                if (used.Contains(pool.Items[slot].Item)) mask|=1u<<slot;
            BitConverter.TryWriteBytes(body.AsSpan(i*4,4),mask);
        }
        body[16]=(byte)(book.FreeDay==day?1:0);
        BitConverter.TryWriteBytes(body.AsSpan(20,4),book.Paid);
        BitConverter.TryWriteBytes(body.AsSpan(24,4),JarEnergyMask(book.Paid));
        return body;
    }

    private async Task PublishJarsAsync(Stream stream,GameSession s,bool refreshOnly=false)
    {
        if (_store.PostgresUp || !CurrentPlayer(s) || s.Phase!="Town" || s.Selected is not {} row ||
            s.Account!=row.AccountId || !VisibleTogether(615)) { s.JarsShown=null; return; }
        long schedule=Activities.Read().Revision;
        int day=FestivalDay(DateTimeOffset.UtcNow);
        if (refreshOnly && s.JarsShown is {} previous && previous.Character==row.Id &&
            previous.Day==day && previous.Schedule==schedule) return;
        var state=await EnsureAuctionStateAsync();
        JarBook book;
        await _auctionLock.WaitAsync();
        try
        {
            if (!CurrentPlayer(s) || s.Selected?.Id!=row.Id || row.AccountId!=s.Account ||
                schedule!=Activities.Read().Revision || !VisibleTogether(615)) return;
            book=ReadFestival(state,row.AccountId).Jars;
            if (book.Paid<0 || book.Drawn==null || book.FreeDay>day) { s.JarsShown=null; return; }
        }
        finally { _auctionLock.Release(); }
        await SendAsync(stream,s,0,2134,JarStatus(book,day),"jarshop-state2134");
        if (s.Selected?.Id==row.Id && s.Account==row.AccountId)
            s.JarsShown=new(row.Id,day,schedule,book.Revision,book.FreeDay<day);
    }

    private static byte[] JarReply(int action,int argument,params int[] values)
    {
        var bytes=new byte[45];
        bytes[0]=1;
        BitConverter.TryWriteBytes(bytes.AsSpan(1,4),615);
        BitConverter.TryWriteBytes(bytes.AsSpan(5,4),action);
        BitConverter.TryWriteBytes(bytes.AsSpan(9,4),argument);
        for (int i=0;i<values.Length;i++)BitConverter.TryWriteBytes(bytes.AsSpan(13+i*4,4),values[i]);
        return bytes;
    }

    private async Task HandleJarShopAsync(Stream stream,GameSession s,byte[] body)
    {
        // Both the button and countdown submit C680 (615,1,zero-based jar).
        int slot=body.Length==12 && BitConverter.ToInt32(body,4)==1?BitConverter.ToInt32(body,8):-1;
        // The wood jar's free draw and paid draw have exactly the same C680 body.
        // A second callback can arrive after the server has sent the new N2134.
        var clock=CurrentPlayer(s) && s.Selected is {} owner ? Clock03(s,owner.Id) : null;
        if (clock?.LastDanjinDraw is {} last && last.Slot==slot &&
            s.JarsShown is {} page && page.Character==clock.Character && page.Day==last.Day &&
            Environment.TickCount64-last.Tick<1500)
        {
            await SendBladeSongReplyAsync(stream,s,680,false,eventId:615);
            await PublishJarsAsync(stream,s);
            await ActivityTextAsync(stream,s,"土罐商店 · 刚才的开罐已完成，本次未再扣币。需要再开时请稍后点击。");
            return;
        }
        JarDraw? outcome=null;
        string reason="商店状态已更新，请重新选择袖珍罐。";
        bool ok=slot>=0 && slot<FestivalRules.Jars.Length && s.JarsShown is {} shown &&
            await BuyDanjinJarAsync(stream,s,FestivalRules.Jars[slot].Id,shown,draw=>outcome=draw,text=>reason=text);
        if (!ok || outcome==null)
        {
            await SendBladeSongReplyAsync(stream,s,680,false,eventId:615);
            if (!VisibleTogether(615)) reason="商店未开启。";
            else if (s.Phase!="Town") reason="请回城后打开商店。";
            if (CurrentPlayer(s)) await ActivityFeedbackAsync(stream,s,"土罐商店 · 本次未扣特制金币。"+reason);
        }
        else
        {
            if (clock!=null && s.JarsShown is {} drawn && drawn.Character==clock.Character)
                clock.LastDanjinDraw=(slot,drawn.Day,Environment.TickCount64);
            await SendAsync(stream,s,1,680,JarReply(1,slot,checked((int)outcome.Picked.Item),
                outcome.Picked.Count),"jarshop-open680");
            // This second display takes the zero-based indices of only the
            // newly mailed tiers. No additional withdrawal or reward writes.
            if (outcome.Energy.Length>0)
                await SendAsync(stream,s,1,680,JarReply(2,outcome.Energy.Length,outcome.Energy),"jarshop-tiers680");
            string cost=outcome.Coins==0 ? "今日免费木罐已用，不增加能量，再开需要特制金币" : $"已用特制金币 ×{outcome.Coins}";
            string stock=outcome.Left<0 ? "" : outcome.Left==0 ? "，该罐已售罄" : $"，该罐还剩{outcome.Left}种";
            int shared=s.Account is {} account ? _store.AdventureMaterials(account).Festival.DanjinCoin : 0;
            await ActivityTextAsync(stream,s,$"土罐商店 · {cost}，公共仓库特制金币余 {shared}，累计付费开罐 {outcome.Paid} 次{stock}。");
        }
        await PublishJarsAsync(stream,s);
    }
}
