using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;

namespace FreshRoot;

// 讨伐由 C1851 或队长 C16 建立同一场次。续进保留扣费、计时、分支和战斗记录。
// 每日 522 至 525 独立计算。营救触发器移除不能作为珍娜的召唤指令。
public sealed partial class GameServer
{
    // Noti 2002 (0x7D2, DNF_unpacked.exe 0x00874C30, 39 字节): 黑鸦之境运行态同步.
    //   [0] U8 state (0=Idle, 1=Countdown, 2=Active, 5=Ended), [1] U8 subState,
    //   [2..5] U32 reserved, [6..9] U32 remainSeconds, [10..21] 3*U32,
    //   [22..25] U32 totalCoins (mgr+0x60), [26..29] U32 usedCoins (mgr+0x64),
    //   [30..33] U32 result, [34] U8 flag50, [35..38] U32 field54.
    internal static byte[] BuildBlackCrowState2002(byte state, byte subState = 0, uint remainSeconds = 0, uint totalCoins = 0, uint usedCoins = 0, uint rewardStage = 0)
    {
        var b = new byte[39];
        b[0] = state;
        b[1] = subState;
        BitConverter.GetBytes(remainSeconds).CopyTo(b, 6);
        BitConverter.GetBytes(rewardStage).CopyTo(b, 18);
        BitConverter.GetBytes(totalCoins).CopyTo(b, 22);
        BitConverter.GetBytes(usedCoins).CopyTo(b, 26);
        return b;
    }
    internal static byte[] BuildBlackCrowState2002(BlackCrowRun run, byte state = 2)
        => BuildBlackCrowState2002(state, 0, run.RemainingSeconds(DateTimeOffset.UtcNow), run.CoinLimit, run.CoinsUsed, run.RewardStage);

