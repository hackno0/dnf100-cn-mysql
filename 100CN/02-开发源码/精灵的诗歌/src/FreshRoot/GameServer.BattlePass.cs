using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;

namespace FreshRoot;

// Current client: N1850=21B, N1851=529B (6+6+32), N1852=28B.
public sealed partial class GameServer
{
    private bool BattlePassOpen()=>Activities.Enabled(2520);
    private bool SaveBattlePass(GameSession s,CharStore.BattlePassState state,IReadOnlyList<(int Item,int Count)> grants=null,int consumeSlot=-1,int ceraCost=0){var saved=_store.SaveBattlePass(s.Selected,state,grants,consumeSlot,ceraCost);if(saved==null)return false;ApplyTicketRow(s,saved);return true;}

    private static bool ActivateBattlePass(CharStore.BattlePassState st,bool deluxe){
        if(deluxe?st.LuxuryPurchased:st.Premium)return false;
        st.Premium=true;
        if(deluxe){st.LuxuryPurchased=true;if(st.Level<50){st.Level=50;st.Experience=0;}}
        return true;
    }
    internal static bool PlanBattlePassPurchase(CharStore.BattlePassState state,bool deluxe)
    {
        long today=BattlePassDayNow();
        if(state.Day>today || state.LastLoginDay>today || state.Revision==long.MaxValue ||
            state.Level is <1 or >100 || state.Experience<0 || state.Claimed is not {Length:28})return false;
        BattlePassRefresh(state);
        return state.Daily.Count==6 && state.Weekly.Count==6 && state.Seasonal.Count==32 && ActivateBattlePass(state,deluxe);
    }
    // Recover previously purchased, unused contracts using the same atomic
    // consumption as manual activation. Never charge a second purchase.
    private bool RecoverBattlePassContract(GameSession s,CharStore.BattlePassState st){
        var cat=BattlePassCatalog.Value;
        var item=CharStore.GetInventory(s.Selected).Where(i=>i.Count>0&&(!st.LuxuryPurchased&&i.ItemId==cat.Package||!st.Premium&&i.ItemId==cat.Certificate)&&
            CharStore.AllowedBagPosition(s.Selected,i.ItemId,i.Slot)&&!CharStore.LockedInBag(s.Selected,i.Slot)).OrderByDescending(i=>i.ItemId==cat.Package).ThenBy(i=>i.Slot).FirstOrDefault();
        if(item.Count<=0)return false;
        var previous=(st.Premium,st.LuxuryPurchased,st.Level,st.Experience);
        if(!ActivateBattlePass(st,item.ItemId==cat.Package))return false;
        if(!SaveBattlePass(s,st,consumeSlot:item.Slot)){(st.Premium,st.LuxuryPurchased,st.Level,st.Experience)=previous;_log.Write("DIAG battlepass contract recovery deferred: concurrent state change");return false;}
        return true;
    }
    private async Task<bool> HandleBattlePassPurchaseAsync(Stream stream,GameSession s,byte[] body,uint commodity,int quantity,CashShopCatalog.Offer offer){
        var cat=BattlePassCatalog.Value;
        if(offer.Item!=cat.Certificate&&offer.Item!=cat.Package)return false;
        var st=_store.GetBattlePass(s.Account??"");
        bool valid=CurrentPlayer(s)&&s.Phase=="Town"&&BattlePassOpen()&&body.Length==19&&quantity==1&&offer.Count==1&&offer.Cera>0&&offer.Cera<=int.MaxValue;
        if(valid)valid=PlanBattlePassPurchase(st,offer.Item==cat.Package);
        if(!valid||!SaveBattlePass(s,st,ceraCost:(int)offer.Cera)){
            await SendAsync(stream,s,1,64,Packets.CashShopRejected(20,commodity),"battlepass-purchase-rejected64");
            await SendAsync(stream,s,0,53,Packets.CeraWallet53(s.Selected==null?0:CharStore.GetCera(s.Selected)),"battlepass-wallet53");return true;
        }
        await SendAsync(stream,s,1,64,Packets.CashShopPurchased(commodity,0,0),"battlepass-purchased64");
        await SendAsync(stream,s,0,53,Packets.CeraWallet53(CharStore.GetCera(s.Selected)),"battlepass-wallet53");
        await SendBattlePassProjectionAsync(stream,s,st);
        _log.Write($"DIAG battlepass-purchase account={s.Account} commodity={commodity} premium={st.Premium} deluxe={st.LuxuryPurchased} level={st.Level}");return true;
    }

