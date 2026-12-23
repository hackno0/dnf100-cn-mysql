using System;using System.IO;using System.Linq;using System.Collections.Generic;using System.Threading.Tasks;
namespace FreshRoot;
// fix-card-shared-round: 翻牌是全队共享一套牌，不是每人各翻各的。
// 一个队伍共用一个 SettlementCardRound（成员、每人奖励、谁翻了哪张、截止时间）。
// 某人翻了一张牌（手动 op71 / 超时自动翻 / 离开结算时补翻），都要立刻把“谁翻了哪张”
// 发给全队其他人（op71 SendCardOwnersAsync），让他们的界面当时就更新，不是等到最后汇总。
public sealed class SettlementCardRound {
 public readonly GameSession[] Members;
 public readonly Dictionary<int,uint> Rewards;
 internal readonly Dictionary<int,uint> DaybreakCounts = new();
 internal readonly Dictionary<int,uint> HopeCounts = new();
 // Capture eligibility before the next selection can replace the dungeon id.
 internal readonly HashSet<int> FieldCardMail = new();
 internal readonly HashSet<int> PublishedRaidLoot = new();
 public readonly Dictionary<int,uint> Gold;
 public const int PaidCost=4000;
 public readonly Dictionary<int,uint> PaidRewards;
 public readonly Dictionary<int,int> FreeOwners=new(),PaidOwners=new();
 public readonly Dictionary<GameSession,HashSet<int>> PublishedFree=new(),PublishedPaid=new();
 public DateTimeOffset Deadline;
 public SettlementCardRound(GameSession[] members){Members=members;PaidRewards=members.Select((p,i)=>(i,Item:DungeonRewards.Card(p.Selected.Level))).ToDictionary(x=>x.i,x=>x.Item);Gold=members.Select((p,i)=>(i,Amount:(uint)Random.Shared.Next(Math.Max(1,p.Selected.Level)*170,Math.Max(1,p.Selected.Level)*230+1))).ToDictionary(x=>x.i,x=>x.Amount);Rewards=members.Select((p,i)=>(i,p.CardEquipment)).ToDictionary(x=>x.i,x=>x.CardEquipment);}
}
public sealed partial class GameServer {
 private static bool NoOrdinaryCard(GameSession s) => s.MiangRun!=null || s.SpecialRunKind==6 ||
     StoryEntry.NoResultCard(s.DungeonId) ||
     s.SpecialRunKind==7 && !ExileRun.Final(s.DungeonId);
 // All fifteen normal, guide and solo Exile scripts say [gold card use] 0.
 private static bool NoPaidCard(GameSession s) => s.SpecialRunKind==7 || NoOrdinaryCard(s) || StoryEntry.AeternaNormalBoss(s.DungeonId) ||
     s.DungeonId is 100000325u or EnlightenmentScene.Dungeon ||
     s.SpecialRunKind==11 && BlackCrowRun.IsChargedDungeon(s.DungeonId);
 private void EnsureCardRound(GameSession s){
  if(s.CardRound!=null)return;
  var members=CardMembers(s);
  foreach(var p in members)if((_store.PostgresUp || !DaybreakCard.OnRoute(p)) && p.MiangRun==null && p.DungeonId!=CharStore.HopeDungeon && p.CardEquipment==0 && !(p.SpecialRunKind==5 && EvildomRun.Final(p.DungeonId)) && p.SpecialRunKind is not (6 or 7 or 8 or 9 or 10 or 11 or 12)&&!CosmoFiendWarRun.IsNormalSpaceMap(p.DungeonId))p.CardEquipment=DungeonRewards.Card(p.Selected.Level);
  var round=new SettlementCardRound(members);
  for(int i=0;i<members.Length;i++){
   var p=members[i];
   if(!_store.PostgresUp && DaybreakCard.OnRoute(p)) DaybreakCard.Prepare(round,i);
   else if(NoOrdinaryCard(p)){
    // These maps explicitly disable the clear reward and the gold card.
    round.Gold[i]=round.PaidRewards[i]=round.Rewards[i]=p.CardEquipment=0;
   }
   if(p.SpecialRunKind==0 && (StormLane.Is(p.DungeonId) || PalaceAndMines.Is(p.DungeonId)) &&
      p.CardEquipment!=0 && DungeonRewards.OrdinaryCardItem(p.CardEquipment))
      round.FieldCardMail.Add(i);
   if(NoPaidCard(p))round.PaidRewards[i]=0;
   p.CardRound=round;
  }
 }
 private async Task ReviveClearedPartyAsync(GameSession s){
  if(!s.SettlementStarted)return;
  foreach(var member in CardMembers(s).Where(p=>p.PlayerDead&&p.CardRound==s.CardRound&&MiangRunState.SameCell(s,p)&&p.Phase=="Dungeon"&&p.MapId==s.MapId&&p.DungeonId==s.DungeonId)){
   member.PlayerDead=false;
   foreach(var viewer in CardMembers(s).Where(p=>p.Stream!=null&&p.Phase=="Dungeon"&&p.MapId==s.MapId))
    await SendToSessionAsync(viewer,0,32,PlayerLife32(member),"settlement-free-revive32");
   _log.Write($"DIAG settlement-free-revive char={member.Selected.Id} dungeon={s.DungeonId} coins=unchanged");
  }
 }

