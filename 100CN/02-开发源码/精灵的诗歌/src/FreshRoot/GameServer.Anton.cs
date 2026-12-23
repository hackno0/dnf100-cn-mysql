using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading.Tasks;

namespace FreshRoot;

// Anton raid handlers (C2S 650-662, S2C noti 569-588) + the raid hooks into
// the generic dungeon flow (op15/op16 entry, op37 load, op46 clear,
// op42/72/132 return to town). Behavior mirrors S100's AntonProtocolHandler
// and AntonSessionHandler (serve100-decompile, protocol-behavior reference
// only), re-implemented in FreshRoot style. Single-player first: the raid
// object lives on the session (like OculusRun/EvildomRun); the shared
// cross-party raid is a later step. All times are Unix seconds.
public sealed partial class GameServer
{
    private static long AntonNow() => DateTimeOffset.UtcNow.ToUnixTimeSeconds();

    // GBK/U32 string reader for raid packets (the game's raid-packet reader;
    // NOT Wire.ReadStr, which is U16 + UTF-8).
    private static string ReadAntonStr(byte[] b, ref int off)
    {
        uint len = Wire.ReadU32(b, ref off);
        if (len > b.Length - off) throw new InvalidDataException("Anton string overrun");
        string s = Encoding.GetEncoding(54936).GetString(b, off, (int)len);
        off += (int)len;
        return s;
    }

    private bool IsAntonChannel(GameSession s)
        => _table?.Endpoints.Any(e => e.Port == s.GamePort && e.Def.Type == 23 && e.Def.Group == 112) == true;

    private bool IsModernRaidChannel(GameSession s)
        => IsSpecialChannel(s, 115) || IsSpecialChannel(s, 114) || IsSpecialChannel(s, 113) || IsSpecialChannel(s, 109);

    private bool IsAnyRaidChannel(GameSession s)
        => IsAntonChannel(s) || IsModernRaidChannel(s);

    private string DefaultRaidTitle(GameSession s) =>
        IsSpecialChannel(s, 115) ? "超时空漩涡攻坚队" :
        IsSpecialChannel(s, 114) ? "普雷·伊希斯攻坚队" :
        IsSpecialChannel(s, 113) ? "希洛克攻坚队" :
        IsSpecialChannel(s, 109) ? "混沌之奥兹玛攻坚队" : "安徒恩攻坚队";

    private (AntonRaid, CharRow)[] ChannelRaidsFor(GameSession s)
        => _online.Values
            .Where(o => o.GamePort == s.GamePort && o.Anton != null && o.Selected != null && o.Anton.CharacterId==o.Selected.Id)
            .Select(o => (o.Anton!, o.Selected!))
            .ToArray();


    private CharRow[] RaidRoster(GameSession s) => RaidRoster(s, s.Anton);
    private CharRow[] RaidRoster(GameSession s, AntonRaid raid) =>
        raid == null ? Array.Empty<CharRow>() : _online.Values
            .Where(p => p.GamePort == s.GamePort && p.Anton == raid && CurrentPlayer(p))
            .Select(p => p.Selected).Where(row => row != null).DistinctBy(row => row.Id)
            .OrderBy(row => row.Id == raid.CharacterId ? 0 : 1).ThenBy(row => row.Id).ToArray();
    // 客户端在招募界面、开始攻坚后、重新取得队伍资料时都可能发来查询。
    // 只读本频道已公开的攻坚队，查不到时不创建临时队伍，也不退回其他团的资料。
    private async Task SendRaidInfoAsync(Stream stream, GameSession s, byte[] body)
    {
        byte part = body.Length > 0 ? body[0] : (byte)0;
        uint id = body.Length >= 5 ? BitConverter.ToUInt32(body, 1) : 0;
        (AntonRaid Raid, CharRow Row) item = default;
        CharRow[] members = Array.Empty<CharRow>();
        if (body.Length == 5 && part <= 2 && id != 0 && CurrentPlayer(s) && IsAnyRaidChannel(s))
        {
            item = ChannelRaidsFor(s).FirstOrDefault(entry => entry.Item1.Id == id);
            members = RaidRoster(s, item.Raid);
        }
        var reply = AntonPackets.Info(id, part, item.Raid, item.Row, members);
        await SendAsync(stream, s, 1, 1353, reply, reply[0] == 1 ? "raid-info1353" : "raid-info-missing1353");
    }

    private async Task SyncRecruitingRaidPartyAsync(GameSession leader) {
        if(leader.Anton==null||leader.Anton.State!=AntonState.Recruiting||!IsModernRaidChannel(leader))return;
        var members=leader.PartyId==0?new[]{leader}:SpecialMembers(leader);
        foreach(var peer in members)peer.Anton=leader.Anton;
        foreach(var peer in members)await AntonProjectAsync(peer.Stream,peer,create:true);
    }