    // 北京时间 06:00。Unix 第 0 日是星期四，勿与 DateOnly 的周一基准混用。
    private static long BattlePassDay(long unixSeconds) => (unixSeconds + 7200) / 86400;
    private static long BattlePassDayNow() => BattlePassDay(DateTimeOffset.UtcNow.ToUnixTimeSeconds());
    private static long BattlePassWeek(long day) => day - day%7;

    // ---- 包体 ----

    private static byte[] BattlePassPassBody(CharStore.BattlePassState st)
    {
        var body = new byte[21];
        body[0] = (byte)(st.Premium ? 1 : 0);
        BitConverter.GetBytes((uint)st.Level).CopyTo(body, 4);
        BitConverter.GetBytes((uint)st.Experience).CopyTo(body, 8);
        return body;
    }

    private static byte[] BattlePassMissionsBody(CharStore.BattlePassState st)
    {
        var body = new byte[529];
        int off = 0;
        foreach (var row in st.Daily.Concat(st.Weekly).Concat(st.Seasonal))
        {
            BitConverter.GetBytes((ushort)row.Id).CopyTo(body, off);
            BitConverter.GetBytes((uint)row.Count).CopyTo(body, off + 4);
            body[off + 8] = (byte)(row.Ready ? 1 : 0);
            body[off + 9] = (byte)(row.Claimed ? 1 : 0);
            off += 12;
        }
        body[528]=(byte)(st.Weekly.Count(r=>r.Claimed)>=BattlePassCatalog.Value.WeeklyClaimLimit?1:0);
        return body;
    }

    private static byte[] BattlePassRewardsBody(CharStore.BattlePassState st)
        => (byte[])st.Claimed.Clone();

    private async Task SendBattlePassProjectionAsync(Stream stream, GameSession s, CharStore.BattlePassState st)
    {
        await SendAsync(stream, s, 0, 1850, BattlePassPassBody(st), "battlepass-pass1850");
        await SendAsync(stream, s, 0, 1851, BattlePassMissionsBody(st), "battlepass-missions1851");
        await SendAsync(stream, s, 0, 1852, BattlePassRewardsBody(st), "battlepass-rewards1852");
        if (s.Selected is {} row && row.AccountId==st.AccountId)
        {
            bool first=s.BattlePassView is not {} shown || shown.Character!=row.Id || shown.Day!=st.Day;
            s.BattlePassView=(row.Id,st.Day,st.Revision);
            if (first && CurrentPlayer(s) && s.Phase=="Town" && BattlePassOpen())
            {
                if (st.Daily.FirstOrDefault(m=>m.Id==14 && !m.Claimed && !m.Ready) is {} contribution)
                    await ActivityTextAsync(stream,s,$"探险记 · 公会贡献度 {contribution.Count}/150，单人通关推荐地下城每次计 10 点，不需要加入公会。");
                if (st.Daily.Any(m=>m.Id==19 && !m.Claimed && !m.Ready))
                    await ActivityTextAsync(stream,s,"探险记 · 进入公会大厅也可单人完成。解锁赫顿玛尔后，从城镇走进月光酒馆即可。");
                if (!Activities.Enabled(NeoDimensionCN.Event))
                {
                    bool week=st.Weekly.Any(m=>m.Id==85 && !m.Claimed && !m.Ready) &&
                        st.Weekly.Count(m=>m.Claimed)<BattlePassCatalog.Value.WeeklyClaimLimit;
                    bool season=st.Seasonal.Any(m=>m.Id is 86 or 87 && !m.Claimed && !m.Ready);
                    if (week || season)
                        await ActivityTextAsync(stream,s,"探险记 · 魂·异界尚未开启。"+
                            (week ? "每周任务可选其他项目。" : "")+
                            (season ? "相关赛季任务需等该活动开启后通关。" : ""));
                }
            }
        }
    }

