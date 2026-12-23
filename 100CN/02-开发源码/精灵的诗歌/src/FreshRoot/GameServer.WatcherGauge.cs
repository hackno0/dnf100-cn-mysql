#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;

namespace FreshRoot;

public sealed partial class GameServer
{
    private Task PublishWatcherBalanceAsync(Stream stream,GameSession s,string tag)
    {
        // N2086 reads one absolute value, including on character selection.
        if (s.Selected is not {} row || row.AccountId!=s.Account) return Task.CompletedTask;
        int value=CharStore.WatcherGauge(row);
        return value<0 ? Task.CompletedTask : SendAsync(stream,s,0,2086,BitConverter.GetBytes(value),tag);
    }

    private async Task PublishWatcherTeamAsync(Stream stream,GameSession s)
    {
        if (!CurrentPlayer(s) || !WatcherDungeons.InRoom(s)) return;
        var members=new List<GameSession>{s};
        if (s.PartyId>0)
        {
            foreach (var other in _online.Values)
            {
                if (other==s || other.PartyId!=s.PartyId || other.GamePort!=s.GamePort ||
                    other.Phase!="Dungeon" || other.DungeonId!=s.DungeonId ||
                    !CurrentPlayer(other) || !WatcherDungeons.InRoom(other)) continue;
                members.Add(other);
            }
        }
        // N2087 is a count followed by (UID, absolute balance). It does not
        // award points to the other party members or pool their balances.
        var entries=members.Select(m=>m.Selected)
            .Where(c=>c is {Id:>0 and <=ushort.MaxValue})
            .Select(c=>(Id:(ushort)c!.Id,Value:CharStore.WatcherGauge(c)))
            .Where(p=>p.Value>=0).DistinctBy(p=>p.Id).Take(4).ToArray();
        if (entries.Length==0) return;
        var data=new List<byte>();
        Wire.PutU16(data,(ushort)entries.Length);
        foreach (var entry in entries)
        {
            Wire.PutU16(data,entry.Id);
            Wire.PutU32(data,(uint)entry.Value);
        }
        var packet=data.ToArray();
        await SendAsync(stream,s,0,2087,packet,"watcher-gauge2087");
        foreach (var viewer in members.Skip(1))
            if (s.PartyId>0 && viewer.PartyId==s.PartyId && viewer.Phase=="Dungeon" &&
                viewer.DungeonId==s.DungeonId && CurrentPlayer(viewer) && WatcherDungeons.InRoom(viewer))
                await SendToSessionAsync(viewer,0,2087,packet,"watcher-party-gauge2087");
    }

    private async Task UseWatcherBoxAsync(Stream stream,GameSession s,ushort slot,long item,byte[] body)
    {
        string reason="请在城镇使用。";
        CharRow? result=null;
        if (s.Phase=="Town" && CurrentPlayer(s))
        {
            reason="请在对应活动开启时使用。";
            if (SupplyAvailable(s,item)) result=_store.OpenWatcherBox(s.Selected!,slot,item,out reason);
        }
        if (result==null)
        {
            await SendAsync(stream,s,1,44,Packets.Fail(20),"watcher-box-keep44");
            if (CurrentPlayer(s))
            {
                await PublishWatcherBalanceAsync(stream,s,"watcher-box-rejected2086");
                await ActivityFeedbackAsync(stream,s,"凝视之光 · "+reason+"礼盒已保留。");
            }
            return;
        }
        ApplyTicketRow(s,result);
        await SendGrowthUseAckAsync(stream,s,slot,item,body);
        await SendGrowthSupplyAsync(stream,s,slot,item);
        await PublishWatcherBalanceAsync(stream,s,"watcher-box2086");
        await ActivityFeedbackAsync(stream,s,$"凝视之光 +{GuidanceItems.Charge(item)}，当前 {CharStore.WatcherGauge(result)} / {CharStore.WatcherCap}。可在终末的引导选图时查看。");
    }

    private async Task WatcherDeniedAsync(Stream stream,GameSession s,uint dungeon,int difficulty)
    {
        if (!CurrentPlayer(s) || s.Selected is not {} row) return;
        int value=CharStore.WatcherGauge(row);
        string title=dungeon==CharStore.EndDungeon ? "终末的引导" : "裂缝注视者";
        string reason=s.SpecialRunKind!=0 ? "请先退出当前特殊副本。" :
            difficulty!=0 ? "请重新选择普通难度。" :
            row.Level<100 ? "需要达到 100 级。" :
            !CharStore.GetCompletedQuests(row).Contains(12483u) ? "请先完成裂缝注视者的开启任务。" :
            !GmPanelRates.FreeFatigue && CharStore.GetFatigue(row)<1 ? "疲劳值不足。" :
            value<0 ? "凝视之光余额异常。" :
            dungeon==CharStore.EndDungeon && value<CharStore.EndCost ?
                $"凝视之光还差 {CharStore.EndCost-value} 点，当前有 {value} 点。" :
            "请检查入场券、时间引导石和道具锁，再重新选图。";
        await PublishWatcherBalanceAsync(stream,s,"watcher-denied2086");
        await ActivityFeedbackAsync(stream,s,title+" · "+reason+"本次未扣入场材料。");
    }
}
