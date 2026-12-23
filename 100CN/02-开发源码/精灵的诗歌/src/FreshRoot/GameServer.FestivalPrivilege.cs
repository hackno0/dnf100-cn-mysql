#nullable enable
using System;
using System.IO;
using System.Text.Json.Nodes;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;

namespace FreshRoot;

public sealed partial class CharStore
{
    // The daily choice expires on the next 06:00, milestones have a
    // separate 15-day timer per copy. Both use the existing storage stamps.
    internal static AuctionEdit? ReceivePrivilegeBox(CharRow row,long item,int count,DateTimeOffset expires,out int slot)
    {
        slot=-1;
        var now=DateTimeOffset.UtcNow;
        if (count!=1 || expires<=now ||
            item is not (490709062 or >=490708182 and <=490708184)) return null;
        var inv=GetInventory(row);
        if (!PlaceInBag(row,inv,item,count,out var receipt) || !receipt.IsNew) return null;
        var saved=WriteReceivedItems(row,row.StateJson,inv);
        if (saved==null) return null;
        var root=JsonNode.Parse(saved)!.AsObject();
        if (item!=490709062)
        {
            if (VoucherDays(item)!=15 || root[AdventureExpiry] is not JsonObject records ||
                records[receipt.Slot.ToString()] is not JsonArray {Count:2} mark ||
                mark[0]?.GetValue<long>() != item || expires>now.AddDays(15)) return null;
            mark[1]=expires.ToUnixTimeSeconds();
            saved=root.ToJsonString();
        }
        else
        {
            var cn=now.ToOffset(TimeSpan.FromHours(8));
            if (expires!=new DateTimeOffset(cn.AddHours(-6).Date.AddDays(1).AddHours(6),cn.Offset) ||
                DateTimeOffset.UtcNow>=expires) return null;
        }
        slot=receipt.Slot;
        return new(row,row with {StateJson=saved});
    }

    // 490708240 [expPercentUp] 50, Lv95-99, next daily reset.
    internal CharRow? UsePrivilegeCapsule(CharRow row,ushort slot)
    {
        if (row.Level is <95 or >99 || !AllowedBagPosition(row,490708240,slot)) return null;
        var root=PrepareBagRemoval(row,[(0u,slot,490708240L,1L)],out var inv);
        if (root==null) return null;
        ulong oldExp=GetExp(row), threshold=TotalExpForLevel(row.Level+1);
        if (oldExp>=threshold) return null;
        ulong add=(threshold-TotalExpForLevel(row.Level))/2;
        ulong next=Math.Min(oldExp+add,TotalExpForLevel(100));
        if (next<=oldExp) return null;
        int level=LevelForTotalExp(next);
        var state=WriteReceivedItems(row,root.ToJsonString(),inv);
        if (state==null) return null;
        lock (_gate)
        {
            var account=AdventureData(row.AccountId);
            var change=account with {Redeemed=SumExperience(account.Redeemed,next-oldExp)};
            return CommitTeamAndCharacter(row,change,WithExpAndLevel(state,next,level),level);
        }
    }

    // 只做单次购买的余额计划。必须和账户的合同生效、登录记录在同一个本机事务里提交。
    internal static AuctionEdit? PayFestivalPrivilege(CharRow row)
    {
        if (!CashShopCatalog.TryGet(9002484,out var offer) ||
            offer is not {Item:490708180,Count:1,Cera:4900}) return null;
        int before=GetCera(row);
        if(before<offer.Cera) return null;
        var after=row with {StateJson=WithCera(row.StateJson,before-(int)offer.Cera)};
        return GetCera(after)==before-offer.Cera ? new(row,after) : null;
    }
}

public sealed partial class GameServer
{
    private sealed partial record Festival
    {
        public DateTimeOffset PrivilegeStart { get; init; }
        public DateTimeOffset PrivilegeUntil { get; init; }
        internal bool HasPrivilege(DateTimeOffset now) => PrivilegeStart<=now && now<PrivilegeUntil;
    }