 private GameSession[] CardMembers(GameSession s){
  if(s.CardRound!=null)return s.CardRound.Members;
  if(s.MiangRun!=null && s.PartyId!=0){
   var members=SpecialMembers(s).Where(p=>MiangRunState.SameCell(s,p)).ToArray();
   return members.Contains(s)?members:new[]{s};
  }
  if(s.PartyId!=0){var members=SpecialMembers(s);if(members.Length>0&&members.All(p=>p.Phase is "Dungeon" or "DungeonSelect"&&p.DungeonId==s.DungeonId&&p.MapId==s.MapId))return members;}
  return new[]{s};
 }
 private int CardMemberSlot(GameSession s)=>Array.IndexOf(CardMembers(s),s);
 private byte[] BuildCardLayout(GameSession s){var party=CardMembers(s);var b=new List<byte>{1};for(int i=0;i<8;i++)Wire.PutU16(b,i<party.Length?(ushort)CharStore.GetFatigue(party[i].Selected):ushort.MaxValue);return b.ToArray();}
 private byte[] BuildCardOwners(GameSession s)=>EncodeCardOwners(s,null);
 private byte[] EncodeCardOwners(GameSession s,GameSession? viewer){
  var party=CardMembers(s);var b=new List<byte>{1};
  for(int card=0;card<8;card++){
   int free=s.CardRound?.FreeOwners.GetValueOrDefault(card,-1)??Array.FindIndex(party,p=>p.FreeCardClaimed&&p.FreeCardIndex==card);
   int paid=s.CardRound?.PaidOwners.GetValueOrDefault(card,-1)??Array.FindIndex(party,p=>p.PaidCardRevealed&&p.PaidCardIndex==card);
   // FF means no new selection. Repeating an owner restarts native animations.
   if(viewer!=null&&s.CardRound!=null){
    if(s.CardRound.PublishedFree.TryGetValue(viewer,out var pf)&&pf.Contains(card))free=-1;
    if(s.CardRound.PublishedPaid.TryGetValue(viewer,out var pp)&&pp.Contains(card))paid=-1;
   }
   b.Add(free<0?(byte)255:(byte)free);b.Add(paid<0?(byte)255:(byte)paid);
   // Native kind-3 uses the same gold-first reward layout as N35.
   b.Add(paid<0?(byte)0:(byte)2);
   if(paid>=0){Wire.PutU32(b,0);Wire.PutU32(b,0);Wire.PutU32(b,s.CardRound!.PaidRewards[paid]);Wire.PutU32(b,1);}
   b.Add(0);
  }return b.ToArray();
 }
 private async Task SendCardOwnersAsync(Stream stream,GameSession s){
  var round=s.CardRound;if(round==null)return;
  foreach(var viewer in CardMembers(s).Where(p=>p.CardLayoutReady&&p.Phase=="Dungeon"&&p.CardRound==round)){
   if(!round.PublishedFree.TryGetValue(viewer,out var free))round.PublishedFree[viewer]=free=new();
   if(!round.PublishedPaid.TryGetValue(viewer,out var paid))round.PublishedPaid[viewer]=paid=new();
   if(viewer!=s&&round.FreeOwners.Keys.All(free.Contains)&&round.PaidOwners.Keys.All(paid.Contains))continue;
   await SendAsync(viewer.Stream,viewer,1,71,EncodeCardOwners(s,viewer),"settle-party-card71");
   free.UnionWith(round.FreeOwners.Keys);paid.UnionWith(round.PaidOwners.Keys);
  }
 }
 // 02FE4350..02FE44B3 不分成功失败，固定遍历八个牌位。FF 表示没有新选牌人。
 private static byte[] CardRejection(byte error){
  var reply=new List<byte>(Packets.Fail(error));
  for(int i=0;i<8;i++)reply.AddRange([255,255,0,0]);
  return reply.ToArray();
 }
 private async Task SelectSettlementCardAsync(Stream stream,GameSession s,byte[] body){
  if(!s.CardLayoutReady||!s.SettlementPublished||s.Phase!="Dungeon"||!CurrentPlayer(s)){
   await SendAsync(stream,s,1,71,CardRejection(20),"card-inactive71");return;
  }
  bool shape=body.Length==1&&body[0]<4||body.Length==2&&body[0]<=1&&body[1]<4;
  if(!shape){await SendAsync(stream,s,1,71,CardRejection(20),"card-invalid71");return;}
  EnsureCardRound(s);
  bool paid=body.Length==2&&body[0]==1;int card=body[^1];
  if(paid){if(!await ClaimPaidCardAsync(stream,s,card)){await SendAsync(stream,s,1,71,CardRejection(22),"card-paid-unavailable71");return;}}
  else if(!await ClaimFreeCardAsync(stream,s,"manual",card)){await SendAsync(stream,s,1,71,CardRejection(22),"card-unavailable71");return;}
  await SendCardOwnersAsync(stream,s);
 }
 private async Task<bool> ClaimPaidCardAsync(Stream stream,GameSession s,int card){
  if(NoPaidCard(s))return false;
  if(s.PaidCardRevealed)return s.PaidCardIndex==card;
  if(!s.Authed||s.CardRound==null||s.CardRound.PaidOwners.ContainsKey(card))return false;
  int slot=CardMemberSlot(s);uint reward=s.CardRound.PaidRewards[slot];
  var before=CharStore.GetInventory(s.Selected);
  var row=_store.GrantDungeonLoot(s.Selected,$"paid-card:{s.DungeonEnteredAt.UtcTicks}",new List<(long,long)>{(reward,1)},goldCost:SettlementCardRound.PaidCost);
  if(row==null || ReferenceEquals(row,s.Selected))return false;
  ApplyTicketRow(s,row);s.PaidCardIndex=card;s.PaidCardRevealed=true;s.CardRound.PaidOwners[card]=slot;
  var item=CharStore.GetInventory(row).First(i=>i.ItemId==reward&&!before.Contains(i));
  await SendAsync(stream,s,0,14,Packets.UpdateItem14(item.Slot,item.ItemId,item.Count,CharStore.GetUnsealed(row),CharStore.GetDurability(row)),"settle-paid-reward14");
  await SendAsync(stream,s,0,14,Packets.GoldWallet14((uint)CharStore.GetGold(row)),"settle-paid-cost14");
  if(_store.PostgresUp)await BattlePassFactAsync(stream,s,22,1,1);
  _log.Write($"DIAG paid-card-claimed char={row.Id} card={card} item={reward} cost={SettlementCardRound.PaidCost}");return true;
 }
 private static int PickRandomFreeCard(SettlementCardRound round){
  var available=Enumerable.Range(0,4).Where(i=>!round.FreeOwners.ContainsKey(i)).ToArray();
  return available.Length==0?-1:available[Random.Shared.Next(available.Length)];
 }
 private async Task<bool> ClaimFreeCardAsync(Stream stream,GameSession s,string reason,int requested=-1,bool nativeRaid=false){
  if(s.FreeCardClaimed){
   // Dedicated rewards can be granted before card selection (Oculus/Wisdom).
   // Reveal them once without granting again or moving an already chosen card.
   if(s.FreeCardIndex>=0)return requested<0||requested==s.FreeCardIndex;
   EnsureCardRound(s);
   int reveal=requested<0?PickRandomFreeCard(s.CardRound):requested;
   if(reveal<0||reveal>3||s.CardRound.FreeOwners.ContainsKey(reveal))return false;
   var goldRow=CharStore.RaidCardSaved(s.Selected,s.DungeonEnteredAt,paid:true)
      ? s.Selected : _store.GrantDungeonLoot(s.Selected,$"card:{s.DungeonEnteredAt.UtcTicks}",new List<(long,long)>(),checked((int)s.CardRound.Gold[CardMemberSlot(s)]));
   if(goldRow==null)return false;ApplyTicketRow(s,goldRow);await SendAsync(stream,s,0,14,Packets.GoldWallet14((uint)CharStore.GetGold(goldRow)),"settle-card-gold14");
   s.FreeCardIndex=reveal;s.CardRound.FreeOwners[reveal]=CardMemberSlot(s);s.AutoCardDue=default;
   return true;
  }
  if(!s.Authed||s.Phase!="Dungeon"||!s.SettlementPublished||(!s.CardLayoutReady && !(nativeRaid && ModernFlipReady(s)))||s.Selected==null||s.Account!=s.Selected.AccountId||(s.CardEquipment==0&&s.EvildomRewards.Length==0&&s.ExileRewards.Length==0&&s.BlackCrowRewards.Length==0&&s.SiroccoRewards.Length==0&&s.OzmaRewards.Length==0&&s.PreyRewards.Length==0&&s.CosmoFiendRewards.Length==0))return false;
  EnsureCardRound(s);var used=s.CardRound!.FreeOwners.Keys.ToHashSet();
  int card=requested<0?PickRandomFreeCard(s.CardRound!):requested;
  if(card<0||card>3||used.Contains(card))return false;
  // During C16 the selected dungeon may already have changed. Use the frozen round.
  int member=CardMemberSlot(s);
  bool daybreak=s.CardRound.DaybreakCounts.TryGetValue(member,out uint quantity);
  bool hope=s.CardRound.HopeCounts.TryGetValue(member,out uint fragments);
  if((daybreak && (hope || !DaybreakCard.Valid(s.CardEquipment,quantity))) ||
     (hope && !OperationHope.IsFragmentReward(s.CardEquipment,fragments)))return false;
  uint freeCount=hope?fragments:daybreak?quantity:1u;
  var grantList=daybreak || hope?new List<(long,long)>{(s.CardEquipment,freeCount)}:
    s.EvildomRewards.Length>0?s.EvildomRewards.Select(r=>((long)r.Item,(long)r.Count)).ToList():
    s.ExileRewards.Length>0?s.ExileRewards.Select(r=>((long)r.Item,(long)r.Count)).ToList():s.BlackCrowRewards.Length>0?s.BlackCrowRewards.Select(r=>((long)r.Item,(long)r.Count)).ToList():s.SiroccoRewards.Length>0?s.SiroccoRewards.Select(r=>((long)r.Item,(long)r.Count)).ToList():s.OzmaRewards.Length>0?s.OzmaRewards.Select(r=>((long)r.Item,(long)r.Count)).ToList():s.PreyRewards.Length>0?s.PreyRewards.Select(r=>((long)r.Item,(long)r.Count)).ToList():s.CosmoFiendRewards.Length>0?s.CosmoFiendRewards.Select(r=>((long)r.Item,(long)r.Count)).ToList():new List<(long,long)>{(s.CardEquipment,1)};
  var before=CharStore.GetInventory(s.Selected);
  // During C16 the next map's kind can already be selected. The pending
  // card still belongs to the old entry and must use its original receipt.
  bool raidCard=s.BlackCrowRewards.Length!=0 || s.EvildomRewards.Length!=0 || s.ExileRewards.Length!=0 || s.SiroccoRewards.Length!=0 || s.OzmaRewards.Length!=0 ||
      (s.PreyRewards.Length!=0 || s.CosmoFiendRewards.Length!=0) &&
      (CharStore.RaidCardSaved(s.Selected,s.DungeonEnteredAt) ||
       CharStore.RaidCardSaved(s.Selected,s.DungeonEnteredAt,paid:true));
  string receipt=raidCard?CharStore.RaidCardKey(s.DungeonEnteredAt):$"card:{s.DungeonEnteredAt.UtcTicks}";
  int gold=checked((int)s.CardRound.Gold[CardMemberSlot(s)]);
  var original=s.Selected;
  var privilege=raidCard ? CharStore.PendingPrivilege(original,receipt) : CharStore.HopePrivilege(original,receipt);
  var row=_store.GrantDungeonLoot(s.Selected,receipt,grantList,gold);
  bool fieldCard=s.CardRound.FieldCardMail.Contains(member) &&
      s.CardRound.Rewards.TryGetValue(member,out uint frozen) && frozen==s.CardEquipment;
  if(row==null && !raidCard && (daybreak || hope || fieldCard || LukeNormal.OnRoute(s) || s.DungeonId==CharStore.HopeDungeon || IsStoryDropRoom(s)) && s.CardEquipment!=0 &&
     grantList.Count==1 && grantList[0]==((long)s.CardEquipment,(long)freeCount))
      row=_store.ReserveStoryCardMail(s.Selected,receipt,s.CardEquipment,gold,freeCount);
  if(row==null){s.AutoCardDue=DateTimeOffset.UtcNow.AddSeconds(5);_log.Write($"DIAG card-claim-deferred char={s.Selected.Id} reason=inventory-full");return false;}
  ApplyTicketRow(s,row);s.FreeCardIndex=card;s.FreeCardClaimed=true;s.AutoCardDue=default;s.CardRound!.FreeOwners[card]=CardMemberSlot(s);
  if (raidCard || s.DungeonId==CharStore.HopeDungeon)
      await RecordWeeklyActionAsync(s,WeekEvent.Receipt);
  await DeliverStoryCardMailAsync(s);
  if(s.EvildomRewards.Any(p=>CharStore.IsRune(p.Item)||CharStore.IsTalisman(p.Item)))
   await SendAsync(stream,s,0,13,TalismanInventory(row),"evildom-free-stones46");
  var afterInv=CharStore.GetInventory(row);
  foreach(var changed in afterInv.Where(i=>!before.Contains(i)))
   await SendAsync(stream,s,0,14,Packets.UpdateItem14(changed.Slot,changed.ItemId,changed.Count,CharStore.GetUnsealed(row),CharStore.GetDurability(row)),"settle-free-reward14");
  await PrivilegeRewardNoticeAsync(stream,s,privilege,original,row);
  await SendAsync(stream,s,0,14,Packets.GoldWallet14((uint)CharStore.GetGold(row)),"settle-card-gold14");
  if(raidCard || grantList.Any(p=>p.Item1==CharStore.SongId))
   await SyncRaidSongsAsync(stream,s);
  if(raidCard && ModernFlipReady(s))await PublishModernFlipAsync(stream,s);
  _log.Write($"DIAG card-claimed char={row.Id} slot={CardMemberSlot(s)} card={card} items={grantList.Count} reason={reason}");return true;
 }
 private async Task MaybeAutomaticCardAsync(Stream stream,GameSession s,DateTimeOffset now){
  // Idle socket ticks must use the same serialization as incoming card requests.
  bool owns=!_testCommandContext.Value;
  if(owns){await _testCommandGate.WaitAsync();_testCommandContext.Value=true;}
  try{await AutomaticCardsCoreAsync(stream,s,now);}
  finally{if(owns){_testCommandContext.Value=false;_testCommandGate.Release();}}
 }
 private async Task AutomaticCardsCoreAsync(Stream stream,GameSession s,DateTimeOffset now){
  if(s.Expedition!=null || s.ExpeditionView!=null) await ExpeditionClockAsync(stream,s);
  if(s.Land!=null){await LandClockAsync(stream,s);return;}
  if(s.SoulRush!=null){await SoulRushClockAsync(stream,s);return;}
  var due=s.CardRound?.Deadline??s.AutoCardDue;
  if(due==default||now<due||s.Phase!="Dungeon"||!s.SettlementPublished||!s.CardLayoutReady)return;
  bool changed=false;var round=s.CardRound;
  foreach(var member in CardMembers(s)){
   if(member.CardRound!=round||member.FreeCardIndex>=0||!member.CardLayoutReady||member.AutoCardDue==default||now<member.AutoCardDue||member.Phase!="Dungeon")continue;
   changed|=await ClaimFreeCardAsync(member.Stream,member,"timeout");
  }
  if(changed)await SendCardOwnersAsync(stream,s);
 }
 // fix-card-autoflip-exit: 离开结算界面（op42 回城，或 op16 进新图）时，没翻的免费牌不能丢。
 // 10 秒超时自动翻只在玩家一直停在结算界面时才生效；玩家一回城，Phase 变成 Town，
 // 超时自动翻的守卫（Phase=="Dungeon"）就再也不会触发，免费牌就丢了。
 // 所以在结算状态被清掉之前先补翻。只翻未翻的牌（FreeCardClaimed 的 ClaimFreeCardAsync
 // 自己会跳过），奖励走现有翻牌逻辑，翻完立刻把“谁翻了哪张”同步给全队（op71）。
 private async Task ClaimFreeCardOnExitAsync(Stream stream,GameSession s,string reason){
  if(s.FreeCardIndex>=0||!s.SettlementPublished||s.Phase!="Dungeon"||s.Selected==null||(s.CardEquipment==0&&s.EvildomRewards.Length==0&&s.ExileRewards.Length==0&&s.BlackCrowRewards.Length==0&&s.SiroccoRewards.Length==0&&s.OzmaRewards.Length==0&&s.PreyRewards.Length==0&&s.CosmoFiendRewards.Length==0))return;
  s.CardLayoutReady=true;
  if(await ClaimFreeCardAsync(stream,s,reason))await SendCardOwnersAsync(stream,s);
 }
}