    // C2S op1851 (0x73B, 0 字节, DNF_unpacked.exe 0x0087A1C0 -> 0x0087A355): 歌兰蒂斯“开始黑鸦之境”.
    // 校验人数/等级/疲劳/次数 -> 扣费建 BlackCrowRun -> 回 ACK 1851 [1] + Noti 2002 (Active) -> 全队进图.
    private async Task StartBlackCrowAsync(Stream stream, GameSession s, string remote, byte[] body)
    {
        await _partyGate.WaitAsync();
        try
        {
            if (body.Length != 0 || !CurrentPlayer(s) || s.Phase!="Town" || s.SettlementStarted ||
                s.Selected == null || s.Account == null || SpecialPartyKind(s) != 11)
            {
                await SendAsync(stream, s, 1, 1851, Packets.Fail(20), "blackcrow-start-invalid1851");
                _log.Write($"DIAG blackcrow-start-invalid id={s.Selected?.Id} len={body.Length} kind={SpecialPartyKind(s)} town={s.Town}/{s.Area}");
                return;
            }
            if (s.BlackCrow != null && s.SpecialRunKind == 11)
            {
                var liveParty=SpecialMembers(s);
                var active=s.BlackCrow;
                if(!active.InTime(DateTimeOffset.UtcNow) || liveParty.Length!=s.SpecialRunMembers || liveParty.Length==0 || liveParty[0]!=s ||
                   liveParty.Any(p=>p.Phase!="Town" || p.SpecialRunKind!=11 || !ReferenceEquals(p.BlackCrow,active) ||
                       !CurrentPlayer(p) || !CharStore.CrowPaid(p.Selected,active,open:true)))
                {
                    await SendAsync(stream,s,1,1851,Packets.Fail(20),"blackcrow-resume-denied1851");
                    return;
                }
                await SendAsync(stream,s,1,1851,new byte[]{1},"blackcrow-start-replay1851");
                var select=new byte[25];
                BitConverter.GetBytes(active.EntryDungeon).CopyTo(select,0);
                select[4]=active.Difficulty;
                foreach(var p in liveParty)
                {
                    await SendAsync(p.Stream,p,0,2002,BuildBlackCrowState2002(active),"blackcrow-state2002-resume");
                    await SendAsync(p.Stream,p,0,27,new byte[47],"blackcrow-resume-selector27");
                    await SpecialDispatchAsync(p,remote,16,select);
                }
                return;
            }
            // C1851 without a lobby party is a request for solo mode. Neither
            // the roster nor the session mode should change on a denied request.
            bool solo = s.PartyId == 0;
            uint entry = solo ? BlackCrowRun.Solo : s.SpecialPartyMode switch
            {
                0 => BlackCrowRun.Weekly,
                2 => BlackCrowRun.Guide,
                5 => BlackCrowRun.Squad,
                6 => BlackCrowRun.Solo,
                _ => 0u
            };
            GameSession[] party = solo ? [s] : SpecialMembers(s);
            if (entry == 0 || SpecialDungeons.Find(entry) == null || party.Length == 0)
            {
                await SendAsync(stream, s, 1, 1851, Packets.Fail(20), "blackcrow-start-mode1851");
                _log.Write($"DIAG blackcrow-start-badmode id={s.Selected.Id} mode={s.SpecialPartyMode} entry={entry} members={party.Length}");
                return;
            }
            if (!await TryStartBlackCrowEntryAsync(stream, s, entry, party, bindSolo: solo))
            {
                await SendAsync(stream, s, 1, 1851, Packets.Fail(22), "blackcrow-start-denied1851");
                return;
            }
            await SpecialConnectionStepAsync(s,()=>SendAsync(stream, s, 1, 1851, new byte[] { 1 }, "blackcrow-start-accepted1851"));
            // 3 秒倒计时 (Noti 2002 state=1 Countdown, remainSeconds=3), 倒计时结束再切 Active 并进图.
            var countdown2002 = BuildBlackCrowState2002(1, 0, 3, s.BlackCrow?.CoinLimit ?? 12u, s.BlackCrow?.CoinsUsed ?? 0u);
            foreach (var p in party)
            {
                await SpecialConnectionStepAsync(p,async()=>{
                    await SendAsync(p.Stream, p, 0, 2002, countdown2002, "blackcrow-state2002-countdown");
                    await SendToSessionAsync(p, 0, 9, NativePartyInfo(p, refresh: true), "blackcrow-start-party9");
                });
            }
            var starting=s.BlackCrow;uint paidParty=s.SpecialRunPartyId;
            _partyGate.Release();
            bool reacquired = false;
            try
            {
                await Task.Delay(3000);
                await _partyGate.WaitAsync();
                reacquired = true;
                await RefreshSpecialConnectionsAsync(paidParty);
                var host=party.FirstOrDefault(member=>CurrentPlayer(member)&&member.PartyId==paidParty);
                var liveParty=host==null?Array.Empty<GameSession>():SpecialMembers(host);
                if(starting==null || !starting.InTime(DateTimeOffset.UtcNow) ||
                   liveParty.Length==0 || liveParty.Length!=host!.SpecialRunMembers || liveParty.Any(member=>!party.Contains(member)) ||
                   liveParty.Any(p=>p.Phase!="Town" || p.SpecialRunKind!=11 || !ReferenceEquals(p.BlackCrow,starting) ||
                       !CurrentPlayer(p) || !CharStore.CrowPaid(p.Selected,starting,open:true)))return;
                var active2002 = BuildBlackCrowState2002(s.BlackCrow!, 2);
                var select = new byte[25];
                BitConverter.GetBytes(entry).CopyTo(select, 0);
                select[4] = starting.Difficulty;
                foreach (var p in liveParty)
                {
                    await SpecialConnectionStepAsync(p,async()=>{
                        await SendAsync(p.Stream, p, 0, 2002, active2002, "blackcrow-state2002-active");
                        await SendAsync(p.Stream, p, 0, 27, new byte[47], "blackcrow-start-selector27");
                        await SpecialDispatchAsync(p, remote, 16, select);
                    });
                }
                _log.Write($"DIAG blackcrow-start-entered party={s.PartyId} mode={s.SpecialPartyMode} entry={entry} members={liveParty.Length}");
            }
            finally
            {
                if (!reacquired) await _partyGate.WaitAsync();
            }
        }
        finally
        {
            try{if(s.SpecialRunKind!=0)await RefreshSpecialConnectionsAsync(s.SpecialRunPartyId);}finally{_partyGate.Release();}
        }
    }