    private async Task UsePrivilegeCapsuleAsync(Stream stream,GameSession s,ushort slot,uint instance)
    {
        var before=s.Selected;
        var row=CurrentPlayer(s) && before!=null && s.Phase=="Town" && !_store.PostgresUp
            ? _store.UsePrivilegeCapsule(before,slot) : null;
        if (row==null)
        {
            await SendAsync(stream,s,1,44,Packets.Fail(20),"privilege-capsule-refused44");
            if (CurrentPlayer(s)) await ActivityFeedbackAsync(stream,s,
                "成长胶囊 · 限 95 至 99 级在城镇使用，请检查道具锁和有效期。本次未扣胶囊。");
            return;
        }
        ApplyTicketRow(s,row);
        var ack=new List<byte>{1};
        Wire.PutU16(ack,slot);
        ack.Add(0);
        Wire.PutU32(ack,instance);
        Wire.PutU32(ack,490708240);
        await SendAsync(stream,s,1,44,ack.ToArray(),"privilege-capsule44");
        long left=CharStore.GetInventory(row).FirstOrDefault(i=>i.Slot==slot && i.ItemId==490708240).Count;
        await SendAsync(stream,s,0,14,Packets.UpdateItem14(slot,left>0?490708240L:uint.MaxValue,left),
            "privilege-capsule14");
        await SendAdventureLevelAsync(stream,s);
        if (before!=null && CurrentPlayer(s) && s.Selected?.Id==before.Id)
            await ActivityFeedbackAsync(stream,s,$"成长胶囊 · 获得 {CharStore.GetExp(row)-CharStore.GetExp(before)} 经验，当前 {row.Level} 级。");
    }

    // 合同按账号保存。无合约、权益关闭和期限已过都要清掉原窗与本连接内的减免。
    private bool FestivalDiscount(GameSession s) => s.Selected is {} row &&
        row.AccountId==s.Account && s.PrivilegeAccount==row.AccountId &&
        s.PrivilegeFrom<=DateTimeOffset.UtcNow && DateTimeOffset.UtcNow<s.PrivilegeTo &&
        VisibleTogether(2484);

    private static int PrivilegeSeconds(Festival value,DateTimeOffset now) =>
        value.HasPrivilege(now) && value.Privilege.Season is 0 or FestivalRules.Season
            ? (int)Math.Clamp(Math.Ceiling((value.PrivilegeUntil-now).TotalSeconds),1,int.MaxValue) : 0;

    private async Task PublishPrivilegeRosterAsync(Stream stream,GameSession s)
    {
        string? account=s.Account;
        s.PrivilegeView=null;
        s.PrivilegeBuffEntry=0;
        s.PrivilegeAccount=null;
        s.PrivilegeFrom=s.PrivilegeTo=default;
        uint expires=0;
        if (!_store.PostgresUp && !string.IsNullOrEmpty(account) && VisibleTogether(2484))
        {
            var state=await EnsureAuctionStateAsync();
            await _auctionLock.WaitAsync();
            try
            {
                var value=ReadFestival(state,account);
                if (PrivilegeSeconds(value,DateTimeOffset.UtcNow)>0)
                    expires=checked((uint)value.PrivilegeUntil.ToUnixTimeSeconds());
            }
            finally { _auctionLock.Release(); }
        }
        if (account!=s.Account) return;
        var packet=new List<byte>(12);
        Wire.PutU32(packet,uint.MaxValue);
        Wire.PutU32(packet,expires>0 ? 0u : 2u);
        Wire.PutU32(packet,expires);
        await SendAsync(stream,s,0,1631,packet.ToArray(),"privilege-roster1631");
    }

