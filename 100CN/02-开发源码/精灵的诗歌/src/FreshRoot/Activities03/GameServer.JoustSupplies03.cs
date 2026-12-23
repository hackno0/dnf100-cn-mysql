#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;

namespace FreshRoot;

public sealed partial class CharStore
{
    // 先在内存计算用掉一件之后的背包。有奖和无奖都能完整写入才允许抽取。
    // 这样满包时不会只留下无奖结果，也可使用最后一枚爆竹腾出的格子。
    internal CharRow? ConsumeJoustSupply03(CharRow row,ushort slot,long item)
    {
        if (PostgresUp || item is not (490009180 or 490009189) ||
            !AllowedBagPosition(row,item,slot) || LockedInBag(row,slot)) return null;
        var root=PrepareBagRemoval(row,[(0u,slot,item,1L)],out var bag);
        if (root==null) return null;
        if (item==490009180)
        {
            // chn_490009180.stk [chn random image percent]。只发命中的 190，
            // 不额外再摇一次礼盒内容。礼盒交给原 C160/C510 和已登记的 booster。
            var rewarded=bag.ToList();
            if (!PlaceInBag(row,rewarded,490009190,1,out _)) return null;
            if (Random.Shared.Next(100_000)>=80_000) bag=rewarded;
        }
        var state=WriteReceivedItems(row,root.ToJsonString(),bag);
        return state==null ? null : CommitCharacterState(row,state);
    }
}

public sealed partial class GameServer
{
    // 支援会发爆竹，爆竹可出 190 号礼盒，礼盒可能开出 189 号装扮。
    // GM 热开后，必须等本次客户端已装入这条奖励链。查看战绩、结算已提交的场次不依赖此判断。
    private static bool KnightPrizeReady03() =>
        ModCatalog.HasRepair("2365") && ModCatalog.HasRepair("joust-lancelot") &&
        GiftCatalog.Contains(490009190);

    // 两份原表的 stackable type 是 random reward item / disguise，
    // 均未定义 event action。C507、商店消耗和打开 190 均不从此处扣料。
    partial void UseJoustSupply03(Stream stream,GameSession s,ushort op,byte[] body,ref Task<bool> result)
    {
        if (op!=44 || body.Length<15 || body[2]!=0 || s.Selected is not {} row) return;
        ushort slot=BitConverter.ToUInt16(body,0);
        long item=CharStore.GetInventory(row).FirstOrDefault(i=>i.Slot==slot && i.Count>0).ItemId;
        if (item is 490009180 or 490009189)
            result=UseJoustItem03Async(stream,s,row,slot,item,body);
    }

    private async Task<bool> UseJoustItem03Async(Stream stream,GameSession s,CharRow row,
        ushort slot,long item,byte[] body,bool townRequest=false)
    {
        bool firework=item==490009180;
        uint requested=BitConverter.ToUInt32(body,townRequest ? 0 : 7);
        long tick=Environment.TickCount64;
        // 本版同款 490005594 的角色号为 110271。未装入修复组时不消耗 COS 道具。
        // 爆竹仅允许城镇室外；变身的原表另允许赛丽亚房间。
        bool allow=(townRequest ? firework && body.Length==6 && requested==item :
                body.Length==15 && (requested==0 || requested==item)) &&
            s.Selected==row && row.AccountId==s.Account && CurrentPlayer(s) &&
            CharStore.GetInventory(row).Any(i=>i.Slot==slot && i.ItemId==item && i.Count>0) &&
            !_store.PostgresUp && s.Phase=="Town" && s.SpecialRunKind==0 && s.SpecialRunPartyId==0 &&
            !s.PlayerDead && SupplyAvailable(s,item) && KnightPeriod03(DateTimeOffset.UtcNow)!=null &&
            (firework ? !(s.Town==38 && s.Area==1) && KnightPrizeReady03() :
                ModCatalog.HasRepair("2365") && ModCatalog.HasRepair("joust-lancelot")) &&
            (!s.PotionReadyAt.TryGetValue((int)item,out long until) || tick>=until);
        var after=allow ? _store.ConsumeJoustSupply03(row,slot,item) : null;
        if (after==null)
        {
            if (townRequest) await SendAsync(stream,s,1,251,Packets.Fail(22),"joust-firework-denied251");
            else await SendAsync(stream,s,1,44,Packets.Fail(20),"joust-supply-denied44");
            if (CurrentPlayer(s) && s.Selected?.Id==row.Id && s.Phase=="Town" &&
                (!s.PotionReadyAt.TryGetValue((int)item,out long ready) || tick>=ready))
            {
                string why=!VisibleTogether(2365) ? "活动未开启" :
                    firework && s.Town==38 && s.Area==1 ? "请走出赛丽亚房间，在城镇使用爆竹" :
                    !ModCatalog.HasRepair("2365") || !ModCatalog.HasRepair("joust-lancelot") || firework && !KnightPrizeReady03()
                        ? "本次启动的马战资料不完整" : "请核对道具锁、可用地点和消耗品栏空位";
                await ActivityFeedbackAsync(stream,s,$"骑士大竞猜 · {why}，本次未消耗{FestivalName(item)}。");
            }
            return true;
        }
        ApplyTicketRow(s,after);
        s.PotionReadyAt[(int)item]=tick+(firework ? 800 : 10_000);
        // 沿用原物品使用回执。只认每次真实使用，不在服务端做无人连放。
        // 490009189 的 [disguise] 原表控制模型、300 秒时长和城镇移速 +10%。
        // 直接读取同一次背包事务的结果，不再为显示效果抽取一次。
        long Boxes(CharRow owner) => CharStore.GetInventory(owner).Where(i=>i.ItemId==490009190).Sum(i=>i.Count);
        bool awarded=firework && Boxes(after)>Boxes(row);
        if (townRequest)
            await TownEffectReceiptAsync(stream,s,row,slot,(uint)item,awarded ? (byte)1 : (byte)0);
        else
        {
            var ack=new List<byte>{1};
            Wire.PutU16(ack,slot);
            ack.Add(0);
            Wire.PutU32(ack,BitConverter.ToUInt32(body,3));
            Wire.PutU32(ack,(uint)item);
            await SendAsync(stream,s,1,44,ack.ToArray(),firework ? "joust-firework44" : "joust-lancelot44");
        }
        await SendQuestInventoryChangesAsync(stream,s,row,after);
        if (firework && CurrentPlayer(s) && s.Selected?.Id==row.Id)
        {
            // 按已写入的背包判断，包括叠加和刚刚消耗最后一枚爆竹空出的格子。
            if (awarded)
                await PublishBagReceiptAsync(stream,s,"骑士马战爆竹",row,after,id=>FestivalName(id));
            else
                await ActivityTextAsync(stream,s,"骑士马战爆竹 · 本次只有庆贺效果，未获得礼盒。");
        }
        return true;
    }
}
