#nullable enable
using System;
using System.IO;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Threading.Tasks;

namespace FreshRoot;

public sealed partial class GameServer
{
    // 连接只保留下次刷新的时间。到港、物品和进度统一走账号账本，断开连接不会丢掉预约的航程。
    private sealed class ActivityClock03
    {
        public int Character;
        public int DustDay=-1;
        public DustRun? DustRoom;
        public PixelMarket03 Market { get; }=new();
        public KnightVisit03? KnightVisit;
        public JarRoom03? JarRoom;
        public EventCampaignRun? Campaign;
        public long JoustShown;
        public long JoustExplained;
        // 进城预告不能替代首次开窗。与文字提示、支援去重和结算状态分开。
        public (long Season,long Opens,ushort Number)? JoustOpened;
        public long JoustNext;
        public long JoustClose;
        public long JoustNotice;
        public (long Opens,long Tick,byte[] Data)? JoustRequest;
        public long HoneyDue;
        public int HoneyDay=-1;
        public int HoneyTiers;
        public int StampWeek=-1;
        public int FlowerDay=-1;
        public (int Slot,int Day,long Tick)? LastDanjinDraw;
        public int ClassicQueuedBytes;
        public bool ClassicBeforeReply;
        public long ClassicReminder;
        public int FragmentHintDay=-1;
        public byte[]? Notice;
        public ushort[] TownIds=[];
        public bool PendingTown;
        public bool AccelerationOffered;
        public bool AccelerationPending;
        public bool AccelerationEligible;
        public int AccelerationOfferId;
        public bool AccelerationDismissed;
        public int TownDay=-1;
        public long JewelUntil;
        public JewelView03? BattleJewel;
        public JewelForge03? Forge;
        public bool TownJewel;
        public long? PixelBeforeLogin;
        public long PixelWake;
        public int PixelDay=-1;
        public (int Item,int Count)[]? PixelDisplayedGear;
        public long Dock;
        public int FlightDay=-1;
        public byte[]? SkyView;
        public QueuedCargo03? QueuedCargo;

        public void ClearPixelView()
        {
            PixelWake=0;
            PixelDay=-1;
            PixelDisplayedGear=null;
            Market.NextVisitor=0;
            Market.Guests.Clear();
        }

        public void BeginActivityFrame(ushort op,int length)
        {
            QueuedCargo?.BeginFrame(length);
            ClassicBeforeReply=op==1956 && ClassicQueuedBytes>0;
            if (ClassicQueuedBytes>0) ClassicQueuedBytes=Math.Max(0,ClassicQueuedBytes-length);
        }
    }

    private readonly ConditionalWeakTable<GameSession,ActivityClock03> _clocks03=new();

    private ActivityClock03 Clock03(GameSession s,int id)
    {
        var clock=_clocks03.GetValue(s,_=>new ActivityClock03{Character=id});
        if (clock.Character!=id)
        {
            _clocks03.Remove(s);
            clock=_clocks03.GetValue(s,_=>new ActivityClock03{Character=id});
        }
        return clock;
    }

    partial void PulseActivity03(Stream stream,GameSession s,ref Task result)
    {
        if (_store.PostgresUp || s.Selected is not {} row || !CurrentPlayer(s) ||
            s.Account!=row.AccountId || s.Phase is not ("Town" or "Dungeon" or "DungeonSelect")) return;
        if (!_clocks03.TryGetValue(s,out var clock) || clock.Character!=row.Id) return;
        result=AdvanceActivityClock03Async(stream,s,clock,DateTimeOffset.UtcNow);
    }