    private async Task PublishPrivilegeAsync(Stream stream,GameSession s)
    {
        if (!CurrentPlayer(s) || s.Selected is not {} row || _store.PostgresUp) return;
        var state=await EnsureAuctionStateAsync();
        Festival value;
        bool enabled;
        await _auctionLock.WaitAsync();
        try
        {
            if (!CurrentPlayer(s) || s.Selected?.Id!=row.Id || s.Account!=row.AccountId) return;
            enabled=VisibleTogether(2484);
            value=ReadFestival(state,row.AccountId);
            var stamp=DateTimeOffset.UtcNow;
            int today=FestivalDay(stamp);
            if (enabled && PrivilegeSeconds(value,stamp)>0 && value.Privilege.LastDay<today)
            {
                var logged=value with {Privilege=value.Privilege.Enter(today)};
                var change=BeginAuctionChange(state);
                change.Added.Festivals[row.AccountId]=logged;
                if (CommitAuctionChange(state,change)) value=logged;
                else _log.Write("privilege-login-pending");
            }
        }
        finally { _auctionLock.Release(); }
        var now=DateTimeOffset.UtcNow;
        int day=FestivalDay(now);
        var log=value.Privilege;
        int seconds=enabled ? PrivilegeSeconds(value,now) : 0;
        bool live=seconds>0 && log.Season==FestivalRules.Season;
        if(!CurrentPlayer(s) || s.Selected?.Id!=row.Id || s.Account!=row.AccountId) return;
        // The actor flag belongs to the contract. The last N1632 byte
        // independently says who may use the single daily rental seat.
        bool hadActorFlag=s.PrivilegeAccount!=null;
        bool newVisit=s.PrivilegeView is not {} shown || shown.Character!=row.Id ||
            shown.Day!=day || shown.Start!=value.PrivilegeStart || shown.Enabled!=enabled;
        s.PrivilegeAccount=live ? row.AccountId : null;
        s.PrivilegeFrom=live ? value.PrivilegeStart : default;
        s.PrivilegeTo=live ? value.PrivilegeUntil : default;
        bool todayReady=live && log.LastDay==day;
        var packet=new List<byte>(26);
        Wire.PutU32(packet,live ? 0u : 2u);
        // 原窗从此字段扣除当前服务时间得到倒计时，不能把剩余秒数再传一次。
        Wire.PutU32(packet,live ? checked((uint)value.PrivilegeUntil.ToUnixTimeSeconds()) : 0u);
        packet.Add((byte)(live && (!todayReady || log.DailyClaim>=day) ? 1 : 0));
        Wire.PutU32(packet,live ? (uint)Math.Max(0,log.Days) : 0u);
        Wire.PutU32(packet,live ? log.Claimed&7u : 0u);
        Wire.PutU32(packet,FestivalRules.Season);
        Wire.PutU32(packet,live ? (uint)Math.Ceiling(seconds/86400d) : 0u);
        bool rentable=todayReady && log.ReserveRental(day,row.Id)!=null && PrivilegeRentalReady;
        packet.Add((byte)(rentable ? 1 : 0));
        // TownBurst sends mode 0 before the initial privilege lookup.
        // Refresh on first login, purchase, switch, expiry and reopening.
        if(s.Phase=="Town" && (live!=hadActorFlag || live && newVisit))
            await SendAsync(stream,s,0,2,UserInfo637For(s,2),"privilege-character2");
        await SendAsync(stream,s,0,1632,packet.ToArray(),"privilege-panel1632");
        s.PrivilegeView=(row.Id,day,enabled,s.PrivilegeFrom);
        if(s.Phase=="Town" && live && (newVisit || !hadActorFlag))
        {
            if(todayReady && log.RentalDay==day && log.RentalCharacter!=row.Id)
                await ActivityFeedbackAsync(stream,s,"优享礼遇 · 账号内其他角色已租装，早 6 点后可再选角色。个人传送仍可使用。");
            else if(rentable)
            {
                string Level(bool buff) => PrivilegeRentals.Find(row.Job,0,buff) is {} set
                    ? $"{set.Max(x=>EquipmentMetadata.Level(x.Item))} 级" : "请查看职业选项";
                await ActivityTextAsync(stream,s,$"优享礼遇 · 本角色已生效，个人传送冷却 5 秒。租装每天限一个角色，主套 {Level(false)}，增益套 {Level(true)}。等级不足不占名额。");
            }
        }
        await RefreshPrivilegeBuffAsync(stream,s);
    }

