using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;

namespace FreshRoot;

public sealed partial class GameServer
{
    // Five Red Jade chests and their sixteen nested Guide Stone boxes
    // use independent [cool time] 100. One native batch is one operation.
    private static bool RedJadeGift(long item) =>
        item is >=10312271 and <=10312274 or 10319996 or >=10312935 and <=10312950;

    private static string TimedGiftLabel(long item) => item switch
    {
        AeternaStory.EquipmentBox => AeternaStory.EquipmentBoxName,
        _ when AeternaCN.OutfitBox(item) => AeternaCN.ItemName((int)item),
        490019641 or 490019980 => AeternaCN.Name((int)item),
        490019786 => AeternaCN.CraftName((int)item),
        490016958 or 490016959 or 490016960 or 490017326 => "冥域时空",
        _ when Sanctuary.DelayedGift(item) => "圣域降临",
        _ when NeoDimensionCN.Gift(item) => "魂·异界",
        >=490022652 and <=490022660 or 490022662 => "周周惊喜乐开怀",
        490025771 or 490025773 or 490025774 or 490025778 or 490025780 or 490025781
            or 490025787 or 490025788 or 490025791 or 490025792 => "赛丽亚的瑰丽花篮",
        490026240 or 490026249 or 490026253 => "熊猫商店",
        _ when MayRewardsCN.JarGift(item) => "美罐商店",
        _ when DanjinClassic.Box(item) => "土罐礼盒",
        _ when JourneySupplies.Journey(item) => "阿拉德流浪之旅",
        _ when JourneySupplies.Shop(item) => "土罐的袖珍罐商店",
        AssaultGiftBox => "合金战士初上阵",
        _ when SewingCatalogCN.Box(item) => "奇迹缝纫机",
        _ when GiftCatalog.GrowthItem(item) || item is >=10308573 and <=10308575 => "成长加速",
        490021322 or 490021775 or 490021625 or 490021324 or 490021328 or 490021330 => "累积在线得好礼",
        490709061 or 490709062 or >=490708182 and <=490708184 or 490708186 => "优享礼遇",
        >=490023499 and <=490023503 or 490023517 => "命运抉择Ⅱ",
        10002616 => "真爱考验箱",
        _ when SummerFruit.Box(item) => "消暑果汁",
        _ when FestivalTradeGoods.JoustBox(item) => "骑士大竞猜",
        _ when ActivityResetCN.Box(item) => "特殊奖励重置券礼盒",
        _ when IsPassGift(item) => "阿拉德探险记",
        _=>null
    };