    // Weekly C16 can arrive without a lobby party. Serialize that one-person
    // entry with C1851 and invitations before binding the paid roster.
    private async Task<bool> TryStartDirectCrowAsync(Stream stream,GameSession s,uint id,byte difficulty)
    {
        if (!BlackCrowRun.IsWeeklyDungeon(id))
            return await TryStartBlackCrowEntryAsync(stream,s,id,[s],difficulty);
        if (_specialDispatch.Value==s) return false; // internal C16 already has its run
        await _partyGate.WaitAsync();
        try
        {
            if (s.SpecialRunKind!=0 || s.SpecialRunPartyId!=0 || !CurrentPlayer(s) ||
                s.DungeonId!=id || s.Phase!="Town") return false;
            if (s.PartyId!=0)
            {
                var live=SpecialMembers(s);
                if (live.Length!=1 || live[0]!=s) return false;
            }
            return await TryStartBlackCrowEntryAsync(stream,s,id,[s],difficulty);
        }
        finally { _partyGate.Release(); }
    }

    // 在队长 op16 (RouteSpecialPartyAsync 拦截里) 或单人 op16 (case 16 里)
    // 调用一次: 校验人数/Lv100, 扣费建 run, 全员挂上 SpecialRun* (kind 11).
    // 已有 run 时返回 true (不再重复扣费). 返回 false 表示拒绝入场.
    private async Task<bool> TryStartBlackCrowEntryAsync(Stream stream, GameSession s, uint dungeonId, GameSession[] party,
        byte difficulty=0, bool bindSolo=false)
    {
        if (s.SpecialRunKind == 11 && s.BlackCrow != null)
            return s.BlackCrow.CanEnter(dungeonId) && s.BlackCrow.InTime(DateTimeOffset.UtcNow) &&
                CharStore.CrowPaid(s.Selected,s.BlackCrow,open:true);
        // The four daily selections belong to Chester WDM 162. The C16
        // handler has checked the linked quests and difficulty. Only paid
        // weekly operations require the dedicated lobby and channel.
        bool chester = BlackCrowRun.IsDailyDungeon(dungeonId) &&
            SpecialPartyKind(s) == 0 && StoryEntry.At(s.Town,s.Area)?.Id == 162;
        if (s.SpecialRunKind != 0 || (!chester && SpecialPartyKind(s) != 11))
            return false;
        bool leader = party.Length > 0 && party[0] == s;
        bool waiting = party.Length > 0 && party.All(p => p.Phase == "Town" &&
            (chester ? StoryEntry.At(p.Town,p.Area)?.Id == 162 : p.Town == 85 && p.Area is 0 or 1 or 2) &&
            CurrentPlayer(p) && p.SpecialRunKind==0 && p.SpecialRunPartyId == 0 && p.GamePort == s.GamePort);
        bool sizeOk = BlackCrowRun.IsSoloDungeon(dungeonId) ? party.Length == 1
            : party.Length is >= 1 and <= 4;
        if (BlackCrowRun.IsWeeklyDungeon(dungeonId) && s.PartyId!=0 && s.SpecialPartyMode!=0) return false;
        if (!leader || !waiting || !sizeOk || party.Any(p => p.Selected == null || p.Selected.Level < 100))
        {
            _log.Write($"DIAG blackcrow-entry-invalid id={s.Selected?.Id} dungeon={dungeonId} leader={leader} waiting={waiting} sizeOk={sizeOk} members={party.Length}");
            return false;
        }
        if (dungeonId is BlackCrowRun.Weekly or BlackCrowRun.Solo && VisibleTogether(4181))
        {
            // C1851 and multiplayer C16 create the run before individual C16
            // handlers refresh the workshop. Refresh the roster before charging.
            uint partyId=s.PartyId;
            var roster=party.Select(p=>p.Selected).ToArray();
            foreach(var member in party) await LoadElfRingAsync(member);
            if (s.PartyId!=partyId || (partyId!=0 && !SpecialMembers(s).SequenceEqual(party)) ||
                !party.Select(p=>p.Selected).SequenceEqual(roster) ||
                party.Any(p=>!CurrentPlayer(p) || p.Phase!="Town" || p.Town!=85 || p.Area is not (0 or 1 or 2) ||
                    p.SpecialRunKind!=0 || p.SpecialRunPartyId!=0 || p.PartyId!=partyId)) return false;
        }
        var now = DateTimeOffset.UtcNow;
        var eventBefore=party.Select(p => p.Selected).ToArray();
        var rows = _store.StartBlackCrowParty(eventBefore, dungeonId, now,difficulty);
        if (rows == null)
        {
            _log.Write($"DIAG blackcrow-entry-no-entry party={s.PartyId} dungeon={dungeonId} members={party.Length}");
            return false;
        }
        // C72 retreat, C1851 resume and C42 abandon all use a real party ID.
        bool bindWeekly=BlackCrowRun.IsWeeklyDungeon(dungeonId) && s.PartyId==0;
        if (bindWeekly || bindSolo)
        {
            s.SpecialPartyMode=bindSolo ? (ushort)6 : (ushort)0;
            s.PartyId=_parties.Join(0,s.Account,(uint)s.Selected.Id).PartyId;
            _parties.SetCapacity(s.PartyId,1);
        }
        var run = new BlackCrowRun(dungeonId, BlackCrowRun.IsWeeklyDungeon(dungeonId) ? (ushort)0 : s.SpecialPartyMode, now,difficulty);
        for (int i = 0; i < party.Length; i++)
        {
            party[i].BlackCrow = run;
            party[i].BlackCrowRewards = Array.Empty<(uint, uint)>();
            ApplyTicketRow(party[i], rows[i]);
            party[i].SpecialRunPartyId = s.PartyId;
            party[i].SpecialRunKind = 11;
            party[i].SpecialRunInitialMembers = party[i].SpecialRunMembers = party.Length;
        }
        BindCrowJewel(party[0],run);
        if (bindWeekly) await SendAsync(stream,s,0,9,NativePartyInfo(s),"blackcrow-weekly-direct9");
        _log.Write($"DIAG blackcrow-entry-accepted party={s.PartyId} dungeon={dungeonId} members={party.Length} fatigue={(BlackCrowRun.IsChargedDungeon(dungeonId) ? BlackCrowRun.FatigueCost : 1)}");
        for(int i=0;i<party.Length;i++){int member=i;await SpecialConnectionStepAsync(party[i],()=>EventFatigueAsync(party[member].Stream,party[member],eventBefore[member],now));}
        foreach (var p in party) await SpecialConnectionStepAsync(p,()=>SendDungeonCountsAsync(p.Stream, p));
        return true;
    }