    // 原任务 19 的参数 8 指公会大厅。单人可改走普通城镇的月光酒馆。
    // 只在 C36 最终落点变化后调用，切频道回放、人物登录和刷新地图都不计入。
    private async Task RecordPassHallVisitAsync(Stream stream,GameSession s)
    {
        if (_store.PostgresUp || s.Phase!="Town" || s.Selected is not {} row ||
            row.AccountId!=s.Account || !CurrentPlayer(s) || !BattlePassOpen() ||
            s.ChannelReconnect || s.SpecialRunKind!=0) return;
        bool guild=s.Town==8 && s.Area==0 && s.X>0 && s.Y>0;
        bool tavern=s.Town==39 && s.Area==4 && CanUseTownResume(s,s.Town) &&
            new TownResume(s.Town,s.Area,s.X,s.Y,s.Dir).Allowed(row);
        if (!guild && !tavern) return;
        var pass=_store.GetBattlePass(s.Account);
        if (pass.Claimed is not {Length:28} || pass.AccountId!=s.Account) return;
        BattlePassRefresh(pass);
        if (pass.Day!=BattlePassDayNow() || !pass.Daily.Any(m=>m.Id==19 && !m.Claimed && !m.Ready) ||
            !BattlePassApplyFact(pass,10,1,8) || !BattlePassOpen() || !CurrentPlayer(s) || s.Selected!=row) return;
        if (!SaveBattlePass(s,pass))
        {
            await ActivityFeedbackAsync(stream,s,"探险记 · 到访进度未能保存，请重新进入。");
            return;
        }
        await SendBattlePassProjectionAsync(stream,s,pass);
        await ActivityFeedbackAsync(stream,s,guild
            ? "探险记 · 已进入公会大厅，请在每日任务领取经验。"
            : "探险记 · 已到访月光酒馆，公会大厅任务完成，请在每日任务领取经验。");
    }

    // ---- 轮换 ----
    // 首次：锚点 = 本周起始日；日常 = 当天组，每周 = 本周组（第 0 组），赛季 = 固定 32 个。
    // 之后：天变了换日常组，周变了换每周组；赛季组不变。
    // 同一天/同一周内，已有进度原样保留。
    private static List<CharStore.BattlePassMissionRow> BattlePassRows(int[] ids)
        => ids.Select(id => new CharStore.BattlePassMissionRow { Id = id }).ToList();