    private async Task AdvanceActivityClock03Async(Stream stream,GameSession s,
        ActivityClock03 clock,DateTimeOffset now)
    {
        // 共用处已先发送有变化的 N108。按这一轮的名单变化补发原窗，不重复走选角、进城或通关。
        if (!ReferenceEquals(clock.Notice,s.LastActivityDisplay))
        {
            clock.Notice=s.LastActivityDisplay;
            clock.PendingTown=true;
            var active=Activities.VisibleEventIds();
            if (clock.TownIds.Contains((ushort)2552) && !active.Contains((ushort)2552))
                await PublishDarkWorldAsync(stream,s,closing:true);
            // 地下城里也会收到名单。先忘记关闭的显示，下次回城才能正确重开。
            clock.TownIds=clock.TownIds.Where(id=>active.Contains(id)).ToArray();
            if (!active.Contains((ushort)601)) clock.ClearPixelView();
            if (!active.Contains((ushort)2557))
            {
                clock.Dock=0;
                clock.FlightDay=-1;
                clock.SkyView=null;
            }
            // 关闭入口只清显示和支援，保留已登记场次的开奖时刻。
            if (!active.Contains((ushort)2365))
            {
                clock.JoustNext=clock.JoustShown=0;
                clock.JoustOpened=null;
            }
            if (!active.Contains((ushort)4181)) clock.JewelUntil=0;
            if (!active.Contains(GoldenDust.Event)) clock.DustDay=-1;
            if (!active.Contains(HoneyTimeCN.Id)) clock.HoneyDue=0;
            else if (clock.HoneyDue==0) await PublishHoneyAsync(stream,s,flush:true,ready:true);
            if (s.PrivilegeView is {} shown && shown.Enabled!=active.Contains((ushort)2484))
                await PublishPrivilegeAsync(stream,s);
        }
        if (s.PrivilegeView is {} privilege && privilege.Character==clock.Character &&
            (privilege.Day!=FestivalDay(now) || s.PrivilegeAccount!=null && now>=s.PrivilegeTo))
            await PublishPrivilegeAsync(stream,s);
        if (clock.JoustClose>0 && now.ToUnixTimeSeconds()>=clock.JoustClose)
            await SettleWatchedKnight03Async(s,clock);
        if (clock.DustDay!=FestivalDay(now) && Activities.Enabled(GoldenDust.Event))
            await PublishDustAsync(stream,s);
        if (clock.HoneyDue>0 && now.ToUnixTimeMilliseconds()>=clock.HoneyDue)
            await PublishHoneyAsync(stream,s,flush:true);
        if (clock.BattleJewel!=null) await RefreshJewelBattle03Async(stream,s,clock);
        if (clock.Forge!=null || s.ElfRing?.Set==15) await RefreshJewelForge03Async(stream,s);
        if (_khazanViews.TryGetValue(s,out _)) await RefreshKhazanJewelAsync(stream,s);
        if(_buffViews.TryGetValue(s,out var buffView) && Environment.TickCount64>=buffView.NextRefresh)
            await PublishTeamBuffsAsync(stream,s);
        if (s.Phase!="Town") return;
        if(s.Town==42 && s.Area==0 && !s.EntryQuestSyncPending && s.Selected is {Level:>=100})
            await RefreshRubyTownAsync(stream,s,now);
        int day=FestivalDay(now);
        if (clock.PendingTown)
        {
            var active=Activities.VisibleEventIds();
            bool Added(ushort id) => active.Contains(id) && !clock.TownIds.Contains(id);
            bool rollover=clock.TownDay>=0 && day>clock.TownDay;
            if (!rollover)
            {
                bool panda=Added(PandaEvent03),jar=Added(JarEvent03);
                if (panda || jar)
                await SyncMayProgress03Async(stream,s,now,0,null,
                        panda && jar ? (ushort)0 : panda ? PandaEvent03 : JarEvent03,entering:panda);
                if (Added(2370)) await PublishFlower03Async(stream,s);
                if (Added(4180)) await PublishSong03Async(stream,s);
                if (Added(4188) || Added(WorldTreeStory.PortalEvent)) await PublishForestAsync(stream,s);
                if (Added(4182)) await PublishWorldTree03Async(stream,s);
            }
            if (Added(2208) && (!rollover || (day-3)/7==(clock.TownDay-3)/7))
                await PublishWeek03Async(stream,s);
            if (Added(601)) await PublishPixel03Async(stream,s);
            if (Added(2557)) await PublishSky03Async(stream,s,full:true);
            if (Added(2552) && !rollover) await PublishDarkWorldAsync(stream,s);
            if (Added(320) && !rollover) await PublishAssaultGiftAsync(stream,s);
            if (clock.AccelerationOffered != (AccelerationParticipant(s) != null))
                await PublishAccelerationEntryAsync(stream,s,refreshActor:true);
            if (Added(851) && !rollover) await RefreshGrowthWindowAsync(stream,s);
            if (Added(2365)) await RefreshKnight03Async(stream,s);
            if (Added(4181)) await PublishJewel03Async(stream,s);
            if (Added(Sanctuary.Event)) await PublishSanctuaryDoorsAsync(stream,s);
            if (Added(NeoDimensionCN.Event)) await PublishNeoAsync(stream,s);
            if (s.Selected?.Id!=clock.Character || s.Phase!="Town" || !CurrentPlayer(s)) return;
            clock.TownIds=active;
            clock.PendingTown=false;
        }
        if (clock.TownDay>=0 && day>clock.TownDay)
        {
            // 重置界面并结清战歌上一局已保存的关卡。跨天不虚增登录、通关或入场次数。
            await PublishAbaddonAsync(stream,s);
            await PublishLandCountAsync(stream,s);
            await PublishDazzlementAsync(stream,s);
            if((day-3)/7>(clock.TownDay-3)/7) await PublishGraveAsync(stream,s,true);
            await PublishAssaultGiftAsync(stream,s);
            await RefreshGrowthWindowAsync(stream,s);
            await PublishNeoAsync(stream,s);
            await PublishDarkWorldAsync(stream,s);
            await SyncMayProgress03Async(stream,s,now,0,null);
            await PublishFlower03Async(stream,s);
            if ((day-3)/7>(clock.TownDay-3)/7)
                await PublishWeek03Async(stream,s);
            await PublishSong03Async(stream,s);
            await PublishForestAsync(stream,s);
            await PublishWorldTree03Async(stream,s);
            if (s.Selected?.Id!=clock.Character || s.Phase!="Town" || !CurrentPlayer(s)) return;
            clock.TownDay=day;
        }
        if (clock.JewelUntil>0 && now.ToUnixTimeSeconds()>=clock.JewelUntil)
        {
            clock.JewelUntil=0;
            await PublishJewel03Async(stream,s);
        }
        if (clock.TownJewel) await RefreshTownJewel03Async(stream,s,clock);
        if (clock.JoustNext>0 && now.ToUnixTimeSeconds()>=clock.JoustNext)
        {
            clock.JoustShown=0;
            clock.JoustNext=0;
            await RefreshKnight03Async(stream,s);
        }
        if ((clock.PixelWake>0 && now.ToUnixTimeSeconds()>=clock.PixelWake) ||
            (clock.PixelDay>=0 && clock.PixelDay<FestivalDay(now)))
        {
            if (VisibleTogether(601))
                await PublishPixel03Async(stream,s);
            else
            {
                clock.PixelWake=0;
                clock.PixelDay=-1;
            }
        }
        if (clock.Market.NextVisitor!=0)
            await TickPixelMarket03Async(stream,s,clock,now.ToUnixTimeSeconds());
        if ((clock.Dock>0 && clock.Dock<=now.ToUnixTimeSeconds()) ||
            (clock.FlightDay>=0 && clock.FlightDay<FestivalDay(now)))
        {
            if (AirDate03(FestivalDay(now),out _))
                await PublishSky03Async(stream,s);
            else
            {
                clock.Dock=0;
                clock.FlightDay=-1;
                clock.SkyView=null;
            }
        }
    }
}
