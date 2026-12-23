#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Threading;
using System.Threading.Tasks;

namespace FreshRoot;

public sealed partial class OzmaRun
{
    // ozma.etc, ordinary phase 1: 100000598 clear -> timer 3 (30s).
    // The 90s map respawn and timer 4 (35s) are NOT the buff duration.
    private long _khazanNaturalUntil;
    internal void NoteKhazanSupportClear(uint dungeon, DateTimeOffset now)
    {
        if (dungeon==100000598 && Admission?.Paid==EntryCostItem && Phase==1 &&
            Cleared.Contains(dungeon) && !InBreak && !Failed && !Finished)
            Interlocked.Exchange(ref _khazanNaturalUntil,now.AddSeconds(30).UtcTicks);
    }

    internal bool NaturalKhazanRelease(DateTimeOffset now) =>
        now.UtcTicks<Interlocked.Read(ref _khazanNaturalUntil);
}

public sealed partial class GameServer
{
    // Original 100CN normal-mode layout. Guide/squad do not have the same
    // 207/208/209 chain, even though the PVF also lists some shared IDs.
    private const uint KhazanDungeon=100000601, KhazanRoom=100002157, KhazanMonster=109012541;
    private const ushort KhazanActor=402;
    private const uint KhazanDeathless=207;

    private sealed class KhazanView(OzmaRun run,long entry,int character)
    {
        internal readonly OzmaRun Run=run;
        internal readonly long Entry=entry;
        internal readonly int Character=character;
        internal long? AppliedRevision;
        internal bool RestoreAfterSupport;
    }
    private readonly ConditionalWeakTable<GameSession,KhazanView> _khazanViews=new();

    private async Task SendKhazanTimersAsync(GameSession viewer,OzmaRun run,DateTimeOffset now)
    {
        if (viewer.SpecialRunKind!=8 || viewer.Ozma!=run || !CurrentPlayer(viewer) ||
            viewer.Selected is not {} row || viewer.Account is not {} account ||
            row.AccountId!=account || run.Admission?.Members.Contains((row.Id,account))!=true) return;
        foreach (var timer in run.KhazanTimers(now))
            await SendToSessionAsync(viewer,0,583,AntonPackets.Timer(timer,now.ToUnixTimeSeconds()),"ozma-support-timer583");
    }

    private async Task PublishKhazanSupportAsync(OzmaRun run,DateTimeOffset now)
    {
        foreach (var owner in run.Admission.Members)
        {
            if (!_online.TryGetValue(owner.Id,out var peer) || peer.Account!=owner.Owner ||
                peer.Selected?.Id!=owner.Id || peer.Ozma!=run || peer.Stream==null || !CurrentPlayer(peer)) continue;
            await SendKhazanTimersAsync(peer,run,now);
            if (run.SoloNormal && SoloRaidMember(peer,run.Admission))
                await ActivityFeedbackAsync(peer.Stream,peer,"祭坛支援已就绪。进入卡赞领主房后解除不死 30 秒，祭坛 90 秒后重生。");
            // A member leaving the raid must not prevent the support party
            // from receiving its own clear. The next pulse can retry.
            try { await RefreshKhazanJewelAsync(peer.Stream,peer); }
            catch (Exception ex) when (ex is IOException or ObjectDisposedException)
            { _log.Write($"ozma-support-peer-disconnected character={owner.Id}"); }
        }
    }

    private bool KhazanBattle(GameSession s,OzmaRun run,DateTimeOffset now) =>
        CurrentPlayer(s) && s.Selected is {} viewer && viewer.AccountId==s.Account &&
        s.SpecialRunKind==8 && s.Ozma==run && s.Phase=="Dungeon" &&
        s.DungeonId==KhazanDungeon && s.MapId==KhazanRoom && s.DungeonEnteredAt!=default &&
        s.SpecialRunPartyId!=0 && s.SpecialRunPartyId==s.PartyId && !s.SettlementStarted &&
        !run.Failed && !run.Finished && !run.InBreak && run.Phase==1 && now<run.ExpiresAt &&
        run.Admission is { Paid:OzmaRun.EntryCostItem, Paths:RaidPath.OzmaNormal } pass &&
        pass.Members.Length!=0 && pass.Members.Contains((viewer.Id,s.Account)) && pass.Allows(KhazanDungeon) &&
        run.Unlocked.Contains(KhazanDungeon) && !run.Cleared.Contains(KhazanDungeon) &&
        SpecialDungeons.Find(KhazanDungeon)?.Boss==KhazanRoom &&
        Packets.IsRoomBossActor(KhazanRoom,KhazanActor) &&
        Packets.TryGetRoomMonster(KhazanRoom,KhazanActor,out uint id,out _,out _) && id==KhazanMonster;

    private Ring? KhazanLeaderRing(GameSession viewer, RaidAdmission pass)
    {
        var owner=pass.Members[0];
        if (!_online.TryGetValue(owner.Id,out var leader) || leader.GamePort!=viewer.GamePort ||
            leader.Account!=owner.Owner || leader.Selected?.Id!=owner.Id || leader.Ozma!=viewer.Ozma ||
            leader.SpecialRunKind!=8 || ActiveAdmission(leader)!=pass ||
            leader.Anton is {} raid && raid.CharacterId!=owner.Id ||
            CurrentElfRing(leader) is not {Set:39,Effect.Buff:1385} ring ||
            ring.Effect.Kind!="raid_clear" || !ring.Effect.Raids.Contains(7)) return null;
        return ring;
    }