    private static void AntonRequire(GameSession s)
    {
        if (s.Selected == null || s.Anton == null)
            throw new InvalidOperationException("No Anton raid");
    }

    // Lazy tick: FreshRoot has no 1s background clock, so the raid clock is
    // evaluated on every Anton interaction. Sends the full project when the
    // raid changed, plus noti 575 when a phase-0 reset kicks the player out
    // of a dungeon mid-run.
    private async Task AntonTickAsync(Stream stream, GameSession s)
    {
        AntonRaid raid = s.Anton;
        if (raid == null) return;
        AntonVisit visitBefore = raid.Visit;
        if (!raid.Tick(AntonNow())) return;
        _log.Write($"DIAG anton-tick char={s.Selected?.Id} state={raid.State} phase={raid.Phase} visit={(visitBefore == null ? 0 : visitBefore.Dungeon)}");
        await AntonProjectAsync(stream, s);
        if (visitBefore != null && raid.Visit == null && raid.State == AntonState.Fighting && s.Phase == "Dungeon")
        {
            var msg = new List<byte> { 0 };
            AntonPackets.PutStr(msg, "攻坚状态已变化，请返回等待区域。");
            await SendAsync(stream, s, 0, 575, msg.ToArray(), "anton-reset575");
        }
    }

    // ProjectAnton send order (S100): 578 Modify -> 574 State -> 570 Symbols
    // -> 572 Dungeons -> 585 Cost -> (Preparing/Fighting/Intermission)
    // 583 Timer(0,0,Deadline) + 584 Remain + per-timer 583 (kind != 4)
    // -> (Reward) 588 Result + 587 Reward x3.
    private async Task AntonProjectAsync(Stream stream, GameSession s, bool create = false)
    {
        AntonRaid raid = s.Anton;
        if (raid == null || s.Selected == null) return;
        long now = AntonNow();
        await SendAsync(stream, s, 0, 578, AntonPackets.Modify(raid, _online.TryGetValue(raid.CharacterId,out var raidLeader)?raidLeader.Selected:s.Selected, create ? 0 : 2, RaidRoster(s)), "anton-modify578");
        await SendAsync(stream, s, 0, 574, AntonPackets.State(raid), "anton-state574");
        if(IsModernRaidChannel(s)){
            await SendAsync(stream,s,0,585,ModernRaidEntryCosts(s),"raid-entry-costs585");
            return; // Modern raids own their timers and dungeon state; no Anton placeholders.
        }

        await SendAsync(stream, s, 0, 570, AntonPackets.Symbols(raid), "anton-symbols570");
        await SendAsync(stream, s, 0, 572, AntonPackets.Dungeons(raid), "anton-dungeons572");
        await SendAsync(stream, s, 0, 585, AntonPackets.EntryCost(s.Selected.Id, raid.TicketConsumed, CharStore.GetAntonTicketCount(s.Selected)), "anton-cost585");
        if (raid.State is AntonState.Preparing or AntonState.Fighting or AntonState.Intermission)
        {
            await SendAsync(stream, s, 0, 583, AntonPackets.Timer(new AntonTimer(0, 0, raid.Deadline, ""), now), "anton-timer583");
            await SendAsync(stream, s, 0, 584, AntonPackets.Remaining(0, (int)Math.Max(0, raid.Deadline - now)), "anton-remain584");
            foreach (AntonTimer t in raid.Timers.Where(t => t.Kind != 4))
                await SendAsync(stream, s, 0, 583, AntonPackets.Timer(t, now), "anton-timer583");
        }
        if (raid.State == AntonState.Reward)
            await AntonProjectRewardsAsync(stream, s);
    }

    // Reward block only: 588 Result, then 587 for types 0 and 1 (granted
    // loot, or empty before the card is picked), then 587 for type 3 with
    // card 1 once the squad item was auto-granted.
    private async Task AntonProjectRewardsAsync(Stream stream, GameSession s)
    {
        AntonRaid raid = s.Anton;
        if (raid == null || s.Selected == null || raid.State != AntonState.Reward || !raid.MovieAcknowledged) return;
        await SendAsync(stream, s, 0, 588, AntonPackets.Result(raid), "anton-result588");
        foreach (int type in new[] { 0, 1 })
            await SendAsync(stream, s, 0, 587, AntonPackets.Reward(raid, type, s.Selected), "anton-reward587");
        if (raid.Rewards.ContainsKey(3))
            await SendAsync(stream, s, 0, 587, AntonPackets.Reward(raid, 3, s.Selected), "anton-reward587");
    }