    private async Task OpenGiftAsync(Stream stream, GameSession s, byte[] body, ushort opcode)
    {
        GiftCatalog.Plan plan;
        string timedGift=null;
        var previous=s.Selected==null?new System.Collections.Generic.List<(int Slot,long ItemId,long Count)>():CharStore.GetInventory(s.Selected);
        try
        {
            if(!CurrentPlayer(s))
                throw new InvalidDataException("Gift has no authenticated character owner");
            if(body.Length>=2 && previous.Any(i=>i.Slot==BitConverter.ToUInt16(body,0) &&
                (GiftCatalog.GrowthItem(i.ItemId)||GrowingRelic.Box(i.ItemId)||CharStore.PcDailyItem(i.ItemId)&&i.ItemId!=490018657)) && s.Phase!="Town")
                throw new InvalidDataException("请回城后再打开活动礼盒。");
            if(body.Length>=2)
            {
                long item=previous.FirstOrDefault(i=>i.Slot==BitConverter.ToUInt16(body,0)).ItemId;
                if (!s.Perks.HasRoom && item is 490007905 or 490007906 or >=490018656 and <=490018660)
                    throw new InvalidDataException("请在启用网吧特权后打开礼盒。");
                if(GoldenDust.Cost(item)>1)
                {
                    uint times=body.Length>=6 ? BitConverter.ToUInt32(body,2) : 0;
                    long held=previous.First(i=>i.Slot==BitConverter.ToUInt16(body,0)).Count;
                    if(!CurrentPlayer(s)||s.Phase!="Town"||!VisibleTogether(GoldenDust.Event)||times is <1 or >100 ||
                        held<(long)times*GoldenDust.Cost(item))
                    {
                        await SendAsync(stream,s,1,opcode,Packets.CeraPackageFailed510(4),"golden-dust-cost");
                        await ActivityFeedbackAsync(stream,s,$"黄金之沙 · 请在活动开启时回城使用，每次消耗 {GoldenDust.Cost(item)} 个同类材料。本次未扣材料。");
                        return;
                    }
                }
                timedGift=TimedGiftLabel(item);
                if(AeternaCN.OutfitBox(item) && s.Phase!="Town")
                    throw new InvalidDataException("请回到城镇再打开装扮礼盒。");
                if(timedGift!=null && (!CurrentPlayer(s) ||
                    item is 490019641 or 490021775 or 490021328 or 490021330 or 490708186 or AssaultGiftBox && s.Phase!="Town"))
                    throw new InvalidDataException("请回到城镇后再打开礼盒。");
                if (NeoDimensionCN.Gift(item) && (!Activities.Enabled(NeoDimensionCN.Event) || s.Phase!="Town"))
                    throw new InvalidDataException("请在魂·异界活动开放时回城开盒，已持有的礼盒保留。");
                if ((item==AssaultGiftBox && !Activities.Enabled(320)) ||
                    (GiftCatalog.GrowthItem(item) && !BladeSongOpen()))
                    throw new InvalidDataException("活动未开放，已持有的礼盒保留。");
                if (Sanctuary.DelayedGift(item) && (!CurrentPlayer(s) || !Activities.SanctuaryGiftPeriod(DateTimeOffset.UtcNow)))
                    throw new InvalidDataException("圣域活动尚未开启，保留原礼盒。");
                // The level-100 list contains the preview boxes but none of
                // their 105 equipment / 110 material targets. Keep the box.
                if (Sanctuary.MissingRewards(item))
                    throw new InvalidDataException("本版未收录圣域后期开箱的目标物品，保留原礼盒。");
                if ((item is >=490710156 and <=490710160 or >=490710174 and <=490710177) &&
                    (!CurrentPlayer(s) || s.Phase!="Town" ||
                    s.SpecialRunKind!=0 || s.SpecialRunPartyId!=0))
                    throw new InvalidDataException("请回到普通城镇后再打开每周礼袋。");
                if ((item is 490710136 or 490710138 or 490710139) && (!CurrentPlayer(s) || s.Phase!="Town" ||
                    s.SpecialRunKind!=0 || s.SpecialRunPartyId!=0))
                    throw new InvalidDataException("请回到普通城镇后再打开支援礼包。");
                if (!SupplyAvailable(s,item))
                    throw new InvalidDataException("该活动礼盒不在使用期内或当前地点不能使用。");
                if (item is >=10092850 and <=10092855 &&
                    s.PotionReadyAt.TryGetValue(checked(-(int)item),out var envelopeAt) && Environment.TickCount64<envelopeAt)
                    throw new InvalidDataException("邀请函信封还在冷却。");
                if (RedJadeGift(item) && (!CurrentPlayer(s) ||
                    s.PotionReadyAt.TryGetValue(checked(-(int)item),out var jadeReady) &&
                    Environment.TickCount64<jadeReady))
                    throw new InvalidDataException("请等待红玉宝箱冷却完成。");
                if (item==10002616 && s.PotionReadyAt.TryGetValue(-10002616,out var weddingReady) &&
                    Environment.TickCount64<weddingReady) throw new InvalidDataException("wedding-box-cooldown");
                if ((FestivalTradeGoods.JoustBox(item) || SummerFruit.Box(item)) &&
                    s.PotionReadyAt.TryGetValue(checked(-(int)item),out var nextOpen) &&
                    Environment.TickCount64<nextOpen)
                    throw new InvalidDataException("活动礼盒正在冷却。");
                if(ElfRewards.TownOnly(item) && (!CurrentPlayer(s) || s.Phase!="Town" ||
                    ElfRewards.NoAssault(item) && (s.SpecialRunKind!=0 || s.SpecialRunPartyId!=0) ||
                    ElfRewards.Cooldown(item) && s.PotionReadyAt.TryGetValue(checked(-(int)item),out var ready) &&
                    Environment.TickCount64<ready))
                    throw new InvalidDataException("当前地点或冷却时间不允许开启该活动礼盒。");
                if(PalaceGifts.Handles(item) && (!CurrentPlayer(s) ||
                   PalaceGifts.TownOnly.Contains(item) && s.Phase!="Town" ||
                   PalaceGifts.Cooldown.Contains(item) && s.PotionReadyAt.TryGetValue(checked(-(int)item),out var ends) &&
                   Environment.TickCount64<ends))
                    throw new InvalidDataException("当前地点或冷却时间不允许开启该礼盒。");
                if (CharStore.RaidEntryBox(item) && !CurrentPlayer(s))
                    throw new InvalidDataException("请在当前角色回城后开启门票礼盒。");
                if((RuneGifts.Box(item)!=null || CharStore.SpecialWeekly(item) || CharStore.TimedTicketBox(item) ||
                    CharStore.RaidEntryBox(item)) && (s.Phase!="Town" ||
                    s.PotionReadyAt.TryGetValue(checked(-(int)item),out var until) && Environment.TickCount64<until))
                    throw new InvalidDataException("请在城镇等待礼盒冷却完成。");
            }
            var now=DateTimeOffset.UtcNow;
            long source=body.Length>=2 ? previous.FirstOrDefault(i=>i.Slot==BitConverter.ToUInt16(body,0)).ItemId : 0;
            plan=GiftCatalog.Build(s.Selected,body,opcode,now.ToUnixTimeSeconds(),JarGuidanceEnd(source,now));
        }
        catch(Exception ex) when(ex is InvalidDataException or ArgumentException or OverflowException or FormatException or InvalidOperationException)
        {
            _log.Write($"DIAG gift-open-rejected op={opcode} account={s.Account} char={s.Selected?.Id} slot={(body.Length>=2?System.BitConverter.ToUInt16(body,0):-1)} length={body.Length} payload={System.Convert.ToHexString(body)} reason={ex.Message}");
            await SendAsync(stream,s,1,opcode,Packets.CeraPackageFailed510(4),"gift-open-rejected");
            if (ex.Message=="Gift cannot fit in unlocked inventory slots" && CurrentPlayer(s) &&
                body.Length>=2 && CharStore.RaidEntryBox(previous.FirstOrDefault(
                    i=>i.Slot==BitConverter.ToUInt16(body,0)).ItemId))
                await ActivityFeedbackAsync(stream,s,"攻坚入场券需要材料栏空位。礼盒已保留，整理材料栏后重新开启即可。");
            else if(timedGift=="阿拉德探险记" && CurrentPlayer(s))
                await ExplainPassGiftFailureAsync(stream,s,ex.Message);
            else if(timedGift=="圣域降临" && CurrentPlayer(s))
                await ActivityFeedbackAsync(stream,s,Activities.Enabled(Sanctuary.Event)
                    ? "圣域降临 · 本版缺少后续等级对应的装备或材料，无法开出内容，原礼盒已保留。"
                    : "圣域降临 · 活动当前未开启，原礼盒已保留。");
            else if(timedGift=="合金战士初上阵" && !Activities.Enabled(320))
                await ActivityFeedbackAsync(stream,s,"合金战士初上阵当前未开启，礼盒已保留。");
            else if(timedGift=="土罐礼盒" && !Activities.Enabled(DanjinClassic.Event))
                await ActivityFeedbackAsync(stream,s,"土罐礼盒未打开。请检查活动开关和道具状态，礼盒已保留。");
            else if(body.Length>=2 && AeternaCN.OutfitBox(previous.FirstOrDefault(i=>i.Slot==BitConverter.ToUInt16(body,0)).ItemId))
            {
                string why=ex.Message switch
                {
                    "Avatar inventory is full" => "请在装扮栏留出9个空位。",
                    "请选择当前职业可以穿戴的套装。" or "请备好8个守护神的意志，并解除礼盒和材料的道具锁。" or
                    "请回到城镇再打开装扮礼盒。" or "礼盒所在格已锁定。" or "请核对装扮礼盒位置和期限。" => ex.Message,
                    _ => "请在原礼盒中选择当前职业的完整九件套，无需选择属性。"
                };
                await ActivityFeedbackAsync(stream,s,$"{timedGift} · {why}未扣礼盒和材料。");
            }
            else if(timedGift=="真爱考验箱" && ex.Message=="wedding-box-cooldown")
                await ActivityFeedbackAsync(stream,s,"真爱考验箱 · 请间隔 1 秒再打开，原箱已保留。");
            else if(timedGift==AeternaStory.EquipmentBoxName)
            {
                string why=CharStore.LockedInBag(s.Selected,BitConverter.ToUInt16(body,0)) ?
                    "请先解除礼盒所在格的道具锁。" :
                    ex.Message=="Gift cannot fit in unlocked inventory slots" ?
                    "请在装备栏留出 11 个可用空位后重试。" : "请在原窗口确认全部 11 件装备后重试。";
                await ActivityFeedbackAsync(stream,s,$"{timedGift} · 未扣礼盒。{why}");
            }
            else if(timedGift is "阿拉德流浪之旅" or "土罐的袖珍罐商店")
            {
                var item=previous.FirstOrDefault(i=>i.Slot==BitConverter.ToUInt16(body,0)).ItemId;
                string why=!SupplyAvailable(s,item) ? "请检查活动开关，并回到普通城镇。"
                    : CharStore.LockedInBag(s.Selected,BitConverter.ToUInt16(body,0)) ? "请先解除该格的道具锁。"
                    : ex.Message switch
                    {
                        "Pet inventory is full" => "请腾出宠物栏空位。",
                        "Pet food inventory is full" => "请腾出宠物栏的消耗品空位。",
                        "Avatar inventory is full" => "请为头盔和斗篷各留一个装扮栏空位。",
                        "Gift cannot fit in unlocked inventory slots" => "请检查相应背包页的空位和道具锁。",
                        _ => "请检查等级、数量及所选职业和物品，按原窗口重新选择。"
                    };
                await ActivityFeedbackAsync(stream,s,$"{timedGift} · 未扣礼盒。{why}");
            }
            else if(timedGift!=null)
                await ActivityFeedbackAsync(stream,s,$"{timedGift} · 开盒失败，未扣礼盒。请在城镇查看可用栏位、道具锁和选择项后重试。");
            return;
        }
        var prior=s.Selected;
        CharRow updated=_store.CommitGift(prior,plan);
        if(updated==null)
        {
            await SendAsync(stream,s,1,opcode,Packets.CeraPackageFailed510(4),"gift-open-persist-failed");
            if(ModCatalog.Data.Gifts.ContainsKey(plan.Source) && plan.Rewards.Any(r=>r.Kind=="growth-medal"))
                await ActivityFeedbackAsync(stream,s,"勋章未存入。请检查勋章栏空位，礼盒已保留。");
            else if(timedGift=="阿拉德探险记" && PassItems.MedalBox(plan.Source))
                await ActivityFeedbackAsync(stream,s,"探险记 · 勋章或守护珠未存入，礼盒已保留。请检查勋章栏空位后重试。");
            else if(timedGift=="土罐礼盒" && plan.Rewards.Any(r=>JadeInventory.IsCompass(r.Item)))
                await ActivityFeedbackAsync(stream,s,"土罐礼盒 · 司南未存入，请检查司南栏空位，礼盒已保留。");
            else if(timedGift!=null && plan.Rewards.Any(r=>r.Kind=="growth-stone"))
                await ActivityFeedbackAsync(stream,s,$"{timedGift} · 护石或符文未存入，礼盒已保留，请检查对应栏位后重试。");
            else if(timedGift!=null)
                await ActivityFeedbackAsync(stream,s,plan.Source==490021625
                    ? "累积在线得好礼 · 守护珠未存入，礼盒已保留。请腾出勋章栏空间后重试。"
                    : $"{timedGift} · 奖励未保存，礼盒已保留，请重新打开。");
            return;
        }
        if(FestivalTradeGoods.JoustBox(plan.Source) || SummerFruit.Box(plan.Source) || ElfRewards.Cooldown(plan.Source) || CharStore.TimedTicketBox(plan.Source) || CharStore.RaidEntryBox(plan.Source) || PalaceGifts.Cooldown.Contains(plan.Source))s.PotionReadyAt[checked(-(int)plan.Source)]=Environment.TickCount64+1000;
        if (plan.Source==10002616) s.PotionReadyAt[-10002616]=Environment.TickCount64+1000;
        if(RedJadeGift(plan.Source))
            s.PotionReadyAt[checked(-(int)plan.Source)]=Environment.TickCount64+100;
        if(RuneGifts.Box(plan.Source) is {Delay:>0} box)
            s.PotionReadyAt[checked(-(int)plan.Source)]=Environment.TickCount64+box.Delay;
        s.Selected=updated;
        int index=s.Roster.FindIndex(c=>c.Id==updated.Id);
        if(index>=0)s.Roster[index]=updated;
        if(EpicPieceCN.SelectBox(plan.Source))await SendEpicPieceListAsync(stream,s);
        await SendAsync(stream,s,1,opcode,opcode==510?Packets.CeraPackageOpened510(plan.Slot):GiftCatalog.Opened(plan),"gift-open-ack");
        // Publish only changed slots: an unrelated quickbar item must not be re-announced.
        var seals=CharStore.GetUnsealed(updated);var durability=CharStore.GetDurability(updated);
        var finalInv=CharStore.GetInventory(updated);
        foreach(int slot in previous.Select(i=>i.Slot).Union(finalInv.Select(i=>i.Slot)).OrderBy(i=>i)) {
            var old=previous.SingleOrDefault(i=>i.Slot==slot);var next=finalInv.SingleOrDefault(i=>i.Slot==slot);
            if(old==next)continue;
            await SendAsync(stream,s,0,14,Packets.UpdateItem14(slot,next.ItemId>0?next.ItemId:uint.MaxValue,next.Count,seals,durability),"gift-open-item14-delta");
        }
        if(plan.Rewards.Any(r=>JadeInventory.IsCompass(r.Item)))await SendCompassesAsync(stream,s);
        if(plan.Rewards.Any(r=>JadeInventory.IsJade(r.Item)))await SendJadesAsync(stream,s);
        foreach(int slot in plan.NewAvatarSlots)
        {
            var row=plan.Avatars.Single(a=>a.Slot==slot);
            await SendAsync(stream,s,0,916,Packets.NewAvatar916(row.Slot,row.ItemId,row.Period,row.PurchasedAt,row.Ability,DateTimeOffset.UtcNow.ToUnixTimeSeconds()),"gift-open-new-avatar");
        }
        if(plan.Rewards.Any(r=>r.Kind=="premium"))await SendPremiumContractsAsync(stream,s);
        if(plan.Source is >=10092850 and <=10092855)
            s.PotionReadyAt[checked(-(int)plan.Source)]=Environment.TickCount64+1000;
        if(plan.Source==10092856 && s.AcceptedQuests.Contains(13613u))
            await SendAsync(stream,s,0,561,Packets.ActiveQuestList(QuestCatalog.EffectiveAccepted(updated,s.AcceptedQuests),updated),"land-crystal-bag561");
        if(plan.Rewards.Any(r=>r.Kind is "silver" or "pass-cargo"))
            await SendAsync(stream,s,0,66,Packets.CargoExpanded66(CharStore.GetCargoCapacity(updated)),"growth-silver66");
        if(plan.Rewards.Any(r=>r.Kind=="growth-stone"))
            await SendAsync(stream,s,0,13,TalismanInventory(updated),"growth-stone46");
        if(plan.Rewards.Any(r=>r.Kind=="growth-medal"))
            await SendAsync(stream,s,0,13,MedalInventory(updated),"growth-medal38");
        if(plan.Rewards.Any(r=>r.Kind is "creature" or "creature_food" or "creature_artifact"))await SendPetsAsync(stream,s);
        long fruit=plan.Rewards.Where(r=>r.Item==ForestFestival.Fruit).Sum(r=>r.Count);
        if (fruit>0)
        {
            await UpdateAdventureProgressAsync(stream,s);
            await ActivityFeedbackAsync(stream,s,$"世界树果实 ×{fruit} 已存入账号共用材料，可到赛丽亚房间的森中仙灵处兑换。");
        }
        if(plan.Source is AeternaStory.EquipmentBox or 490019786 && ExpeditionTown(s) &&
            _store.ExpeditionProfile(updated) is {} expeditionProfile)
            await PublishExpeditionBooksAsync(stream,s,expeditionProfile);
        if (plan.Source is JewelPouch or 490025695)
            await PublishBagReceiptAsync(stream,s,"精灵宝戒",prior,updated,id=>FestivalName(id));
        if(plan.Source==AssaultGiftBox)
        {
            await PublishBagReceiptAsync(stream,s,"AT-SO步行者的礼物",prior,updated,
                id=>id==AssaultPotion ? "合金战士成长秘药" : FestivalName(id));
            await ActivityTextAsync(stream,s,"成长秘药为账号绑定道具，限 1 至 99 级合金战士在城镇使用。");
        }
        else if(MayRewardsCN.JarGift(plan.Source))
        {
            await PublishBagReceiptAsync(stream,s,FestivalName(plan.Source),prior,updated,id=>MayRewardsCN.Name(id)??FestivalName(id));
        }
        else if(SewingCatalogCN.Box(plan.Source) || MayRewardsCN.PandaGift(plan.Source))
        {
            bool panda=MayRewardsCN.PandaGift(plan.Source);
            string label=panda ? FestivalName(plan.Source) : SewingCatalogCN.Label(plan.Source);
            if(plan.NewAvatarSlots.Count!=0)
            {
                var items=CharStore.GetAvatarInventory(updated).Where(a=>plan.NewAvatarSlots.Contains(a.Slot)).ToArray();
                foreach(var group in items.GroupBy(i=>i.ItemId))
                {
                    string name=panda ? MayRewardsCN.Name(group.Key)??FestivalName(group.Key) : SewingCatalogCN.Label(group.Key);
                    await ActivityTextAsync(stream,s,$"{label} · {name} ×{group.Count()} 已放入装扮栏。");
                }
                await ActivityTextAsync(stream,s,$"{label} · {items.Length} 件装扮已放入装扮栏，明细见消息栏。",true);
            }
            else await PublishBagReceiptAsync(stream,s,label,prior,updated,id=>SewingCatalogCN.Label(id));
        }
        else if(AeternaCN.OutfitBox(plan.Source))
            await ActivityFeedbackAsync(stream,s,$"{timedGift} · 已消耗8个守护神的意志，武器装扮和八部位装扮共9件已放入装扮栏。");
        else if (plan.Source==490019786)
            await PublishBagReceiptAsync(stream,s,AeternaCN.CraftName(490019786),prior,updated,AeternaCN.CraftName);
        else if (plan.Source is 490019641 or 490019980)
            await PublishBagReceiptAsync(stream,s,AeternaCN.Name((int)plan.Source),prior,updated,AeternaCN.ItemName);
        else if(timedGift=="土罐礼盒")
            await DanjinGiftReceiptAsync(stream,s,prior,updated,plan);
        else if (plan.Source is >=490023499 and <=490023503)
        {
            long amount=plan.Rewards.Where(r=>r.Item==DestinyCN.Seal).Sum(r=>r.Count);
            if (amount>0)
            {
                await UpdateAdventureProgressAsync(stream,s);
                await ActivityFeedbackAsync(stream,s,$"命运抉择Ⅱ · 混沌吞噬印章 ×{amount} 已存入账号共用材料，可向欧贝斯兑换。");
            }
        }
        else if (plan.Source==490023517 && plan.NewAvatarSlots.Count>0)
            await ActivityFeedbackAsync(stream,s,"命运抉择Ⅱ · 纯血者光环已放入装扮栏。");
        else if(timedGift=="阿拉德探险记")
            await PassGiftReceiptAsync(stream,s,prior,updated,plan);
        else if(timedGift=="成长加速")
            await GrowthGiftNoticeAsync(stream,s,prior,updated,plan);
        else if(timedGift is "周周惊喜乐开怀" or "赛丽亚的瑰丽花篮" or "魂·异界"
            or "阿拉德流浪之旅" or "土罐的袖珍罐商店")
            await AttendanceGiftReceiptAsync(stream,s,prior,updated,plan,timedGift);
        else if(timedGift!=null && plan.Source==490021625)
        {
            var priorGems=CharStore.GetMedals(prior);
            var gems=CharStore.GetMedals(updated);
            foreach(var id in plan.Rewards.Select(r=>r.Item).Distinct())
            {
                long added=gems.Where(g=>g.Item==id).Sum(g=>g.Count)-priorGems.Where(g=>g.Item==id).Sum(g=>g.Count);
                if(added>0) await ActivityTextAsync(stream,s,$"{timedGift} · {FestivalName(id)} ×{added} 已放入勋章栏");
            }
            await ActivityTextAsync(stream,s,$"{timedGift} · 守护珠已存入勋章栏，详情见消息栏。",true);
        }
        else if (plan.Source==10002616)
        {
            await PublishBagReceiptAsync(stream,s,"真爱考验箱",prior,updated,
                id=>id==10002610 ? "心意娃娃" : "绝情娃娃");
            if (s.AcceptedQuests.Contains(20738u))
                await SendAsync(stream,s,0,561,Packets.ActiveQuestList(QuestCatalog.EffectiveAccepted(updated,s.AcceptedQuests),updated),"wedding-gift561");
        }
        else if(timedGift!=null)
            await PublishBagReceiptAsync(stream,s,timedGift,prior,updated,id=>FestivalName(id));
        _log.Write($"DIAG gift-open-ok op={opcode} account={s.Account} char={updated.Id} source={plan.Source} rewards={plan.Rewards.Count} avatars={plan.NewAvatarSlots.Count}");
    }

    private async Task SendAvatarInventoryAsync(Stream stream,GameSession s)
    {
        if(s.Selected==null)return;
        // Initial inventory snapshots use NOTI13, with the specialized avatar
        // expansion/count header. NOTI14 can announce an item if absent locally.
        var rows=CharStore.GetAvatarInventory(s.Selected);
        var colors=CharStore.AvatarTints(s.Selected);
        using var bytes=new MemoryStream();using var writer=new BinaryWriter(bytes);
        writer.Write((byte)1);writer.Write(CharStore.AvatarExtraSlots(s.Selected));writer.Write((ushort)rows.Count);
        long now=DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        foreach(var row in rows)
            writer.Write(AvatarTintRows.Bag(Packets.AvatarRow168(row.Slot,row.ItemId,row.Period,row.PurchasedAt,row.Ability,now),colors).AsSpan(3));
        await SendAsync(stream,s,0,13,bytes.ToArray(),"avatar-bag-snapshot");
    }
}