    private static bool BattlePassRefresh(CharStore.BattlePassState st)
    {
        var cat=BattlePassCatalog.Value;
        long day=BattlePassDayNow();
        if (day<st.Day || day<st.LastLoginDay) return false;
        long week=BattlePassWeek(day);
        bool changed=false;
        if (st.AnchorDay<0)
        {
            st.AnchorDay=st.WeeklyAnchor=week;
            changed=true;
        }
        else if (st.WeeklyAnchor<0)
        {
            // Keep the saved six rows and their claims when converting a
            // Monday-based season. Advance only past a real Thursday since
            // the last saved day, and continue the same rotation sequence.
            long rounds=Math.Max(0,(st.Week-st.AnchorDay)/7);
            if (st.Week>=0 && st.Day>=0) st.Week=BattlePassWeek(st.Day);
            st.WeeklyAnchor=(st.Week>=0 ? st.Week : week)-7*(rounds%cat.Weekly.Length);
            changed=true;
        }
        if (st.Day<day)
        {
            long di=(day-st.AnchorDay)%cat.Daily.Length;
            if (di<0) di+=cat.Daily.Length;
            st.Daily=BattlePassRows(cat.Daily[(int)di]);
            st.Day=day;
            changed=true;
        }
        if (st.Week<week)
        {
            long wi=((week-st.WeeklyAnchor)/7)%cat.Weekly.Length;
            if (wi<0) wi+=cat.Weekly.Length;
            st.Weekly=BattlePassRows(cat.Weekly[(int)wi]);
            st.Week=week;
            changed=true;
        }
        if (st.Seasonal.Count==0)
        {
            st.Seasonal=BattlePassRows(cat.Seasonal);
            changed=true;
        }
        // All callers have a live player. The first action or heartbeat
        // after 06:00 can arrive before any new town login.
        if (st.LastLoginDay<day)
        {
            BattlePassApplyFact(st,30,1);
            st.LastLoginDay=day;
            changed=true;
        }
        return changed;
    }
    // ---- 进度事实 ----
    // 与 S100 的 Apply 相同：未领取的行，事实类型 == 任务类型，
    // 且（任务参数 == -1 或 事实参数 == 任务参数）时累加，封顶 Required。
    private static bool BattlePassApplyFact(CharStore.BattlePassState st, int type, int count, int param = -1)
    {
        if (count<=0) return false;
        bool changed = false;
        foreach (var row in st.Daily.Concat(st.Weekly).Concat(st.Seasonal))
        {
            if (row.Claimed) continue;
            var m = BattlePassCatalog.MissionById(row.Id);
            if (m == null || m.Type != type) continue;
            if (m.Param != -1 && param != m.Param) continue;
            int next = (int)Math.Min(m.Required,(long)row.Count+count);
            if (next == row.Count) continue;
            row.Count = next;
            row.Ready = next >= m.Required;
            changed = true;
        }
        return changed;
    }

    // ---- 经验/升级 ----
    // 与 S100 的 GainExperience 相同：经验攒够当前等级所需就升一级并扣掉，
    // 直到不够或到 100 级。Exp 表是“离开该等级所需经验”，100 级为 0。
    private static void BattlePassGainExperience(CharStore.BattlePassState st, int earned)
    {
        long exp = (long)st.Experience + earned;
        int level = st.Level;
        while (level < 100 && exp >= BattlePassCatalog.ExpForLevel(level))
        {
            exp -= BattlePassCatalog.ExpForLevel(level);
            level++;
        }
        st.Level = level;
        st.Experience = (int)exp;
    }

    // ---- 发布：进城时发 1850/1851/1852 ----
    // 在 TownBurstAsync 末尾（Phase 已置 Town）调用。
    // 首次进城初始化轮换；每天首次进城记一次登录事实（type 30，周常任务 23）。
    private async Task PublishBattlePassAsync(Stream stream, GameSession s)
    {
        if (!CurrentPlayer(s)||!BattlePassOpen()) return;
        var st = _store.GetBattlePass(s.Account);
        if(st.Claimed is not {Length:28}) { _log.Write("battlepass-claim-bitmap-invalid"); return; }
        BattlePassRefresh(st);
        bool recovered=RecoverBattlePassContract(s,st);
        if(!SaveBattlePass(s,st))return;
        if (st.Daily.Count != 6 || st.Weekly.Count != 6 || st.Seasonal.Count != 32)
        {
            _log.Write($"DIAG battlepass-rows-bad account={s.Account} daily={st.Daily.Count} weekly={st.Weekly.Count} seasonal={st.Seasonal.Count}");
            return;
        }
        if(recovered)await SendItemMain13Async(stream,s);
        await SendBattlePassProjectionAsync(stream, s, st);
        _log.Write($"DIAG battlepass-publish account={s.Account} char={s.Selected.Id} level={st.Level} exp={st.Experience} premium={st.Premium}");
    }

