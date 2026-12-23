#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using System.Threading.Tasks;

namespace FreshRoot;

public sealed partial class GameServer
{
    private readonly long _expeditionOpened=Environment.TickCount64;

    private async Task SendExpeditionFieldAsync(Stream stream,GameSession s,bool force)
    {
        if(s.Town!=AeternaStory.Town || s.Phase!="Town" || s.Selected is not {} row ||
            !AeternaCN.Regions.ContainsKey(s.Area)) return;
        var view=s.ExpeditionView;
        long now=Environment.TickCount64;
        if(!force && view!=null && now<view.RefreshAfter) return;
        if(!ExpeditionTown(s)) return;
        if(view==null || view.Character!=row.Id)
            s.ExpeditionView=view=new AeternaCN.View(row.Id,_expeditionOpened);
        view.RefreshAfter=now+1000;
        var field=view.Get(s.Area);
        field.Refresh(now);
        bool changedRegion=view.Shown!=s.Area;
        if(!force && !changedRegion && field.Revision==view.Revision &&
            (view.HardUntil==0 || view.HardUntil>DateTimeOffset.UtcNow.ToUnixTimeSeconds())) return;
        view.HardUntil=0;
        await SendAsync(stream,s,0,2013,field.Snapshot(),"ilrustrea-field2013");
        if(field.HardNotice() is {} notice)
        {
            await SendAsync(stream,s,0,2014,notice,"ilrustrea-hard2014");
            view.HardUntil=BitConverter.ToInt32(notice,12);
            if(changedRegion && view.HardUntil>0)
                await ActivityFeedbackAsync(stream,s,"永恒大陆 · 困难首领全天开放，倒计时结束后可继续挑战。");
        }
        view.Shown=s.Area;
        view.Revision=field.Revision;
    }

    private async Task ExpeditionClockAsync(Stream stream,GameSession s)
    {
        if(s.ExpeditionView is {} scene)
        {
            long now=Environment.TickCount64;
            if(scene.PendingDisguise is {} waiting && !waiting.Waiting(now)) scene.PendingDisguise=null;
            if(scene.CurrentDisguise is {} active && !active.Active(now))
                await ClearExpeditionDisguiseAsync(stream,s,active);
        }
        if(s.ExpeditionView is {} view && Environment.TickCount64>=view.SampleAt)
            await TickExpeditionDailyAsync(stream,s,view);
        if(s.Phase=="Town")
        {
            if(s.Town==AeternaStory.Town) await SendExpeditionFieldAsync(stream,s,false);
            return;
        }
        if(s.Expedition is {Expired:true,Warned:false} run && run.Matches(s) &&
            s.Phase=="Dungeon" && !s.SettlementStarted && CurrentPlayer(s))
        {
            run.Warned=true;
            await ActivityFeedbackAsync(stream,s,"永恒大陆 · 本次挑战已超时，请返回原区域。");
        }
    }

    private AeternaCN.Run? SelectExpedition(GameSession s,byte[] body,out string reason)
    {
        reason="请在永恒大陆当前区域选择可挑战的怪物";
        if(!ExpeditionTown(s) || s.Selected is not {} row || s.Expedition!=null ||
            s.ExpeditionView is not {} view || view.Character!=row.Id || view.Shown!=s.Area ||
            s.SpecialRunPartyId!=0 || body.Length is not (4 or 17)) return null;
        int point=BitConverter.ToInt32(body,body.Length-4);
        var field=view.Get(s.Area);
        var encounter=field.Pick(point);
        if(encounter==null || encounter.Arena.Area!=s.Area || field.Revision!=view.Revision)
            return null;
        if(s.PartyId!=0 && _parties.Members(s.PartyId).Count>1)
        { reason="本机版请单人挑战永恒大陆"; return null; }
        if(_store.ExpeditionProfile(row) is not {} progress)
        { reason="暂时无法读取探险记录"; return null; }
        int minimum=Math.Max(AeternaCN.AreaLevel(s.Area),encounter.Group.RequiredLevel);
        // Check stationary targets against the same ellipse as the client. Moving
        // field monsters can be away from their original point when selected.
        if(encounter.Point.Motion==-1)
        {
            long dx=s.X-encounter.Point.X, dy=(int)((s.Y-encounter.Point.Y)/0.29f);
            if(dx*dx+dy*dy>=200L*200)
            { reason="请靠近首领后再次选择"; return null; }
        }
        if(progress.Level<minimum)
        { reason=$"此挑战需要探险等级 {minimum} 级，当前 {progress.Level} 级"; return null; }
        if(!GmPanelRates.FreeFatigue && CharStore.GetFatigue(row)<1)
        { reason="至少需要 1 点疲劳值"; return null; }
        if(AeternaStory.Linked(encounter.Arena.Id) is not {} door ||
            StoryEntry.Check(s,door,1,encounter.Arena.Difficulty)!=null) return null;
        return new AeternaCN.Run(row,encounter);
    }