    private bool CanMoveBlackCrow(GameSession s,byte x,byte y) =>
        s.SpecialRunKind==11 && CurrentPlayer(s) && s.Phase=="Dungeon" &&
        !s.SettlementStarted && s.BlackCrow is {} run && run.CanEnter(s.DungeonId) &&
        run.CanMove(s.MapId,x,y) && RoomClearedFor(s) && CharStore.CrowPaid(s.Selected,run,open:true);

    // CN100 etc/compoundblackpurgatory.etc [result item]，135 件堕落的遗影。
    private static readonly long[] FallenLegacyEquips =
    {
        100051047, 100100934, 100250886, 100100938, 100051051, 100150886, 100200859, 100250890, 100100939, 100051052, 100150887, 100200860, 100250891, 100100940, 100051053, 100150888, 100200861, 100250892,
        100060917, 100110889, 100260861, 100110895, 100160813, 100260867, 100060923, 100210837, 100110896, 100160814, 100260868, 100060924, 100210838, 100110897, 100160815, 100260869, 100060925, 100210839,
        100070846, 100270787, 100120824, 100170785, 100220785, 100270795, 100070854, 100120832, 100170786, 100220786, 100270796, 100070855, 100120833, 100170787, 100220787, 100270797, 100070856, 100120834,
        100140658, 100190608, 100240613, 100290641, 100090677, 100140659, 100190609, 100240614, 100290642, 100090678, 100140660, 100190610, 100240615, 100290643, 100090679,
        100080875, 100130841, 100280794, 100230799, 100130851, 100280804, 100080885, 100180797, 100230800, 100130852, 100280805, 100080886, 100180798, 100230801, 100130853, 100280806, 100080887, 100180799,
        100301451, 100313164, 100323050, 100301452, 100313165, 100323051, 100301453, 100313166, 100323052, 100301454, 100313167, 100323053, 100301455, 100313168, 100323054, 100301456, 100313169, 100323055, 100301457, 100313170, 100323056, 100301458, 100313171, 100323057,
        100345576, 100353718, 100390632, 100345577, 100353719, 100390633, 100345578, 100353720, 100390634, 100345579, 100353721, 100390635, 100345580, 100353722, 100390636, 100345581, 100353723, 100390637, 100345582, 100353724, 100390638, 100345583, 100353725, 100390639,
    };