    // ---- C2S 1767 任务请求 ----
    private async Task HandleBattlePassMissionAsync(Stream stream, GameSession s, byte[] body)
    {
        if (!CurrentPlayer(s)) return;
        var owner=s.Selected;
        async Task RefuseMission(string reason)
        {
            if (!CurrentPlayer(s) || s.Selected.Id!=owner.Id) return;
            await SendAsync(stream,s,1,1767,Packets.Fail(20),"battlepass-mission-rejected1767");
            s.BattlePassView=null;
            await RefreshPassViewAsync(stream,s);
            await ActivityFeedbackAsync(stream,s,"探险记任务 · "+reason);
        }
        if (s.Phase!="Town") { await RefuseMission("请回城后再领取"); return; }
        if (!BattlePassOpen()) { await RefuseMission("活动未开启"); return; }
        // 体 29 = 13 字节前缀 + 16 字节；前缀 S100 也不解析，原样跳过，只记 DIAG。
        if (body.Length != 29)
        {
            _log.Write($"DIAG battlepass-mission-badbody account={s.Account} len={body.Length} hex={Convert.ToHexString(body)}");
            await RefuseMission("任务信息不完整，请重新打开探险记");
            return;
        }
        byte[] payload = body.AsSpan(13, 16).ToArray();
        byte mode = payload[0];
        ushort missionId = BitConverter.ToUInt16(payload, 1);
        int fieldA = BitConverter.ToInt32(payload, 3);
        int fieldB = BitConverter.ToInt32(payload, 7);
        bool tailZero = payload.AsSpan(11, 5).ToArray().All(b => b == 0);
        _log.Write($"DIAG battlepass-mission1767 account={s.Account} mode={mode} id={missionId} a={fieldA} b={fieldB} tailZero={tailZero} prefix={Convert.ToHexString(body.AsSpan(0, 13))}");
        if (!tailZero) { await RefuseMission("任务信息已变化，请重新打开探险记"); return; }
        var st = _store.GetBattlePass(s.Account);
        BattlePassRefresh(st);
        if (mode == 0)
        {
            // 访问：[3..6] 是次数（须 >0），[7..10] 须为 0。
            // S100 的 VisitShop：只接受任务 2（访问商城，type 11，Required 1，Param -1）。
            var m = BattlePassCatalog.MissionById(missionId);
            if (missionId == 0 || fieldA <= 0 || fieldB != 0 || m == null || m.Type != 11 || m.Required != 1 || m.Param != -1)
            {
                _log.Write($"DIAG battlepass-visit-unsupported account={s.Account} id={missionId}");
                await RefuseMission("本次操作不符合当前任务条件");
                return;
            }
            BattlePassApplyFact(st, 11, 1);
            if(!SaveBattlePass(s,st)) { await RefuseMission("访问进度未保存，请重试"); return; }
            var ack = new byte[17];
            ack[0] = 1;
            payload.CopyTo(ack, 1);
            await SendAsync(stream, s, 1, 1767, ack, "battlepass-ack1767");
            await SendBattlePassProjectionAsync(stream, s, st);
            _log.Write($"DIAG battlepass-visit account={s.Account} id={missionId} level={st.Level} exp={st.Experience}");
            return;
        }
        if (mode != 1) { await RefuseMission("无法识别这次操作，请重新打开探险记"); return; }
        // 领取：[3..6] 是类别（0 日常/1 每周/2 赛季），[7..10] 是序号。
        int category = fieldA;
        int index = fieldB;
        if (category < 0 || category > 2 || index < 0 || index >= (category == 2 ? 32 : 6))
        { await RefuseMission("任务位置已变化，请重新选择"); return; }
        List<CharStore.BattlePassMissionRow> rows = category == 0 ? st.Daily : category == 1 ? st.Weekly : st.Seasonal;
        int pos = rows.FindIndex(r => r.Id == missionId);
        if (pos < 0)
        {
            _log.Write($"DIAG battlepass-claim-notinperiod account={s.Account} id={missionId} cat={category}");
            await RefuseMission("任务已经刷新，请从当前列表选择");
            return;
        }
        var row = rows[pos];
        var mission = BattlePassCatalog.MissionById(missionId);
        if (mission == null) { await RefuseMission("未找到该任务的奖励资料，未扣次数"); return; }
        if (row.Claimed)
        {
            _log.Write($"DIAG battlepass-claim-already account={s.Account} id={missionId} cat={category}");
            await RefuseMission("这项任务的经验已经领取");
            return;
        }
        if (row.Count < mission.Required)
        {
            _log.Write($"DIAG battlepass-claim-incomplete account={s.Account} id={missionId} cat={category} count={row.Count} required={mission.Required}");
            if (missionId is 85 or 86 or 87 && !Activities.Enabled(NeoDimensionCN.Event))
            {
                await RefuseMission($"魂·异界当前未开启，进度 {row.Count}/{mission.Required}。"+
                    (category==1 ? "本周可选择其他每周任务。" : "该项需要通关魂·异界。"));
                return;
            }
            await RefuseMission($"尚未完成，当前进度 {row.Count}/{mission.Required}");
            return;
        }
        if (category == 1 && rows.Count(r => r.Claimed) >= BattlePassCatalog.Value.WeeklyClaimLimit)
        {
            _log.Write($"DIAG battlepass-claim-weeklylimit account={s.Account} id={missionId} limit={BattlePassCatalog.Value.WeeklyClaimLimit}");
            await RefuseMission($"本周已领满 {BattlePassCatalog.Value.WeeklyClaimLimit} 项每周任务");
            return;
        }
        row.Claimed = true;
        int gained=checked(mission.Exp*(category==0&&st.Premium?BattlePassCatalog.Value.GoldenRatio:1));
        BattlePassGainExperience(st,gained);
        // 领日常/每周任务后，赛季累计任务（type 36，param=类别）也涨 1。
        if (category < 2) BattlePassApplyFact(st, 36, 1, category);
        if(!SaveBattlePass(s,st)) { await RefuseMission("奖励未保存，请重新领取"); return; }
        var ack2 = new byte[17];
        ack2[0] = 1;
        payload.CopyTo(ack2, 1);
        await SendAsync(stream, s, 1, 1767, ack2, "battlepass-ack1767");
        await SendBattlePassProjectionAsync(stream, s, st);
        await ActivityFeedbackAsync(stream,s,$"探险记任务 · 已获得 {gained} 探险经验，当前等级 {st.Level}");
        _log.Write($"DIAG battlepass-claim account={s.Account} id={missionId} cat={category} exp={mission.Exp} level={st.Level} totalExp={st.Experience}");
    }