    // variousbufflist.etc 的 PrivilegeService_Buff 只适用于以下十个地图编号。
    // N473 是单个角色的增加列表。每次入场只加一次，不占用队伍或攻坚队宝戒效果。
    private async Task RefreshPrivilegeBuffAsync(Stream stream,GameSession s)
    {
        bool active=s.Phase=="Dungeon" && !s.SettlementStarted && s.DungeonEnteredAt!=default &&
            s.DungeonId is 100000002 or >=100000176 and <=100000181 or 100000151 or 100002511 or 100002512 &&
            FestivalDiscount(s);
        long entry=active ? s.DungeonEnteredAt.UtcTicks : 0;
        if (entry==s.PrivilegeBuffEntry) return;
        var list=new List<byte>{1};
        Wire.PutU32(list,FestivalRules.PrivilegeBuff);
        if (s.PrivilegeBuffEntry!=0)
        {
            await SendAsync(stream,s,0,474,list.ToArray(),"privilege-buff-end474");
            s.PrivilegeBuffEntry=0;
        }
        if (!active) return;
        Wire.PutU32(list,checked((uint)s.PrivilegeTo.ToUnixTimeSeconds()));
        Wire.PutU32(list,0);
        Wire.PutU32(list,1);
        await SendAsync(stream,s,0,473,list.ToArray(),"privilege-buff473");
        s.PrivilegeBuffEntry=entry;
    }

    // 只开放已经接入的第八季，购买开关不取消既有合约。
    private static bool PrivilegeRentalReady => PrivilegeRentals.Available;
    private static bool PrivilegeSalesReady => FestivalRules.Season==8 && PrivilegeRentalReady &&
        CashShopCatalog.TryGet(9002484,out var sale) && sale is {Item:490708180,Count:1,Cera:4900};

    private bool AbaddonPrivilege(GameSession s,Festival saved) =>
        FestivalDiscount(s) && PrivilegeSeconds(saved,DateTimeOffset.UtcNow)>0;

    private async Task<bool> BuySeasonServiceAsync(Stream stream,GameSession s,uint product,int count,
        byte[] body)
    {
        if(product!=9002484) return false;
        string reason="请在城镇单独购买本季礼遇";
        bool ok=count==1 && body.Length==19 && body[2]==1 && body[3]==0 &&
            BitConverter.ToUInt32(body,7)==product && CurrentPlayer(s) && s.Phase=="Town" &&
            await FestivalOperationAsync(stream,s,2483,(row,old,day)=>
            {
                var now=DateTimeOffset.UtcNow;
                reason="礼遇特权暂未开放购买";
                if(!PrivilegeSalesReady || !VisibleTogether(2484)) return null;
                reason="合约仍在生效，不能重复购买";
                if(old.PrivilegeUntil>now || old.PrivilegeStart>now) return null;
                reason="合约日期或赛季不一致，请刷新后重试";
                if(day!=FestivalDay(now) || old.Privilege.LastDay>day ||
                   old.Privilege.Season!=0 && old.Privilege.Season!=FestivalRules.Season) return null;
                reason=CharStore.GetCera(row)<4900 ? "点券不足，需要 4900 点券" : "本次购买未保存，请稍后重试";
                var edit=CharStore.PayFestivalPrivilege(row);
                if(edit==null) return null;
                return new(old with {PrivilegeStart=now,PrivilegeUntil=now.AddDays(30),
                    Privilege=old.Privilege.Enter(day)},edit,[]);
            });
        if(ok)
            await SendAsync(stream,s,1,64,Packets.CashShopPurchased(product,0,0),"privilege-purchase64");
        else
        {
            byte code=(byte)(s.Selected!=null && CharStore.GetCera(s.Selected)<4900 ? 11 : 20);
            await SendAsync(stream,s,1,64,Packets.CashShopRejected(code,product),"privilege-refused64");
            if(!VisibleTogether(2483,2484) || !PrivilegeSalesReady) reason="礼遇特权暂未开放购买";
        }
        if(s.Selected!=null)
            await SendAsync(stream,s,0,53,Packets.CeraWallet53(CharStore.GetCera(s.Selected)),"privilege-wallet53");
        if (s.Phase=="Town" && CurrentPlayer(s))
        {
            await PublishPrivilegeAsync(stream,s);
            await ActivityFeedbackAsync(stream,s,ok
                ? "优享礼遇 · 已扣 4900 点券，账号权益生效 30 天，今天的礼盒可以领取"
                : $"优享礼遇 · {reason}，未扣点券");
        }
        return true;
    }