    private async Task AntonFailAsync(Stream stream, GameSession s, ushort op, int code, string why)
    {
        _log.Write($"DIAG anton-reject char={s.Selected?.Id} op={op} code={code} {why}");
        await SendAsync(stream, s, 1, op, Packets.Fail((byte)code), $"anton-reject{op}");
    }

    private async Task HandleAntonOpAsync(Stream stream, GameSession s, ushort op, byte[] body)
    {
        if (s.Selected == null || s.Account == null) return;
        if (!IsAnyRaidChannel(s))
        {
            await AntonFailAsync(stream, s, op, 20, "not-raid-channel");
            return;
        }
        if(!IsModernRaidChannel(s))await AntonTickAsync(stream, s);
        long now = AntonNow();
        try
        {
            switch (op)
            {
                case 650: // RAID_ENTRY_COST_INFO: 1B stage<=1
                    if (body.Length < 1 || body[0] > 1) throw new InvalidDataException("Anton entry cost stage");
                    AntonRequire(s);
                    await SendAsync(stream, s, 1, 650, Packets.Ack(), "anton-ack650");
                    if (IsModernRaidChannel(s))
                        await SendAsync(stream,s,0,585,ModernRaidEntryCosts(s),"raid-entry-costs585");
                    else
                        await AntonProjectAsync(stream, s, create: true);
                    break;
                case 651: // RAID_MOVIE_SKIP: 1B stage<=1
                    if (body.Length < 1 || body[0] > 1) throw new InvalidDataException("Anton movie stage");
                    AntonRequire(s);
                    if(IsModernRaidChannel(s))
                    {
                        // 动画结束不重新抽奖励，也不推进安徒恩的状态机。
                        if(body.Length!=1 || !ModernFlipReady(s))throw new InvalidOperationException("Missing raid result");
                        await SendAsync(stream,s,1,651,Packets.Ack(),"raid-movie651");
                        break;
                    }
                    s.Anton.MovieDone();
                    await SendAsync(stream, s, 1, 651, Packets.Ack(), "anton-ack651");
                    await AntonProjectRewardsAsync(stream, s);
                    break;
                case 652: // SELECT_RAID_REWARD_CARD: 2B type<=1, card<=3
                    if(IsModernRaidChannel(s))
                    {
                        await SelectModernFlipAsync(stream,s,body);
                        break;
                    }
                    if (body.Length < 2 || body[0] > 1 || body[1] > 3) throw new InvalidDataException("Anton card");
                    await AntonSelectCardAsync(stream, s, body[0], body[1], now);
                    await SendAsync(stream, s, 1, 652, Packets.Ack(), "anton-ack652");
                    await AntonProjectRewardsAsync(stream, s);
                    if (s.Anton != null && s.Anton.RewardsComplete)
                        await SendAsync(stream, s, 0, 31, new byte[] { 1 }, "anton-enable-clear31");
                    break;
                case 653: // RAID_DO_BEHAVIOR: U32+U16 (echoed as noti 569)
                    if (body.Length < 6) throw new InvalidDataException("Anton behavior");
                    if (s.Phase != "Dungeon" || s.AntonVisitToken == Guid.Empty || s.Anton == null || s.Anton.Visit == null || s.Anton.Visit.Token != s.AntonVisitToken)
                        throw new InvalidOperationException("Raid behavior outside owned dungeon");
                    await SendAsync(stream, s, 1, 653, Packets.Ack(), "anton-ack653");
                    await SendAsync(stream, s, 0, 569, body, "anton-behavior569");
                    break;
                case 654: // RAID_SET_SYMBOL: U32=110, U32 operand<=10000, U8 operation<=2
                    if (IsModernRaidChannel(s))
                    {
                        await ReceiveSoloRaidSymbolAsync(s,body);
                        break;
                    }
                    if (body.Length < 9) throw new InvalidDataException("Anton symbol");
                    if (BitConverter.ToUInt32(body, 0) != 110) throw new InvalidDataException("Anton symbol key");
                    if (s.Phase != "Dungeon" || s.AntonVisitToken == Guid.Empty || s.Anton == null || s.Anton.Visit == null || s.Anton.Visit.Token != s.AntonVisitToken)
                        throw new InvalidOperationException("Stale raid script event");
                    s.Anton.ChangeBarrier((int)BitConverter.ToUInt32(body, 4), body[8], now);
                    await SendAsync(stream, s, 1, 654, Packets.Ack(), "anton-ack654");
                    await SendAsync(stream, s, 0, 570, AntonPackets.Symbols(s.Anton), "anton-symbols570");
                    break;
                case 655: // RAID_MESSAGE: U8+text(<=255)+U8 (noti 575 = body minus last byte)
                    if (body.Length < 2) throw new InvalidDataException("Anton message");
                    if (s.Phase != "Dungeon" || s.AntonVisitToken == Guid.Empty)
                        throw new InvalidOperationException("Raid message outside dungeon");
                    await SendAsync(stream, s, 1, 655, Packets.Ack(), "anton-ack655");
                    await SendAsync(stream, s, 0, 575, body.Take(body.Length - 1).ToArray(), "anton-message575");
                    break;
                case 656: // CREATE_RAID: U8(raidType)+U32 len+title+4B
                    if (s.Phase != "Town") throw new InvalidOperationException("Create raid outside town");
                    {
                        int off = 0;
                        if (body.Length < 5) throw new InvalidDataException("Anton create");
                        if (IsModernRaidChannel(s) && (s.SpecialRunKind != 0 || ActiveAdmission(s) != null))
                            throw new InvalidOperationException("Cannot recruit while a raid is running");
                        byte raidType = body[off++];
                        if(s.Anton!=null&&(s.Anton.CharacterId!=s.Selected.Id||s.Anton.State!=AntonState.Recruiting))throw new InvalidOperationException("Already in an active raid");
                        string title = ReadAntonStr(body, ref off);
                        // 02E2A9B3..02E2AA03 新版另送四个选项，保留旧版无尾段的入口。
                        if (body.Length - off is not (0 or 4)) throw new InvalidDataException("Invalid raid options");
                        if (string.IsNullOrWhiteSpace(title)) title = DefaultRaidTitle(s);
                        var raid = s.Anton ?? new AntonRaid
                        {
                            Id = ((uint)ChannelOp1For(s)[9] << 24) | ((uint)ChannelOp1For(s)[7] << 16) | ((uint)s.Selected.Id & 0xFFFFu),
                            RaidType = raidType,
                            CharacterId = s.Selected.Id,
                            Title = title,
                            ReturnTown = (int)s.Town,
                            ReturnArea = (int)s.Area,
                            ReturnX = s.X,
                            ReturnY = s.Y,
                        };
                        s.Anton = raid;
                        s.RaidWaiting=false;
                        s.AntonVisitToken = Guid.Empty;
                        _log.Write($"DIAG raid-create char={s.Selected.Id} port={s.GamePort} raidType={raidType} raid={raid.Id} title={title}");
                        var ack = new List<byte>();
                        Wire.PutU32(ack, raid.Id);
                        // ACK656 opens the raid UI immediately. Populate its directory and roster first.
                        var dir = AntonPackets.Directory(ChannelRaidsFor(s));
                        foreach (var peer in _online.Values.Where(o => o.GamePort == s.GamePort && o.Stream != null))
                            await SendToSessionAsync(peer, 0, 577, dir, "raid-list577");
                        await SyncRecruitingRaidPartyAsync(s);
                        await SendAsync(stream, s, 1, 656, Packets.Ack(ack.ToArray()), "anton-ack656");
                    }
                    break;
                case 657: // LEAVE_RAID: U16 charId
                    if (body.Length < 2 || BitConverter.ToUInt16(body, 0) != s.Selected.Id)
                        throw new InvalidOperationException("Cannot leave another raid member");
                    if (s.Phase != "Town") throw new InvalidOperationException("Leave raid from waiting town");
                    {
                        await LeaveRecruitingRaidAsync(s);
                        // 02A4C4EC，主动退出带 0。非零会切到另一条提示分支。
                        await SendAsync(stream, s, 1, 657, Packets.Ack(0), "anton-ack657");
                    }
                    break;
                case 658: // START_RAID: empty
                    if (body.Length != 0) throw new InvalidDataException("Start raid request");
                    if (s.Phase != "Town") throw new InvalidOperationException("Start raid from waiting town");
                    if (IsModernRaidChannel(s))
                    {
                        AntonRequire(s);
                        if (s.Anton.CharacterId != s.Selected.Id || s.Anton.State != AntonState.Recruiting ||
                            s.SpecialRunKind != 0 || s.Sirocco != null || s.Ozma != null || s.Prey != null || s.CosmoFiend != null)
                            throw new InvalidOperationException("Raid start requires an idle recruiting leader");
                        bool started = IsSpecialChannel(s,113) ? await StartSiroccoRaidAsync(stream,s,body,658)
                            : IsSpecialChannel(s,109) ? await StartOzmaRaidAsync(stream,s,body,658)
                            : IsSpecialChannel(s,114) ? await StartPreyRaidAsync(stream,s,body,658)
                            : await StartCosmoFiendWarAsync(stream,s,body,658);
                        if(!started)await AntonFailAsync(stream,s,658,20,"missing raid entry ticket");
                        // An interrupted unpaid start already removed its raid
                        // for every member and published the cancellation.
                        if(s.Anton==null)return;
                        // 各团也会自己拒绝开始，返回 true 只说明它已经回过包。
                        // 失败码 20 没有专用提示，按实际条件另发一条说明。
                        if(s.Sirocco==null && s.Ozma==null && s.Prey==null && s.CosmoFiend==null)
                            await ActivityFeedbackAsync(stream,s,RaidStartExplanation(s));

                        return;
                    }
                    else
                    {
                        await AntonPrepareAsync(stream, s, now);
                    }
                    await SendAsync(stream, s, 1, 658, Packets.Ack(), "anton-ack658");
                    await AntonProjectAsync(stream, s);
                    await SendAsync(stream, s, 0, 581, Array.Empty<byte>(), "anton-prepare581");
                    break;
                case 659: // SET_RAID_WAITING: 2B (<=1, ==0)
                    if (body.Length < 2 || body[0] > 1 || body[1] != 0) throw new InvalidDataException("Anton waiting");
                    await SendAsync(stream, s, 1, 659, Packets.Ack(), "anton-ack659");
                    await SendAsync(stream, s, 0, 577, AntonPackets.Directory(ChannelRaidsFor(s)), "anton-list577");
                    s.RaidWaiting=body[0]!=0;
                    foreach(var peer in _online.Values.Where(p=>p.GamePort==s.GamePort&&p.Stream!=null))
                        await SendToSessionAsync(peer,0,579,RaidWaitingPacket(s),"raid-waiting579");
                    break;
                case 660: // REJOIN_RAID: U32 raidId
                    if (body.Length < 4 || s.Anton == null || BitConverter.ToUInt32(body, 0) != s.Anton.Id)
                        throw new InvalidOperationException("Raid rejoin identity mismatch");
                    s.Anton.DisconnectedAt = 0;
                    if(IsModernRaidChannel(s) && s.Anton.State==AntonState.Fighting)
                        s.Anton.Phase=RaidPhase(s);
                    _log.Write($"DIAG anton-rejoin char={s.Selected.Id} raid={s.Anton.Id}");
                    await SendAsync(stream, s, 1, 660, Packets.Ack(), "anton-ack660");
                    await AntonProjectAsync(stream, s, create: true);
                    if(IsModernRaidChannel(s) && s.Anton.State==AntonState.Fighting && ActiveAdmission(s)!=null)
                    {
                        var clock=DateTimeOffset.UtcNow;
                        var timer=s.SpecialRunKind switch
                        {
                            8=>s.Ozma?.TimerPacket(clock),9=>s.Prey?.TimerPacket(clock),
                            10=>s.Sirocco?.TimerPacket(clock),12=>s.CosmoFiend?.TimerPacket(clock),_=>null
                        };
                        if(timer!=null)await SendAsync(stream,s,0,583,timer,"raid-rejoin-timer583");
                    }
                    break;
                case 661: // RAID_MANAGER_WORK: U32 action + U32 charId + U32 partyIdx
                    if (body.Length < 12)
                        throw new InvalidDataException("Raid manager work length");
                    AntonRequire(s);
                    await SendAsync(stream, s, 1, 661, Packets.Ack(), "anton-ack661");
                    // action0 requests missing player identity; publish the complete roster
                    // and actor identity instead of acknowledging an empty operation.
                    uint targetId=BitConverter.ToUInt32(body,4);
                    if(BitConverter.ToUInt32(body,0)==0&&_online.TryGetValue((int)targetId,out var target)&&target.Anton==s.Anton&&SharesTown(s,target)&&target!=s)
                        await SendTownPeerInfoAsync(s,target);
                    await AntonProjectAsync(stream, s,create:true);
                    break;
                case 662: // MODIFY_RAID_INFO: U8(0)+title+1B
                    AntonRequire(s);
                    if (s.Anton.CharacterId != s.Selected.Id || s.Anton.State != AntonState.Recruiting)
                        throw new InvalidOperationException("Only the recruiting leader can rename a raid");
                    {
                        int off = 0;
                        if (body.Length < 5) throw new InvalidDataException("Anton rename");
                        off++;
                        string title = ReadAntonStr(body, ref off);
                        if (body.Length-off is not (0 or 1)) throw new InvalidDataException("Anton rename options");
                        if (string.IsNullOrWhiteSpace(title)) throw new InvalidDataException("Anton rename empty");
                        s.Anton.Title = title;
                        s.Anton.Version++;
                        _log.Write($"DIAG anton-rename char={s.Selected.Id} raid={s.Anton.Id} title={title}");
                        await SendAsync(stream, s, 1, 662, Packets.Ack(), "anton-ack662");
                        await AntonProjectAsync(stream, s);
                        var updated = AntonPackets.Modify(s.Anton,s.Selected,2);
                        var directory = AntonPackets.Directory(ChannelRaidsFor(s));
                        foreach (var peer in _online.Values.Where(p=>p.GamePort==s.GamePort && p.Stream!=null))
                        {
                            if (peer!=s && peer.Anton==s.Anton)
                                await SendToSessionAsync(peer,0,578,updated,"raid-title578");
                            await SendToSessionAsync(peer,0,577,directory,"raid-title-directory577");
                        }
                    }
                    break;
            }
        }
        catch (InvalidDataException ex)
        {
            await AntonFailAsync(stream, s, op, 20, ex.Message);
        }
        catch (InvalidOperationException ex)
        {
            await AntonFailAsync(stream, s, op, 20, ex.Message);
        }
        _log.Write($"DIAG anton-command char={s.Selected.Id} op={op} state={s.Anton?.State} phase={s.Anton?.Phase}");
    }