    // C1768, 00DE3890. The 19-byte block contains a 13-byte prefix and
    // a byte mode, a byte track and an Int32 level. Both tracks share the
    // account bitmap, but the receiving inventory belongs to this character.
    private async Task HandleBattlePassRewardAsync(Stream stream,GameSession s,byte[] body)
    {
        if (!CurrentPlayer(s)) return;
        var before=s.Selected;
        const string source="探险记";
        async Task Reject(string reason,bool sync=true)
        {
            await SendAsync(stream,s,1,1768,Packets.Fail(20),"battlepass-rejected1768");
            if (sync && CurrentPlayer(s) && s.Selected.Id==before.Id && BattlePassOpen())
            {
                // Reload the committed state. The local copy may already have
                // proposed claim bits or a deduction for the max-level box.
                var actual=_store.GetBattlePass(before.AccountId);
                if (actual.Claimed is {Length:28} && actual.Daily.Count==6 &&
                    actual.Weekly.Count==6 && actual.Seasonal.Count==32)
                    await SendBattlePassProjectionAsync(stream,s,actual);
            }
            await ActivityFeedbackAsync(stream,s,$"{source} · {reason}");
        }

        if (s.Phase!="Town") { await Reject("请回城后再领取奖励",false); return; }
        if (!BattlePassOpen()) { await Reject("活动未开启，未领取奖励",false); return; }
        if (body.Length!=19) { await Reject("领取信息不完整，请重新打开探险记"); return; }
        byte mode=body[13],track=body[14];
        int level=BitConverter.ToInt32(body,15);
        var st=_store.GetBattlePass(before.AccountId);
        if (st.Claimed is not {Length:28} || st.Level is <1 or >100)
        { await Reject("领取记录异常，请重新登录后再试",false); return; }
        BattlePassRefresh(st);
        var rewards=new List<(int Item,int Count)>();
        if (mode==2)
        {
            if (st.Level!=100 || st.Experience<10000 || track>1)
            { await Reject("满级后每满 10000 经验可领一份惊喜礼盒"); return; }
            // No request number on this client. Ordinary rows use the
            // persistent bitmap. Only the repeatable bonus needs a click guard.
            if (s.LastPassBonusAt!=0 && Environment.TickCount64-s.LastPassBonusAt<1500)
            { await Reject("刚刚已领取一份惊喜礼盒，请稍后再领"); return; }
            st.Experience-=10000;
            rewards.Add((490710351,1));
        }
        else
        {
            if (mode>1 || track>1 || level<1 || level>st.Level)
            { await Reject("等级尚未达到或奖励信息已变化，请刷新后再领"); return; }
            if (track==1 && !st.Premium)
            { await Reject("需先取得高级探险家资格"); return; }
            if (mode==1 && (level!=st.Level || track!=(st.Premium?1:0)))
            { await Reject("探险等级或资格已变化，请重新点全部领取"); return; }

            for (int lv=mode==0?level:1;lv<=level;lv++)
            {
                foreach (int tr in mode==0 ? new[]{(int)track} : st.Premium ? new[]{0,1} : new[]{0})
                {
                    int index=tr*14+(lv-1)/8;
                    int bit=1<<((lv-1)%8);
                    if ((st.Claimed[index]&bit)!=0) continue;
                    var rows=BattlePassCatalog.RewardsForLevel(lv).Where(r=>r.Track==tr).ToArray();
                    if (rows.Length==0) continue;
                    foreach (var r in rows) rewards.Add((r.Item,r.Count));
                    st.Claimed[index]|=(byte)bit;
                }
            }
            if (rewards.Count==0)
            {
                await SendItemMain13Async(stream,s);
                await Reject(mode==0 && BattlePassCatalog.RewardsForLevel(level).Any(r=>r.Track==track)
                    ? "本档奖励已领取，本次没有重复发放" : "目前没有可领取的奖励");
                return;
            }
        }

        if (!CurrentPlayer(s) || s.Selected!=before || !BattlePassOpen())
        { await Reject("角色或活动状态已变化，请重新领取"); return; }
        var saved=_store.SaveBattlePass(before,st,rewards,out int blocked);
        if (saved==null)
        {
            if (blocked!=0)
            {
                string tab=RewardTab(CharStore.BagRange(before,blocked).Start);
                await Reject($"{tab}放不下{PassItemName(blocked)}，请整理后重试。本次未领取");
            }
            else await Reject("本次未能保存，请重新打开探险记再领");
            return;
        }
        ApplyTicketRow(s,saved);
        if (mode==2) s.LastPassBonusAt=Environment.TickCount64;
        // N14 carries final slot counts for both new and merged stacks.
        await SendQuestInventoryChangesAsync(stream,s,before,saved);
        await SendAsync(stream,s,1,1768,new byte[]{1},"battlepass-ack1768");
        await SendBattlePassProjectionAsync(stream,s,st);
        string title=mode==0 ? $"探险记 {(track==0?"初级":"高级")}{level}级" : source;
        await PublishBagReceiptAsync(stream,s,$"{title} · {saved.Name}",before,saved,PassItemName);
        _log.Write($"DIAG battlepass-reward-granted char={saved.Id} mode={mode} track={track} level={level} items=[{string.Join(",",rewards.Select(r=>r.Item+"x"+r.Count))}]");
    }

