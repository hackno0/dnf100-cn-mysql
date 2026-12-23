#nullable enable
using System;
using System.IO;
using System.Threading.Tasks;

namespace FreshRoot;

public sealed partial class GameServer
{
    private AeternaDaily? SampleExpedition(GameSession s,AeternaCN.View view)
    {
        long now=Environment.TickCount64;
        view.SampleAt=now+5000;
        if(!CurrentPlayer(s) || !ExpeditionChannel(s) || s.Selected is not {} row ||
            s.Town!=AeternaStory.Town || s.Phase is not ("Town" or "Dungeon" or "DungeonSelect"))
        {
            view.OnlineFrom=-1;
            return null;
        }
        return _store.SampleExpeditionDaily(row,view,now,DateTimeOffset.UtcNow);
    }

    private void LeaveExpedition(GameSession s)
    {
        if(s.ExpeditionView is not {OnlineFrom:>=0} view) return;
        try { SampleExpedition(s,view); }
        catch(Exception ex) { _log.Write("ilrustrea-close "+ex.GetType().Name); }
        view.OnlineFrom=-1;
        view.SampleAt=long.MaxValue;
    }

    private async Task PublishExpeditionDailyAsync(Stream stream,GameSession s,AeternaProgress profile)
    {
        if(profile.Level<AeternaDaily.Unlock || s.ExpeditionView is not {} view) return;
        // N2015 sets the level and initializes the local timer first.
        if(SampleExpedition(s,view) is {} daily)
            await SendAsync(stream,s,0,2016,daily.Packet(),"ilrustrea-mission2016");
    }

    private async Task TickExpeditionDailyAsync(Stream stream,GameSession s,AeternaCN.View view)
    {
        int oldDay=view.DailyAnchor;
        if(SampleExpedition(s,view) is not {} daily) return;
        if(daily.Day!=oldDay || !daily.Done(1) || !view.OnlineFull)
            await SendAsync(stream,s,0,2016,daily.Packet(),"ilrustrea-online2016");
        view.OnlineFull=daily.Done(1);
    }

    private async Task ClaimExpeditionDailyAsync(Stream stream,GameSession s,byte[] body)
    {
        int slot=body.Length is 1 or 14 ? body[^1] : -1;
        var before=s.Selected;
        string reason="请在探险等级 50 级后，前往永恒大陆领取";
        CharRow? saved=null;
        AeternaDaily? current=null;
        if(ExpeditionTown(s) && before!=null && s.ExpeditionView is {} view)
        {
            current=SampleExpedition(s,view);
            if(current!=null) saved=_store.ClaimExpeditionDaily(before,slot,out current,out reason);
            else if(view.OnlineFrom>=0) reason="委托进度暂时无法保存，请稍后重试";
        }
        if(saved==null)
        {
            await SendAsync(stream,s,1,1860,Packets.Fail(20),"ilrustrea-mission-denied1860");
            if(current==null && before!=null && ExpeditionTown(s) &&
                _store.ExpeditionProfile(before) is {Daily:{} last} && last.Day==CharStore.AdventureServiceDay())
                current=last;
            if(current!=null) await SendAsync(stream,s,0,2016,current.Packet(),"ilrustrea-mission-retry2016");
            if(CurrentPlayer(s)) await ActivityFeedbackAsync(stream,s,"永恒大陆 · "+reason+"。");
            return;
        }
        ApplyTicketRow(s,saved);
        await SendAsync(stream,s,1,1860,[1,0,0,0,0],"ilrustrea-mission1860");
        await SendQuestInventoryChangesAsync(stream,s,before!,saved);
        await SendAsync(stream,s,0,2016,current!.Packet(),"ilrustrea-mission-paid2016");
        await PublishBagReceiptAsync(stream,s,"永恒大陆 · 每日委托",before!,saved,AeternaCN.ItemName);
    }
}
