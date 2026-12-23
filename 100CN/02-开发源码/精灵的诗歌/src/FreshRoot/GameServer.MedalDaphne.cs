using System;using System.IO;using System.Linq;using System.Collections.Generic;using System.Threading.Tasks;
namespace FreshRoot;
public sealed partial class GameServer {
 private static byte[] MedalInventory(CharRow row)
 {
  var data=new List<byte>{38};
  var items=CharStore.GetMedals(row).Where(i=>!ModCatalog.HiddenFlag(i.Item)).ToList();
  Wire.PutU16(data,(ushort)items.Count);
  foreach(var i in items.OrderBy(i=>i.Slot))
  {
   var r=new byte[153];
   BitConverter.GetBytes((ushort)i.Slot).CopyTo(r,0);
   BitConverter.GetBytes((uint)i.Item).CopyTo(r,2);
   bool medal=MedalDaphne.Data.Value.Flags.ContainsKey(i.Item);
   BitConverter.GetBytes(medal?999999998u:(uint)i.Count).CopyTo(r,6);
   if(medal)r[10]=(byte)Math.Clamp(i.Upgrade,0,byte.MaxValue);
   if(MedalDaphne.HasSockets(i.Gems))Convert.FromHexString(i.Gems).CopyTo(r,101);
   data.AddRange(r);
  }
  return data.ToArray();
 }
 private MoveOutcome MoveMedalItemspace(GameSession s,byte from,ushort source,byte to,ushort target,uint count,uint sourceCode){
  if(count>1)return MoveFail("medal stack move not permitted");var old=CharStore.GetMedals(s.Selected);var item=from==38?old.FirstOrDefault(i=>i.Slot==source)?.Item??0:CharStore.GetEquipment(s.Selected).FirstOrDefault(i=>i.EquipSlot==32).ItemId;
  if((ModCatalog.Flag(sourceCode)!=null || ModCatalog.Flag(item)!=null || ModCatalog.HiddenFlag(sourceCode)) &&
     (!CurrentPlayer(s) || item!=sourceCode))return MoveFail("medal selection changed");
  var row=_store.MoveMedal(s.Selected,from==17?(byte)3:from,source,to==17?(byte)3:to,target);if(row==null)return MoveFail("medal target/source invalid");ApplyTicketRow(s,row);
  ushort dst=target;if(target==ushort.MaxValue)dst=to==3||to==17?(ushort)32:(ushort)CharStore.GetMedals(row).First(i=>old.All(o=>o.Slot!=i.Slot)).Slot;
  return new MoveOutcome(true,"",item,1,dst,false,from!=38||to!=38,new());
 }
 private async Task HandleMedalGemAsync(Stream stream,GameSession s,ushort op,byte[] body){
  var row=CurrentPlayer(s)&&s.Phase=="Town"&&body.Length==11?_store.AttachGem(s.Selected,BitConverter.ToUInt32(body,0),BitConverter.ToUInt16(body,4),BitConverter.ToUInt32(body,6),body[10]):null;
  if(row==null)
  {
   await SendAsync(stream,s,1,op,Packets.Fail(1),"medal-gem-rejected");
   if(CurrentPlayer(s))await ActivityFeedbackAsync(stream,s,"守护珠未消耗。请检查已佩戴的勋章、孔位及重复属性。");
   return;
  }
  ApplyTicketRow(s,row);
  await SendAsync(stream,s,0,13,MedalInventory(row),"medal-gem-bag13");
  await SendAsync(stream,s,0,14,Packets.WornUpdate14(32,32,CharStore.GetEquipment(row).First(e=>e.EquipSlot==32).ItemId),"medal-gem-worn14");
  await SendAsync(stream,s,0,2,TownUserInfo549For(s),"medal-gem-actor2");
  await SendAsync(stream,s,1,op,new byte[]{1},"medal-gem-success");
  await ActivityFeedbackAsync(stream,s,$"守护珠已镶嵌到当前勋章的第 {body[10]+1} 孔。");
 }
 private async Task HandleDaphneBuyAsync(Stream stream,GameSession s,byte[] body){
  var before=s.Selected;CharStore.NpcBuyResult? result=null;
  ForestFestival.Offer forest=null;
  string purchaseFailure="",miangReceipt="",landReceipt="",portReceipt="";
  bool elderShop=false;
  if(body.Length==17 && body[16]==0 && BitConverter.ToUInt32(body,0)==3242 &&
     BitConverter.ToUInt32(body,8)==35 && BitConverter.ToUInt32(body,12)==26)
  {
      if (AtKlonter(s,before)) result=_store.BuyKlonterCrystal(before,BitConverter.ToUInt32(body,4));
      if (result==null)
          purchaseFailure="请到克伦特处兑换，每个矛盾的结晶体需要1000个无色小晶块。请检查背包空间和道具锁，材料未扣除。";
  }
  else if(body.Length==17 && body[16]==0 && AeternaCN.PortShop(BitConverter.ToUInt32(body,8)))
  {
      result=BuyExpeditionPort(s,body,out var detail);
      if(result==null) purchaseFailure=detail;
      else portReceipt=detail;
  }
  else if(body.Length==17 && body[16]==0 && LostLandCN.Shop(BitConverter.ToUInt32(body,8)))
  {
      uint item=BitConverter.ToUInt32(body,0),qty=BitConverter.ToUInt32(body,4),shop=BitConverter.ToUInt32(body,8),npc=BitConverter.ToUInt32(body,12);
      if(!AtLandShop(s,shop,npc))
          purchaseFailure="请在对应的商人处兑换，未扣材料。";
      else if(shop==71 && item is 10003662 or 10003663)
          purchaseFailure="旧版祝福书的持续效果暂不可用，未扣押运证明。";
      else
      {
          result=_store.BuyLandOffer(before,shop,item,qty,out string detail);
          if(result==null) purchaseFailure=detail;
          else landReceipt=$"遗忘之地 · {detail} 已放入{RewardTab(result.Slot)}。";
      }
  }
  else if(CurrentPlayer(s)&&s.Phase=="Town"&&body.Length==17&&body[16]==0){
   uint item=BitConverter.ToUInt32(body,0),qty=BitConverter.ToUInt32(body,4),shop=BitConverter.ToUInt32(body,8),npc=BitConverter.ToUInt32(body,12);
   if (npc==20013 && shop==1208 && item is 10002616 or 10002610)
   {
       if (AtWeddingPriest(s)) result=_store.BuyWeddingItem(before,item,qty);
       if (result==null) purchaseFailure=item==10002616 ?
           "大司祭 · 每箱 10000 金币，请检查距离、金币和背包空位。未扣金币。" :
           "大司祭 · 每个心意娃娃需要 5 个未锁定的绝情娃娃，请检查距离和材料栏空位。未扣材料。";
   }
   else if (LevelShops.InForestShop(npc,shop) && ForestFestival.Find(item) is {} offer)
   {
       forest=offer;
       (result,purchaseFailure)=await BuyForestFestivalAsync(s,item,qty,offer);
   }
   else if (npc==WorldTreeStory.Elder && shop==400000232)
   {
       elderShop=true;
       result=await BuyElderAsync(s,item,qty);
       if(result==null) purchaseFailure=VisibleTogether(WorldTreeStory.PortalEvent)
           ? "伽拉德 · 请核对距离、世界树之叶、等级、限购次数和背包空间。"
           : "伽拉德 · 周年庆城镇与任务未开启，未扣材料。";
   }
   else if (npc==GatheringRonShop.Npc || shop==GatheringRonShop.Id)
   {
       // Stadium.map: Ron at (418,97); normal town vendor reach with the
       // original NPC's added 30 vertical pixels, not Stadium_Quest/Ron 92.
       if (npc==GatheringRonShop.Npc && shop==GatheringRonShop.Id &&
           s.Town==62 && s.Area==0 && s.SpecialRunKind==0 &&
           Math.Abs((long)s.X-418)<=180 && Math.Abs((long)s.Y-97)<=130)
           result=_store.BuyGatheringRonItem(before,item,qty);
   }
   else if (npc==RevelationShop.Npc || shop==RevelationShop.Id)
   {
       // chantri_main.map 566,150. The NPC adds 30 vertical pixels to its reach.
       if (npc==RevelationShop.Npc && shop==RevelationShop.Id &&
           s.Town==92 && s.Area==0 && Math.Abs((long)s.X-566)<=180 &&
           Math.Abs((long)s.Y-150)<=130)
           result=_store.BuyRevelationItem(before,item,qty,DateTimeOffset.UtcNow);
   }
   else if (npc==2 && shop==15 && CharStore.SeriaDanjinPrice(item)!=0)
   {
       if (s.Town==38 && s.Area==1 && CanUseDanjin(s)) result=_store.ConvertDanjin(before,item,qty);
       if (result==null) purchaseFailure=!Activities.Enabled(DanjinClassic.Event)
           ? "土罐活动当前未开启，未扣材料。"
           : $"兑换未成功。请在赛丽亚房间准备{DanjinRewardName((int)CharStore.SeriaDanjinPrice(item))} ×{qty}，检查道具锁和消耗品栏空间。";
   }
   else if (shop==400000109)
   {
       if (Activities.Enabled(2535))
           result=_store.BuyMiangShop(before,npc,shop,item,qty,DateTimeOffset.UtcNow);
       if (result==null)
           purchaseFailure=Activities.Enabled(2535)
               ? "未央商店兑换未成功。请核对商品、材料、等级、限购次数和背包空间。"
               : MiangClosedNotice;
       else if (MiangCatalog.Current.ShopOffersByKey.TryGetValue((400001145u,shop,item),out var purchase))
           miangReceipt=$"未央商店 · {purchase.DisplayName} ×{qty} 已放入{RewardTab(result.Slot)}。";
   }
   else if (LevelShops.Find(before,s.Town,s.Area,npc,shop,item) is {} listing &&
            (listing.Material!=0 || ModCatalog.Coin(item)!=null))
   {
       if (before.Level>=1 && !IsAnyRaidChannel(s) && s.SpecialRunKind==0 && s.SpecialRunPartyId==0)
           result=_store.BuyLevelItem(before,s.Town,s.Area,npc,shop,item,qty);
       if (result==null)
           purchaseFailure=listing.Material==0 ? "购买失败，请检查金币余额、购买数量和材料栏空位。" :
               listing.Cera>0 ? "兑换失败，请检查未锁定的兑换币、兑换数量和点券余额上限。" :
               "兑换失败，请检查未锁定的兑换币、兑换数量和消耗品栏空位。";
   }
   else result=_store.BuyMiangShop(before,npc,shop,item,qty,DateTimeOffset.UtcNow)
       ??_store.BuyLevelItem(before,s.Town,s.Area,npc,shop,item,qty);
  }
  if(result==null){
      await SendAsync(stream,s,1,21,new byte[]{0,4,0},"npc-buy-rejected21");
      if (purchaseFailure.Length!=0) await ActivityFeedbackAsync(stream,s,purchaseFailure);
      return;
  }
  ApplyTicketRow(s,result.Row);
  var ack=new List<byte>{1};
  Wire.PutU32(ack,(uint)CharStore.GetGold(result.Row));Wire.PutU32(ack,0);Wire.PutU32(ack,0);
  Wire.PutU32(ack,(uint)CharStore.GetCera(result.Row));
  ack.AddRange(Packets.UpdateItem14(result.Slot,result.Item,result.Count,
      CharStore.GetUnsealed(result.Row),CharStore.GetDurability(result.Row)).AsSpan(3).ToArray());
  ack.Add(0);
  await SendAsync(stream,s,1,21,ack.ToArray(),"npc-buy21");
  await SendCraftChangesAsync(stream,s,before);
  int ceraAdded=CharStore.GetCera(result.Row)-CharStore.GetCera(before);
  if(ceraAdded>0)
  {
      await SendAsync(stream,s,0,53,Packets.CeraWallet53(CharStore.GetCera(result.Row)),"mod-coin-cera53");
      await ActivityFeedbackAsync(stream,s,$"已兑换 {ceraAdded} 点券，余额 {CharStore.GetCera(result.Row)} 点券。");
  }
  if (elderShop)
  {
      if (s.AdventureOwner==result.Row.Id) await UpdateAdventureProgressAsync(stream,s);
      await PublishBagReceiptAsync(stream,s,"伽拉德 · 世界树之叶兑换",before,result.Row,item=>FestivalName(item));
  }
  if (result.Item is 10002616 or 10002610)
  {
      await PublishBagReceiptAsync(stream,s,"大司祭",before,result.Row,sku=>sku==10002616 ? "真爱考验箱" : "心意娃娃");
      if (s.AcceptedQuests.Contains(20738u))
          await SendAsync(stream,s,0,561,Packets.ActiveQuestList(QuestCatalog.EffectiveAccepted(result.Row,s.AcceptedQuests),result.Row),"wedding-shop561");
  }
  if (CharStore.SeriaDanjinPrice((uint)result.Item)!=0)
      await PublishBagReceiptAsync(stream,s,"赛丽亚 · 土罐兑换",before,result.Row,DanjinRewardName);
  if(landReceipt.Length!=0) await ActivityFeedbackAsync(stream,s,landReceipt);
  if(portReceipt.Length!=0)
  {
      await ActivityFeedbackAsync(stream,s,"永恒大陆 · "+portReceipt);
      if(_store.ExpeditionProfile(result.Row) is {} profile)
          await PublishExpeditionBooksAsync(stream,s,profile);
  }
  if (forest!=null)
  {
      await UpdateAdventureProgressAsync(stream,s);
      await ActivityFeedbackAsync(stream,s,$"森中仙灵 · {forest.Name} ×{BitConverter.ToUInt32(body,4)} 已放入背包。");
  }
  if (miangReceipt.Length!=0)
  {
      await UpdateAdventureProgressAsync(stream,s);
      await ActivityFeedbackAsync(stream,s,miangReceipt);
  }
  if(JadeInventory.IsCompass(result.Item))await SendCompassesAsync(stream,s);
  else if(JadeInventory.IsJade(result.Item))await SendJadesAsync(stream,s);
  await SendAsync(stream,s,0,14,Packets.GoldWallet14((uint)CharStore.GetGold(result.Row)),"npc-gold14");
  if(s.AcceptedQuests.Any(q=>NpcQuests.Handles(q) || QuestCollectionDrops.Handles(q)))
   await SendAsync(stream,s,0,561,Packets.ActiveQuestList(
       QuestCatalog.EffectiveAccepted(result.Row,s.AcceptedQuests),result.Row),"npc-purchase-progress561");
 }
 private async Task HandleEquipmentEmblemAsync(Stream stream,GameSession s,ushort op,byte[] body){
  CharRow row=null;var before=s.Selected;
  if(CurrentPlayer(s)&&s.Phase=="Town"){
   if(op==908 && body.Length==8 && SupplySlotAvailable(s,BitConverter.ToUInt16(body,6)))
    row=_store.EquipmentSockets(before,BitConverter.ToUInt16(body,0),BitConverter.ToUInt32(body,2),BitConverter.ToUInt16(body,6),null);
   else if(op==907 && body.Length>=7 && body[6] is 1 or 2 && body.Length==7+7*body[6])
   {
    var entries=new List<(ushort Slot,uint Item,byte Socket)>();
    for(int i=0;i<body[6];i++)
    {
     int at=7+7*i;
     entries.Add((BitConverter.ToUInt16(body,at),BitConverter.ToUInt32(body,at+2),body[at+6]));
    }
    if(entries.All(e=>SupplyAvailable(s,e.Item)))
     row=_store.EquipmentSockets(before,BitConverter.ToUInt16(body,0),BitConverter.ToUInt32(body,2),0,entries.ToArray());
   }
  }
  if(row==null)
  {
   await SendAsync(stream,s,1,op,Packets.Fail(1),"equipment-emblem-rejected");
   if(CurrentPlayer(s))await ActivityFeedbackAsync(stream,s,op==908
    ? "开启失败，未扣装置。请查看装备部位、品级、已有镶嵌栏和锁定状态。"
    : "镶嵌失败，未扣徽章。请检查孔位、颜色、重复镶嵌、活动开关及可用数量。");
   return;
  }
  ApplyTicketRow(s,row);
  var response=new List<byte>{1};
  if(op==908)
  {
   // C908 2FFEBc0 consumes one tool locally. Send final N14 values afterwards.
   Wire.PutU16(response,BitConverter.ToUInt16(body,0));
   Wire.PutU16(response,BitConverter.ToUInt16(body,6));
  }
  else
  {
   // C907 302CF50: distinct source slots with the absolute amount left.
   var sources=Enumerable.Range(0,body[6]).Select(i=>BitConverter.ToUInt16(body,7+7*i)).Distinct().ToArray();
   var bag=CharStore.GetInventory(row);
   response.Add((byte)sources.Length);
   foreach(var source in sources)
   {
    Wire.PutU16(response,source);
    Wire.PutU32(response,(uint)bag.FirstOrDefault(b=>b.Slot==source).Count);
   }
  }
  await SendAsync(stream,s,1,op,response.ToArray(),"equipment-emblem-success");
  await SendCraftChangesAsync(stream,s,before);
  await ActivityFeedbackAsync(stream,s,op==908?"已在背包装备上开启镶嵌栏。":$"已镶嵌 {body[6]} 枚徽章，请查看背包装备。");
 }
}