    private async Task DenyExpeditionAsync(Stream stream,GameSession s,string message)
    {
        await SendAsync(stream,s,1,1858,Packets.Fail(20),"ilrustrea-entry-denied1858");
        if(!CurrentPlayer(s)) return;
        await ActivityFeedbackAsync(stream,s,"永恒大陆 · "+message+"，本次未扣门票和疲劳。");
        if(ExpeditionTown(s)) await SendExpeditionFieldAsync(stream,s,true);
    }

    private async Task AcceptExpeditionAsync(Stream stream,GameSession s,AeternaCN.Run run)
    {
        // Successful C1858 carries result 0. Preserve the client's unused second value.
        await SendAsync(stream,s,1,1858,[1,0,0,0,0,255,255,255,255],"ilrustrea-entry1858");
        var field=s.ExpeditionView!.Get(run.Pick.Arena.Area);
        await SendAsync(stream,s,0,2013,field.Snapshot(),"ilrustrea-reserved2013");
        if(field.HardNotice() is {} notice)
            await SendAsync(stream,s,0,2014,notice,"ilrustrea-reserved2014");
    }

    private List<DungeonGroundDrop> ExpeditionGround(GameSession s,ushort actor)
    {
        var drops=new List<DungeonGroundDrop>();
        if(s.Expedition is not {} run || !run.Matches(s) ||
            !TryGetRoomMonsterFor(s,actor,out var code,out _,out _)) return drops;
        foreach(var row in AeternaCN.GroundRows(code))
        {
            if(Random.Shared.Next(1000000)>=row.Chance) continue;
            int roll=Random.Shared.Next(10000);
            foreach(var (item,weight) in row.Choices)
            {
                if(roll>=weight) { roll-=weight; continue; }
                ushort scene=checked((ushort)(2000+s.GroundDrops.Count));
                uint key=200000u+scene;
                var drop=new DungeonGroundDrop(key,scene,item,row.Count,s.MapId);
                s.GroundDrops.Add(key,drop);
                drops.Add(drop);
                break;
            }
        }
        return drops;
    }

    private CharStore.StoryClear? SaveExpeditionClear(GameSession s)
    {
        if(!CurrentPlayer(s) || s.Expedition?.Won(s)!=true) return null;
        if(StoryEntry.AeternaNormalBoss(s.DungeonId)) EnsureCardRound(s);
        var saved=_store.CommitExpeditionClear(s,BladeSongOpen());
        if(saved!=null) ApplyTicketRow(s,saved.Row);
        return saved;
    }

    private async Task ReportExpeditionClearAsync(Stream stream,GameSession s,AeternaCN.Run run)
    {
        if(s.Selected is not {} row || _store.ExpeditionProfile(row) is not {} profile) return;
        await SendAsync(stream,s,0,2015,profile.Profile(),"ilrustrea-clear2015");
        await PublishExpeditionDailyAsync(stream,s,profile);
        await PublishExpeditionBooksAsync(stream,s,profile);
        await SendAsync(stream,s,0,561,Packets.ActiveQuestList(
            QuestCatalog.EffectiveAccepted(row,s.AcceptedQuests),row),"ilrustrea-clear561");
        string progress=profile.Level==AeternaCN.MaxLevel ? "探险等级已满" :
            $"获得 {run.Pick.Group.Experience} 点探险经验，当前探险等级 {profile.Level}";
        await ActivityFeedbackAsync(stream,s,$"永恒大陆 · {run.Pick.Arena.Name}已通关，{progress}。");
    }
}