    // 黑鸦之境 Boss 死亡地面掉落 (官网 a20210325version/page1.html + page2.html):
    //   每日 4 图 (522-525): 绝望矿石 2~4 (普通) / 3~5 (冒险) + 小概率恐怖之瞳
    //   周常/引导/小队/单人 (521/526/527/2663): 绝望矿石 10~15 + 概率恐怖之瞳 +
    //     领主概率掉落 Lv100 智慧的引导史诗 / Lv100 神话 / Lv100 可交易堕落的遗影史诗装备 (与奖励阶段无关)
    private async Task<bool> SendBlackCrowBossDropsAsync(Stream stream, GameSession s, ushort actor,bool modEnemy)
    {
        if (s.SpecialRunKind != 11 || s.BlackCrow == null || !s.BlackCrow.CanEnter(s.DungeonId) ||
            s.BlackCrow.BossMap!=s.MapId || !s.BlackCrow.PathCleared(s) || !CharStore.CrowPaid(s.Selected,s.BlackCrow,open:true) ||
            !Packets.IsRoomBossActor(s.MapId, actor))
            return false;
        var rewards = new System.Collections.Generic.List<(long Item, long Count)>();
        if (BlackCrowRun.IsDailyDungeon(s.DungeonId))
        {
            long ore = s.DungeonDifficulty >= 1 ? Random.Shared.Next(3, 6) : Random.Shared.Next(2, 5);
            rewards.Add((10319615L, ore)); // 绝望矿石
            if (Random.Shared.Next(100) < (s.DungeonDifficulty >= 1 ? 5 : 3))
                rewards.Add((10319635L, 1L)); // 恐怖之瞳
        }
        else
        {
            rewards.Add((10319615L, Random.Shared.Next(10, 16))); // 绝望矿石
            if (Random.Shared.Next(100) < 10)
                rewards.Add((10319635L, 1L)); // 恐怖之瞳
            int dropRoll = Random.Shared.Next(1000);
            int epicFactor=SummerFruit.EpicFactor(s.Selected,DateTimeOffset.UtcNow);
            if (dropRoll < 20) // 2% Lv100 智慧的引导神话装备
                rewards.Add((DungeonRewards.RollWisdomEquipment(mythic: true), 1L));
            else if (dropRoll < 20+50*epicFactor) // 基础 5% 可交易堕落的遗影史诗
                rewards.Add((FallenLegacyEquips[Random.Shared.Next(FallenLegacyEquips.Length)], 1L));
            else if (dropRoll < 20+200*epicFactor) // 基础 15% 智慧的引导史诗
                rewards.Add((DungeonRewards.RollWisdomEquipment(mythic: false), 1L));
        }
        var drops = new System.Collections.Generic.List<DungeonGroundDrop>();
        ushort scene = (ushort)(1000 + s.GroundDrops.Count);
        foreach (var item in rewards)
        {
            uint key = (uint)(70000 + scene);
            var drop = new DungeonGroundDrop(key, scene++, item.Item, item.Count, s.MapId);
            s.GroundDrops[key] = drop;
            drops.Add(drop);
        }
        await SendAsync(stream, s, 0, 38, EnemyGround(s,modEnemy,actor, 0, drops), "blackcrow-boss-ground38");
        _log.Write($"DIAG blackcrow-boss-ground char={s.Selected?.Id} dungeon={s.DungeonId} map={s.MapId} actor={actor} rows={drops.Count}");
        return true;
    }