    // START_RAID: weekly clear check + ticket consume (S100 Prepare), then
    // the 3s preparing window. The ticket is consumed once per raid, not
    // per dungeon; a phase-0 reward does not consume a weekly clear.
    private async Task AntonPrepareAsync(Stream stream, GameSession s, long now)
    {
        AntonRaid raid = s.Anton;
        if (raid == null) throw new InvalidOperationException("No Anton raid");
        if (raid.State == AntonState.Reward)
            raid.FinishRewards(now);
        if (!raid.TicketConsumed)
        {
            if (CharStore.GetAntonWeekClears(s.Selected, DateTimeOffset.UtcNow) >= AntonRaidCatalog.WeeklyClearLimit)
                throw new InvalidOperationException("Anton weekly clear limit reached");
            int tickets = CharStore.GetAntonTicketCount(s.Selected);
            if (!GmPanelRates.FreeTickets && tickets < AntonRaidCatalog.TicketCount)
                throw new InvalidOperationException($"Missing Anton entry material {AntonRaidCatalog.TicketItemId} x{AntonRaidCatalog.TicketCount}");
            var spent = GmPanelRates.FreeTickets ? s.Selected : _store.SpendItem(s.Selected, AntonRaidCatalog.TicketItemId, AntonRaidCatalog.TicketCount);
            if (spent == null) throw new InvalidOperationException("Anton ticket consume lost the race");
            s.Selected = spent;
            int ri = s.Roster.FindIndex(c => c.Id == spent.Id);
            if (ri >= 0) s.Roster[ri] = spent;
            raid.TicketConsumed = true;
            _log.Write($"DIAG anton-ticket char={s.Selected.Id} spent={AntonRaidCatalog.TicketItemId}x{(GmPanelRates.FreeTickets?0:AntonRaidCatalog.TicketCount)} left={CharStore.GetAntonTicketCount(s.Selected)}");
        }
        raid.Prepare(now);
        // Inventory changed (ticket consumed): resend it like S100 does.
        uint gold = (uint)Math.Max(0, CharStore.GetGold(s.Selected));
        var inv = CharStore.GetInventory(s.Selected);
        await SendAsync(stream, s, 0, 13, Packets.ItemMain13Town(gold, inv, (ushort)CharStore.GetExpansionExtraSlots(s.Selected), CharStore.GetUnsealed(s.Selected), CharStore.GetDurability(s.Selected)), "anton-ticket13");
    }