    // ---- C2S 1772 社区请求 ----
    private async Task HandleBattlePassCommunityAsync(Stream stream, GameSession s, byte[] body)
    {
        if (s.Phase != "Town" || !CurrentPlayer(s)||!BattlePassOpen())
        {
            _log.Write($"DIAG battlepass-community-reject phase={s.Phase} account={s.Account ?? "-"} body={body.Length}");
            return;
        }
        // 体 15 = 13 字节前缀 + 2 字节。
        if (body.Length != 15)
        {
            _log.Write($"DIAG battlepass-community-badbody account={s.Account} len={body.Length} hex={Convert.ToHexString(body)}");
            return;
        }
        byte[] payload = body.AsSpan(13, 2).ToArray();
        _log.Write($"DIAG battlepass-community1772 account={s.Account} b0={payload[0]} b1={payload[1]}");
        if (payload[0] != 2 || payload[1] != 0)
        {
            await SendAsync(stream,s,1,1772,Packets.Fail(20),"battlepass-community-unavailable");return;
        }
        // S100：社区功能未开放，1863 回 8 个 0 字节的 stub；再回 ACK [1]。
        await SendAsync(stream, s, 0, 1863, new byte[8], "battlepass-community1863");
        await SendAsync(stream, s, 1, 1772, new byte[] { 1 }, "battlepass-ack1772");
    }