    // The same admission and the same defeated boss are required for C39 and C46.
    private async Task<CharRow> GrantBlackCrowLootAsync(Stream stream,GameSession s)
    {
        var row=SaveRaidFlip(s,true);
        if(row!=null)await SendDungeonCountsAsync(stream,s);
        return row;
    }

    // CN100 C1734 uses the Kiri inventory update layout. C1854 is separate.
    private async Task HandleRemodelAsync(Stream stream,GameSession s,byte[] body)
    {
        var before=s.Selected;
        string reason="请在赫顿玛尔凯丽处选择可改造的装备。";
        if (body.Length!=9 || before==null || !CurrentPlayer(s) || !AtKiri(s,before))
        {
            await SendAsync(stream,s,1,1734,Packets.Fail(19),"remodel-location1734");
            if (before!=null) await ActivityFeedbackAsync(stream,s,reason);
            return;
        }
        byte list=body[0];
        ushort slot=BitConverter.ToUInt16(body,1);
        uint item=BitConverter.ToUInt32(body,3);
        ushort material=BitConverter.ToUInt16(body,7);
        var last=s.LastRemodel;
        if (last.Until>Environment.TickCount64 && last.Character==before.Id && last.List==list &&
            last.Slot==slot && last.Item==item && last.Material==material)
        {
            await SendAsync(stream,s,1,1734,Packets.Fail(19),"remodel-repeat1734");
            return;
        }
        CharStore.CraftOutcome result;
        try
        {
            result=_store.RemodelProduct(before,list,slot,item,material,out reason);
        }
        catch (Exception ex) when (ex is InvalidOperationException or System.Text.Json.JsonException or
                                   OverflowException or FormatException)
        {
            result=null;
            reason="装备数据有变化，请重新放入。";
        }
        if (result==null)
        {
            await SendAsync(stream,s,1,1734,Packets.Fail(19),"remodel-denied1734");
            await ActivityFeedbackAsync(stream,s,reason+" 未扣除材料和金币。");
            return;
        }
        s.PendingChangeAbility=null;
        ApplyTicketRow(s,result.Row);
        var ack=new System.Collections.Generic.List<byte>{1,2};
        Wire.PutU16(ack,material);
        Wire.PutU32(ack,(uint)result.Remaining);
        Wire.PutU16(ack,ushort.MaxValue);
        ack.Add(0);
        ack.Add(result.Previous);
        ack.Add(result.Result);
        ack.Add((byte)result.State.Upgrade);
        ack.Add(list);
        Wire.PutU16(ack,slot);
        Wire.PutU16(ack,ushort.MaxValue);
        if (result.Result==3)
        {
            ack.Add((byte)result.Returns.Count);
            foreach (var grant in result.Returns)
            {
                Wire.PutU16(ack,grant.Slot);
                Wire.PutU32(ack,grant.Item);
                Wire.PutU32(ack,grant.Count);
            }
        }
        Wire.PutU16(ack,ushort.MaxValue);
        Wire.PutU32(ack,0);
        ack.AddRange(new byte[2]);
        await SendAsync(stream,s,1,1734,ack.ToArray(),"remodel1734");
        await SendCraftChangesAsync(stream,s,before);
        if (list==3)
        {
            if (result.Result!=3)
                await SendAsync(stream,s,0,14,Packets.WornUpdate14(slot,CharStore.InternalSlotForActorSlot(slot),item,
                    CharStore.GetUnsealed(result.Row),CharStore.GetDurability(result.Row)),"remodel-worn14");
            await SendAsync(stream,s,0,2,TownUserInfo549For(s),"remodel-worn2");
        }
        await SendAsync(stream,s,0,14,Packets.GoldWallet14((uint)CharStore.GetGold(s.Selected)),"remodel-gold14");
        // Commands are dispatched serially. Start the repeat guard after the
        // last write so a slow inventory refresh cannot admit a queued click.
        s.LastRemodel=(before.Id,list,slot,item,material,Environment.TickCount64+900);
    }
}