    // op652: grant the picked card's loot, auto-grant the squad item once
    // both cards are picked, and record the weekly clear on a full phase-1
    // completion. Idempotent: an already-granted type is a no-op.
    private async Task AntonSelectCardAsync(Stream stream, GameSession s, int type, int card, long now)
    {
        AntonRaid raid = s.Anton;
        if (raid == null) throw new InvalidOperationException("No Anton raid");
        if (raid.Rewards.ContainsKey(type)) return;
        if (raid.State != AntonState.Reward || !raid.MovieAcknowledged)
            throw new InvalidOperationException("Anton card selection before result acknowledgement");
        await AntonGrantRewardAsync(stream, s, type, card);
        if (raid.Rewards.ContainsKey(0) && raid.Rewards.ContainsKey(1) && !raid.Rewards.ContainsKey(3))
            await AntonGrantRewardAsync(stream, s, 3, 1);
        if (raid.Phase == 1 && raid.Rewards.ContainsKey(0) && raid.Rewards.ContainsKey(1) && !raid.WeekClearRecorded)
        {
            raid.WeekClearRecorded = true;
            var recorded = _store.RecordAntonClear(s.Selected, DateTimeOffset.UtcNow, out bool granted);
            if (recorded != null)
            {
                s.Selected = recorded;
                int ri = s.Roster.FindIndex(c => c.Id == recorded.Id);
                if (ri >= 0) s.Roster[ri] = recorded;
            }
            _log.Write($"DIAG anton-week-clear char={s.Selected.Id} granted={granted} clears={CharStore.GetAntonWeekClears(s.Selected, DateTimeOffset.UtcNow)}");
        }
        if (raid.RewardsComplete)
            raid.FinishRewards(now);
        _log.Write($"DIAG anton-reward char={s.Selected.Id} phase={raid.Phase} type={type} card={card} committed={raid.Rewards.Count} assets={string.Join(',', raid.Rewards.Select(kv => $"{kv.Key}:{kv.Value.ItemId}x{kv.Value.Count}"))}");
    }

