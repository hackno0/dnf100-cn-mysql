#nullable enable
using System;
using System.Linq;
using System.Threading.Tasks;

namespace FreshRoot;

public sealed partial class GameServer
{
    private bool OzmaMember(GameSession s,OzmaRun run) =>
        s.SpecialRunKind==8 && s.Ozma==run && s.SpecialRunPartyId==s.PartyId && s.PartyId!=0 &&
        CurrentPlayer(s) && s.Selected is {} row && row.AccountId==s.Account &&
        run.Admission.Members.Contains((row.Id,row.AccountId));

    private async Task PublishSanityAsync(OzmaRun run,GameSession? only=null)
    {
        // 多队同时上报时按发送顺序取最新整表，避免旧快照盖掉已恢复的数值。
        await run.SanityDelivery.WaitAsync();
        try
        {
            var packet=run.SanityPacket();
            foreach (var member in run.Admission.Members)
                if (_online.TryGetValue(member.Id,out var peer) && (only==null || peer==only) &&
                    peer.Account==member.Owner && OzmaMember(peer,run))
                    await SendToSessionAsync(peer,0,2066,packet,"ozma-sanity2066");
        }
        finally { run.SanityDelivery.Release(); }
    }

    private async Task UpdateOzmaSanityAsync(GameSession s,byte[] body)
    {
        if (body.Length!=1 || s.Ozma is not {Finished:false,Failed:false,InBreak:false} run ||
            !OzmaMember(s,run) || s.Phase!="Dungeon" || s.SettlementStarted || s.PlayerDead ||
            run.Admission.Paid==0 || !run.Admission.Allows(s.DungeonId) || !OzmaRun.IsOzmaDungeon(s.DungeonId) ||
            run.Remaining(DateTimeOffset.UtcNow)==0) return;
        if (run.ReportSanity(s.Selected!.Id,s.DungeonEnteredAt,body[0]))
            await PublishSanityAsync(run);
    }

    private async Task LoadOzmaSanityAsync(GameSession s)
    {
        if (s.Ozma is not {Finished:false,Failed:false} run || !OzmaMember(s,run) ||
            s.Phase!="Dungeon" || s.SettlementStarted || run.Admission.Paid==0 ||
            !run.Admission.Allows(s.DungeonId) || !OzmaRun.IsOzmaDungeon(s.DungeonId)) return;
        // 首帧 proc.act 只执行一次。N30 允许动作开始前先交付本房状态。
        if (run.SoloThrone && SoloRaidMember(s,run.Admission) && s.MapId!=0)
            await LoadSoloOzmaAsync(s,DateTimeOffset.UtcNow);
        run.LoadSanity(s.Selected!.Id,s.DungeonEnteredAt,DateTimeOffset.UtcNow);
        await PublishSanityAsync(run,s);
    }

    private async Task CampSanityAsync(GameSession s,bool arriving=false)
    {
        if (!arriving && s.Phase=="Dungeon" && s.Ozma is {SoloThrone:true} battle)
            await TickSoloOzmaAsync(s,battle,DateTimeOffset.UtcNow);
        if (s.Ozma is not {Finished:false,Failed:false} run || !OzmaMember(s,run) ||
            s.Phase!="Town" || s.DungeonId!=0 || run.Admission.Paid==0) return;
        var now=DateTimeOffset.UtcNow;
        run.Tick(now);
        if (run.Failed) return;
        if (run.SoloNormal && (arriving || run.RetryReady(now) || run.SoloAltarReopened(now)))
            await UpdateSoloOzmaAsync(s,run,arriving);
        var ring=RaidBenefit(s,camp:true);
        bool boost=ring is {Set:44,Buff:1391};
        if (arriving) run.ArriveCamp(s.Selected!.Id,boost,now);
        bool changed=run.RecoverInCamp(s.Selected!.Id,now,boost,out bool used);
        if (used && ring!=null)
            _appliedRaidJewels.GetValue(run.Admission,_=>new(ring.Leader,ring.Account,ring.Set,ring.Revision));
        if (arriving || changed) await PublishSanityAsync(run);
    }

    private async Task OzmaRecoveryClearAsync(GameSession s,OzmaRun run,DateTimeOffset now)
    {
        // 普通团用实际通关地图。引导、小队按原表 ON KILL BOSS 确认，不按退场猜测。
        bool killed(uint type) => s.KilledByMap.Any(entry=>entry.Value.Any(actor=>
            actor<=ushort.MaxValue && Packets.TryGetRoomMonster(entry.Key,(ushort)actor,out var code,out _,out _) &&
            code==type));
        bool expand=run.Admission.Paid==OzmaRun.EntryCostItem ? s.DungeonId==100000593 : killed(109012551);
        bool heal=run.Admission.Paid==OzmaRun.EntryCostItem ? s.DungeonId==100000609 : killed(109012570);
        run.SanitySupport(expand,heal,now);
        if (expand || heal || run.Phase==2) await PublishSanityAsync(run);
    }
}