    private async Task ReceivePrivilegeAsync(Stream stream,GameSession s,byte[] body)
    {
        // 本版按 21 字节整体写，前 13 字节不是领奖参数。只读后面的类别和档位。
        int group=body.Length==21 ? BitConverter.ToInt32(body,13) : -1;
        int key=body.Length==21 ? BitConverter.ToInt32(body,17) : -1;
        int tier=group==0 && key==0 ? -1 : group==1
            ? Array.FindIndex(FestivalRules.PrivilegeRewards,r=>r.Threshold==key) : -2;
        if (group==1 && tier<0) tier=-2;
        string reason="窗口已更新，请重新选择奖励";
        int receivedSlot=-1;
        bool ok=tier>=-1 && s.PrivilegeView is {} view && s.Selected?.Id==view.Character &&
            view.Enabled && s.Phase=="Town" && CurrentPlayer(s) &&
            await ClaimSeasonAsync(stream,s,view.Day,view.Start,tier,why=>reason=why,slot=>receivedSlot=slot);
        if (!VisibleTogether(2484)) reason="礼遇活动未开启";
        await PublishPrivilegeAsync(stream,s);
        await SendAsync(stream,s,1,1632,ok ? [1,0,0,0,0] : [0,20,0,0,0,0,0],"privilege-claim1632");
        if (!ok)
        {
            await ActivityFeedbackAsync(stream,s,$"优享礼遇 · {reason}");
            return;
        }
        var grant=tier<0 ? FestivalRules.PrivilegeDay : FestivalRules.PrivilegeRewards[tier];
        await ActivityFeedbackAsync(stream,s,$"优享礼遇 · {FestivalName(grant.Item)} ×{grant.Count} 已放入{RewardTab(receivedSlot)}，"+
            (tier<0 ? "下次早 6 点前使用" : "15 天内使用"));
    }

    private async Task TravelPrivilegeAsync(Stream stream,GameSession s,byte[] body)
    {
        bool cooling=false;
        string reason="请在普通城镇使用有效的优享礼遇个人传送。";
        TownResume? landing=null;
        if(body.Length==22 && CurrentPlayer(s) && s.Selected is {} actor && s.Phase=="Town" &&
           s.SpecialRunPartyId==0 && !IsAnyRaidChannel(s) && FestivalDiscount(s))
        {
            var request=new TownResume(BitConverter.ToUInt32(body,13),body[17],
                BitConverter.ToUInt16(body,18),BitConverter.ToUInt16(body,20),s.Dir<=7 ? s.Dir : (byte)5);
            bool ok=CanUseTownResume(s,request.Town) &&
                await FestivalOperationAsync(stream,s,2484,(row,old,day)=>
                {
                    var now=DateTimeOffset.UtcNow;
                    if(row.Id!=actor.Id || !FestivalDiscount(s) || !old.HasPrivilege(now) ||
                        old.Privilege.Season!=FestivalRules.Season || old.PrivilegeStart!=s.PrivilegeFrom ||
                        old.PrivilegeUntil!=s.PrivilegeTo || !CanUseTownResume(s,request.Town)) return null;
                    cooling=Environment.TickCount64<s.PrivilegeTravelReady ||
                        CharStore.PrivilegeTravelAfter(row)>now.ToUnixTimeMilliseconds();
                    if(cooling) return null;
                    landing=request.PrivilegeLanding(row,out reason);
                    if(landing==null) return null;
                    reason="落点未能保存，请重试。";
                    var edit=CharStore.PlanPrivilegeTravel(row,landing,now);
                    return edit==null ? null : new(old,edit,[]);
                });
            if(ok && landing!=null && CurrentPlayer(s) && s.Selected?.Id==actor.Id)
            {
                s.PrivilegeTravelReady=Environment.TickCount64+FestivalRules.TeleportCooldown*1000L;
                s.Town=landing.Town; s.Area=landing.Area; s.X=landing.X; s.Y=landing.Y; s.Dir=landing.Dir;
                await SendAsync(stream,s,1,1633,[1,0,0,0,0,0,0,0,0],"privilege-travel1633");
                await TownBurstAsync(stream,s);
                await SyncTownPresenceAsync(s,36,Array.Empty<byte>());
                return;
            }
        }
        await SendAsync(stream,s,1,1633,[0,(byte)(cooling?2:1),0,0,0,0,0,0,0,0,0],"privilege-no-travel1633");
        if(CurrentPlayer(s)) await ActivityTextAsync(stream,s,"优享传送 · "+(cooling ?
            $"传送冷却 {FestivalRules.TeleportCooldown} 秒，请稍后再试。" : reason));
    }
}