    private async Task AntonGrantRewardAsync(Stream stream, GameSession s, int type, int card)
    {
        AntonRaid raid = s.Anton;
        AntonLoot loot = raid.RewardPlan.TryGetValue(type, out var planned) ? planned : new AntonLoot(0, 0, 0);
        if (loot.Count > 0)
        {
            if (loot.ItemId == 0)
            {
                long gold = (long)CharStore.GetGold(s.Selected) + loot.Count;
                if (gold > uint.MaxValue) throw new InvalidOperationException("Gold wallet full");
                var row = _store.SetGold(s.Account, s.Selected.Id, (int)gold);
                if (row != null)
                {
                    s.Selected = row;
                    int ri = s.Roster.FindIndex(c => c.Id == row.Id);
                    if (ri >= 0) s.Roster[ri] = row;
                }
                await SendAsync(stream, s, 0, 14, Packets.GoldWallet14((uint)gold), "anton-gold14");
            }
            else if (loot.ItemId==CharStore.SongId && !_store.PostgresUp)
            {
                string receipt=$"anton-songs:{raid.Instance:N}:{raid.Phase}:{type}";
                var row=_store.GrantDungeonLoot(s.Selected,receipt,new(){(loot.ItemId,loot.Count)});
                if (row==null) throw new InvalidOperationException("Anton account reward not persisted");
                ApplyTicketRow(s,row);
                await SyncRaidSongsAsync(stream,s);
            }
            else
            {
                var grant = _store.AddInventoryItem(s.Account, s.Selected.Id, loot.ItemId, loot.Count);
                if (grant.Row == null) throw new InvalidOperationException("Anton reward grant failed");
                s.Selected = grant.Row;
                int ri = s.Roster.FindIndex(c => c.Id == grant.Row.Id);
                if (ri >= 0) s.Roster[ri] = grant.Row;
                await SendAsync(stream, s, 0, 14, Packets.UpdateItem14(grant.Slot, loot.ItemId, grant.NewCount), "anton-reward14");
            }
        }
        raid.RewardGranted(type, card, loot);
    }