    // Same one-entry body as AntonPackets.Symbols (N570). Never copy the
    // sender's C663 dictionary, synthesize HP 208, death 209, or change 215.
    private static byte[] KhazanSymbol(bool deathless)
    {
        var packet=new List<byte>(9){1};
        Wire.PutU32(packet,KhazanDeathless);
        Wire.PutU32(packet,deathless ? 1u : 0u);
        return packet.ToArray();
    }

    private async Task KhazanLoadedAsync(Stream stream,GameSession s)
    {
        _khazanViews.Remove(s);
        if (s.Ozma is not {} run || s.Selected is not {} viewer || !KhazanBattle(s,run,DateTimeOffset.UtcNow) ||
            s.KilledByMap.TryGetValue(KhazanRoom,out var killed) && killed.Contains(KhazanActor)) return;
        var now=DateTimeOffset.UtcNow;
        bool solo=run.SoloNormal && SoloScriptRoom(s,run.Admission);
        if (solo) run.BindSoloKhazan(s.DungeonEnteredAt,now);
        var view=new KhazanView(run,s.DungeonEnteredAt.UtcTicks,viewer.Id);
        _khazanViews.Add(s,view);
        _=Clock03(s,viewer.Id);
        await RefreshKhazanJewelAsync(stream,s);
        if (!solo) return;
        await SendKhazanTimersAsync(s,run,now);
        if (run.SoloKhazanWindow(s.DungeonEnteredAt,now)) {
            // 59 是赤红乐园祭坛，不是卡赞血条。proc.act 717~770 监听 59=1，显示解锁动作。
            await SendAsync(stream,s,0,570,RaidSymbols((59,1)),"ozma-khazan-altar59");
            await ActivityFeedbackAsync(stream,s,"赤红乐园祭坛支援已生效，卡赞的不死状态解除 30 秒。");
        }
        else if (!view.AppliedRevision.HasValue)
            await ActivityFeedbackAsync(stream,s,"卡赞处于不死状态。请撤退并通关赤红乐园祭坛，再回到卡赞房间。");
    }

    // The projection is local to the loaded room. Closing #4181, changing the
    // saved setup, or losing the real leader removes the projection. If the
    // support map is still active, do not turn immunity back on too early.
    private async Task RefreshKhazanJewelAsync(Stream stream,GameSession s)
    {
        if (!_khazanViews.TryGetValue(s,out var view)) return;
        var now=DateTimeOffset.UtcNow;
        if (s.Selected?.Id!=view.Character || s.DungeonEnteredAt.UtcTicks!=view.Entry ||
            !KhazanBattle(s,view.Run,now) ||
            s.KilledByMap.TryGetValue(KhazanRoom,out var dead) && dead.Contains(KhazanActor))
        {
            _khazanViews.Remove(s);
            return;
        }
        var ring=KhazanLeaderRing(s,view.Run.Admission);
        if (ring!=null)
        {
            if (view.AppliedRevision==ring.Revision) return;
            await SendAsync(stream,s,0,570,KhazanSymbol(false),"ozma-khazan-jewel-release207");
            view.AppliedRevision=ring.Revision;
            view.RestoreAfterSupport=false;
            return;
        }
        if (!view.AppliedRevision.HasValue && !view.RestoreAfterSupport)
        {
            if (!view.Run.NaturalKhazanRelease(now)) return;
            await SendAsync(stream,s,0,570,KhazanSymbol(false),"ozma-khazan-support-release207");
            view.RestoreAfterSupport=true;
            return;
        }
        view.AppliedRevision=null;
        view.RestoreAfterSupport=true;
        if (view.Run.NaturalKhazanRelease(now)) return;
        await SendAsync(stream,s,0,570,KhazanSymbol(true),"ozma-khazan-jewel-restore207");
        view.RestoreAfterSupport=false;
        if (view.Run.SoloNormal) {
            await SendAsync(stream,s,0,570,RaidSymbols((59,0)),"ozma-khazan-altar-reset59");
            await ActivityFeedbackAsync(stream,s,"卡赞的不死状态已恢复。祭坛自上次通关起 90 秒后可再次挑战。");
        }
    }

    // C39, after the existing room/actor checks and kill book. No new clear,
    // damage, coin, skill, or loot path. A successful send alone cannot count.
    private void KhazanJewelDefeat(GameSession s,uint actor)
    {
        if (actor!=KhazanActor || !_khazanViews.TryGetValue(s,out var view) ||
            view.AppliedRevision is not long revision || s.Selected?.Id!=view.Character ||
            s.DungeonEnteredAt.UtcTicks!=view.Entry || !KhazanBattle(s,view.Run,DateTimeOffset.UtcNow) ||
            !s.KilledByMap.TryGetValue(KhazanRoom,out var killed) || !killed.Contains(actor) ||
            view.Run.Admission is not {} pass || KhazanLeaderRing(s,pass) is not {} ring ||
            ring.Revision!=revision) return;
        // The real leader can be in a different party. Bind the receipt to the
        // actual paying raid, not the character that reported the boss defeat.
        var owner=pass.Members[0];
        _appliedRaidJewels.GetValue(pass,_=>new AppliedRaidJewel(owner.Id,owner.Owner,ring.Set,revision));
        _khazanViews.Remove(s);
    }
}