    // ---- 进度事实（op39/op46/op34 钩子）----
    // 只更新战令状态并保存；人在城镇时立刻把最新状态发过去，
    // 在本里时不发（回城进 TownBurstAsync 的 Publish 时再发）。
    // type：0 通关，1 杀怪，13 完成任务（v1 只接这三条；其余类型见报告）。
    private async Task BattlePassFactAsync(Stream stream, GameSession s, int type, int count, int param = -1)
    {
        if (!CurrentPlayer(s)||!BattlePassOpen()||count<=0) return;
        var st = _store.GetBattlePass(s.Account);
        BattlePassRefresh(st);
        if (!BattlePassApplyFact(st, type, count, param)) return;
        if(!SaveBattlePass(s,st))return;
        _log.Write($"DIAG battlepass-fact account={s.Account} type={type} count={count} param={param} level={st.Level} exp={st.Experience}");
        if (s.Phase == "Town" && s.Selected != null)
            await SendBattlePassProjectionAsync(stream, s, st);
    }
    private async Task<bool> HandleBattlePassContractAsync(Stream stream,GameSession s,byte[] body){
        if(body.Length!=19||BitConverter.ToUInt32(body,7)!=44)return false;
        ushort slot=BitConverter.ToUInt16(body,0);var item=CharStore.GetInventory(s.Selected).FirstOrDefault(i=>i.Slot==slot);
        var cat=BattlePassCatalog.Value;if(item.ItemId!=cat.Certificate&&item.ItemId!=cat.Package)return false;
        bool valid=CurrentPlayer(s)&&s.Phase=="Town"&&BattlePassOpen()&&body[2]==0&&BitConverter.ToUInt32(body,3)==0&&BitConverter.ToUInt32(body,11)==0&&BitConverter.ToUInt32(body,15)==0;
        if(!valid){await SendTicket507FailAsync(stream,s,slot,44);return true;}
        var st=_store.GetBattlePass(s.Account);BattlePassRefresh(st);
        bool deluxe=item.ItemId==cat.Package;
        if(!ActivateBattlePass(st,deluxe)){await SendTicket507FailAsync(stream,s,slot,44);return true;}
        if(!SaveBattlePass(s,st,consumeSlot:slot)){await SendTicket507FailAsync(stream,s,slot,44);return true;}
        var ack=new byte[8];ack[0]=1;BitConverter.GetBytes(slot).CopyTo(ack,1);BitConverter.GetBytes(44u).CopyTo(ack,4);await SendAsync(stream,s,1,507,ack,"battlepass-activation507");await SendItemMain13Async(stream,s);await SendBattlePassProjectionAsync(stream,s,st);return true;
    }

}