    // op15 raid path: the client enters the dungeon selector from the raid
    // waiting town. Answers with the open-dungeon permission list (noti 5)
    // + the 47-zero selector (noti 27) + the raid project.
    private async Task<bool> HandleAntonSelectEnterAsync(Stream stream, GameSession s)
    {
        AntonRaid raid = s.Anton;
        if (!IsAntonChannel(s) || raid == null || raid.State != AntonState.Fighting || s.Selected == null) return false;
        await SendAsync(stream, s, 1, 15, new byte[] { 1, 0 }, "anton-ack15");
        var open = raid.DungeonStates.Where(kv => kv.Value == 0).Select(kv => kv.Key).OrderBy(d => d).ToArray();
        var perm = new List<byte>();
        Wire.PutU16(perm, (ushort)open.Length);
        foreach (int d in open)
        {
            Wire.PutU32(perm, (uint)d);
            perm.Add(1);
        }
        await SendAsync(stream, s, 0, 5, perm.ToArray(), "anton-permission5");
        await SendAsync(stream, s, 0, 27, new byte[47], "anton-selector27");
        await AntonProjectAsync(stream, s);
        _log.Write($"DIAG anton-select-enter char={s.Selected.Id} open={string.Join(',', open)}");
        return true;
    }

    // op16 raid path: validates difficulty 0 + body[16..20]==0 (S100), then
    // creates the RaidVisit and lets the generic op16 flow enter the dungeon.
    // Returns false when this is not a raid entry (generic flow continues),
    // true when handled (either entered or rejected).
    private async Task<bool> HandleAntonEnterAsync(Stream stream, GameSession s, byte[] body)
    {
        int dungeon = (int)BitConverter.ToUInt32(body, 0);
        if (!AntonRaidCatalog.IsAntonRaidDungeon(dungeon)) return false;
        AntonRaid raid = s.Anton;
        if (!IsAntonChannel(s) || raid == null || raid.State != AntonState.Fighting)
        {
            _log.Write($"DIAG anton-enter-reject char={s.Selected?.Id} dungeon={dungeon} no-raid");
            await SendAsync(stream, s, 1, 16, new byte[] { 0, 4, 0, 0 }, "anton-enter-rejected16");
            return true;
        }
        if (body.Length < 5 || body[4] != 0 || (body.Length >= 20 && BitConverter.ToUInt32(body, 16) != 0))
        {
            _log.Write($"DIAG anton-enter-reject char={s.Selected?.Id} dungeon={dungeon} difficulty={body[4]}");
            await SendAsync(stream, s, 1, 16, new byte[] { 0, 4, 0, 0 }, "anton-enter-rejected16");
            return true;
        }
        try
        {
            s.AntonVisitToken = raid.Enter(dungeon).Token;
        }
        catch (InvalidOperationException ex)
        {
            _log.Write($"DIAG anton-enter-reject char={s.Selected?.Id} dungeon={dungeon} {ex.Message}");
            await SendAsync(stream, s, 1, 16, new byte[] { 0, 4, 0, 0 }, "anton-enter-rejected16");
            return true;
        }
        _log.Write($"DIAG anton-enter char={s.Selected?.Id} dungeon={dungeon} token={s.AntonVisitToken}");
        return false;
    }

