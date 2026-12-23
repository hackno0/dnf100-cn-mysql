using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;

namespace FreshRoot;

public sealed partial class GameServer
{
    // These activities use a single settlement edge, after its reward and
    // character progress have been accepted. No credit for a map change or exit.
    private async Task RecordEventClearAsync(Stream stream,GameSession s,byte[] result,bool recommendedBooked=false)
    {
        if (!CurrentPlayer(s) || !s.SettlementPublished || s.ForestRun!=null ||
            s.DungeonEnteredAt==default) return;
        if(s.Selected is {} finisher && FestivalRaidCleared(s,finisher))
            await SyncFestivalRaidReceiptsAsync(s);
        var recommended=await SaveRecommendedClear03Async(s,recommendedBooked);
        if(!recommendedBooked)await RecordPassClearAsync(stream,s,result.Length>10 ? result[10] : (byte)0);
        await RecordTreeFactAsync(s,login:false,properBooked:recommendedBooked);
        if(!recommendedBooked)await UpdateJourneyAsync(s,JourneyFact.Clear);
        await RecordWeeklyActionAsync(s,WeekEvent.Clear,recommendedBooked);
        Task activity=Task.CompletedTask;
        RecordActivity03Clear(stream,s,recommended,ref activity);
        await activity;
    }

    private async Task EventFatigueAsync(Stream stream,GameSession s,CharRow before,DateTimeOffset now)
    {
        if (!CurrentPlayer(s) || before==null || s.Selected.Id!=before.Id || before.AccountId!=s.Account) return;
        int used=CharStore.GetFatigueAt(before,now)-CharStore.GetFatigueAt(s.Selected,now);
        if (used<=0) return;
        await BattlePassFactAsync(stream,s,3,used);
        await UpdateJourneyAsync(s,JourneyFact.Fatigue,used);
        Task activity=Task.CompletedTask;
        RecordActivity03Fatigue(stream,s,used,now,ref activity);
        await activity;
    }

    // 本版 battlepass-catalog.json 的 Type 是计数类型，Param 还要分别匹配。仅在已保存的结算处调用。
    private async Task RecordPassClearAsync(Stream stream,GameSession s,byte rankPoint)
    {
        if (!CurrentPlayer(s) || !s.SettlementPublished || s.ForestRun!=null || !BattlePassOpen()) return;
        var pass=_store.GetBattlePass(s.Account);
        if (ApplyPassClear(pass,s,rankPoint,ActivityRecommended(s,s.Selected,clear:true)) &&
            SaveBattlePass(s,pass) && s.Phase=="Town")
            await SendBattlePassProjectionAsync(stream,s,pass);
    }

    internal static bool ApplyPassClear(CharStore.BattlePassState pass,GameSession s,byte rankPoint,bool proper)
    {
        if (s.Selected is not {} row || row.AccountId!=pass.AccountId || s.DungeonEnteredAt==default ||
            pass.LastClearCharacter==row.Id && pass.LastClearEntry==s.DungeonEnteredAt.UtcTicks)return false;
        bool changed=BattlePassRefresh(pass);
        var reserved=pass.ReservedRaid?.GetValueOrDefault(s.Selected.Id);
        void Count(int kind,int param=-1)
        {
            if (reserved!=null && reserved.Entered==s.DungeonEnteredAt.UtcTicks &&
                reserved.Type==kind && reserved.Param==param) return;
            changed|=BattlePassApplyFact(pass,kind,1,param);
        }
        if (proper)
        {
            Count(0);
            // MOD-0004. Only the active personal pass objective changes. No guild currency.
            if (pass.Daily.Any(r=>r.Id==14 && !r.Claimed && !r.Ready))
                changed|=BattlePassApplyFact(pass,9,10);
        }
        if (s.PaidRevivalEntry!=s.DungeonEnteredAt) Count(5);
        // C46 与 N34 共用评分点数。ranksysteminfo.etc [rank grade] 前三档 99/90/80。
        // 只在服务端已确认通关时接受百分制范围内的 S、SS、SSS。
        if (rankPoint is >=80 and <=100) Count(6);
        // chn_battle_pass_misson_8_93: 通关『风暴航路』. WDM 182 lists
        // 144 routes, each with the same quest unlock and one terminal clear.
        if (s.SpecialRunKind==0 && StormLane.Is(s.DungeonId)) Count(8,93);
        if (s.DungeonId is >=100000176 and <=100000181) Count(52);
        if (s.DungeonId==400000096) Count(51,400000096);
        if (s.SpecialRunKind==5 && EvildomRun.Final(s.DungeonId) && s.Evildom?.Completed==true)
            Count(56);
        if (s.SpecialRunKind==7 && ExileRun.Final(s.DungeonId) && s.Exile is {Phase:ExileRun.PhaseCompleted} run &&
            run.IsCleared(s.DungeonId)) Count(63);
        if (s.SpecialRewardEntry==s.DungeonEnteredAt)
        {
            if (s.SpecialRunKind==6) Count(57,96);
            if (s.SpecialRunKind==11 && BlackCrowRun.IsChargedDungeon(s.DungeonId)) Count(57,109);
        }
        if (s.DungeonId is 100000151 or 100002511 or 100002512) Count(8,95);
        // Type 59 is saved by CommitMiangFinish. C46 can arrive after a
        // GM toggle or weekly rollover and must not create a second credit.
        // neodimensionofcrack.etc [mission info][dungeon type] 列出六个地下城。
        // 数字也出现在希洛克的 MAP 表，必须比较 DungeonId，不能按房间号计数。
        if (s.SpecialRunKind==0 && s.Neo is {Settled:true} runNeo &&
            NeoDimensionCN.Dungeon(s.DungeonId) && runNeo.Won(s)) Count(69);
        var raid=EpicQuests.RaidResult.From(s);
        if (raid.Raid==6) Count(66,0);
        // 第 79、80 项原文为通关任意模式，不能只按剧情的普通模式计入。
        if (FestivalOzmaCleared(s)) Count(67,0);
        pass.LastClearCharacter=s.Selected.Id;
        pass.LastClearEntry=s.DungeonEnteredAt.UtcTicks;
        return changed;
    }

    // 死亡去重完成后才计数。第 4 列为 WireType（3 是领主），第 5 列是特殊被动标志。
    private async Task RecordEventDefeatAsync(Stream stream,GameSession s,uint actor)
    {
        if (!CurrentPlayer(s) || s.ForestRun!=null || s.DungeonEnteredAt==default ||
            Packets.IsExtendedFriend(s.MapId,actor)) return;
        var monster=RoomMonstersFor(s).FirstOrDefault(m=>m.Item1==actor);
        if (monster.Item1==0 || monster.Item2 is 0 or 56718 || monster.Item4==5 || monster.Item5==1) return;
        await UpdateJourneyAsync(s,JourneyFact.Kill);
        if (!BattlePassOpen()) return;
        var pass=_store.GetBattlePass(s.Account);
        BattlePassRefresh(pass);
        bool changed=BattlePassApplyFact(pass,1,1);
        if (monster.Item4==3) changed|=BattlePassApplyFact(pass,2,1);
        if (changed && SaveBattlePass(s,pass) && s.Phase=="Town")
            await SendBattlePassProjectionAsync(stream,s,pass);
    }
}