    // op37 hook: after the dungeon loads, the raid client is told it entered.
    private async Task AntonLoadedAsync(Stream stream, GameSession s)
    {
        if (s.SpecialRunKind is 10 or 12 && IsModernRaidChannel(s))
            await SoloRaidRoomLoadedAsync(s);
        AntonRaid raid = s.Anton;
        if (raid == null || raid.Visit == null || s.Selected == null) return;
        await SendAsync(stream, s, 0, 571, AntonPackets.Participation(raid.Visit.Dungeon, true, s.Selected.Id), "anton-participation571");
        await SendAsync(stream, s, 0, 570, AntonPackets.Symbols(raid), "anton-symbols570");
        _log.Write($"DIAG anton-loaded char={s.Selected.Id} dungeon={raid.Visit.Dungeon}");
    }

    // op46 hook: the raid clear. Runs before the generic settlement; the
    // generic settlement (exp/cards) still follows for the dungeon itself.
    // Returns false when this is not a raid clear (generic flow continues).
    private async Task<bool> HandleAntonClearAsync(Stream stream, GameSession s)
    {
        AntonRaid raid = s.Anton;
        if (raid == null || raid.Visit == null || s.AntonVisitToken == Guid.Empty || raid.Visit.Token != s.AntonVisitToken) return false;
        long now = AntonNow();
        bool changed;
        try
        {
            changed = raid.Clear(s.AntonVisitToken, now, Random.Shared);
        }
        catch (InvalidOperationException ex)
        {
            _log.Write($"DIAG anton-clear-reject char={s.Selected?.Id} dungeon={raid.Visit.Dungeon} {ex.Message}");
            return false;
        }
        s.AntonVisitToken = Guid.Empty;
        _log.Write($"DIAG anton-clear char={s.Selected?.Id} dungeon={raid.Visit.Dungeon} phase={raid.Phase} state={raid.State} clears={raid.PhaseClears}");
        await AntonProjectAsync(stream, s);
        return changed;
    }

    // op42/72/132 hook: leaving a raid dungeon aborts the visit only (the
    // raid keeps running); the player returns to the waiting town.
    private async Task AntonAbortVisitAsync(Stream stream, GameSession s)
    {
        AntonRaid raid = s.Anton;
        if (raid == null || raid.Visit == null) return;
        int dungeon = raid.Visit.Dungeon;
        raid.Abort();
        s.AntonVisitToken = Guid.Empty;
        s.Town = AntonRaidCatalog.WaitingTown;
        s.Area = AntonRaidCatalog.WaitingArea;
        s.X = AntonRaidCatalog.WaitingX;
        s.Y = AntonRaidCatalog.WaitingY;
        _log.Write($"DIAG anton-abort char={s.Selected?.Id} dungeon={dungeon} -> town 19/2");
        await AntonProjectAsync(stream, s);
    }
}
