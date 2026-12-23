using System;using System.IO;using System.Linq;using System.Collections.Generic;using System.Threading.Tasks;
namespace FreshRoot;
public sealed record DungeonGroundDrop(uint Key,ushort Scene,long Item,long Count,uint Map,bool Picked=false,int Slot=-1,byte[]? Raw=null)
{
 internal (int Owner,long Run,uint Dungeon,int Room)? CoinSource { get;init; }
}
public static partial class Packets {
 public static byte[] GroundDeath(ushort actor,ushort owner,IEnumerable<DungeonGroundDrop> drops){var rows=drops.ToArray();var b=new List<byte>();Wire.PutU16(b,actor);Wire.PutU16(b,(ushort)rows.Length);foreach(var d in rows){Wire.PutU32(b,d.Key);byte[] row;if(d.Raw!=null&&d.Raw.Length==153){row=(byte[])d.Raw.Clone();BitConverter.GetBytes(d.Scene).CopyTo(row,0);}else{row=new byte[153];BitConverter.GetBytes(d.Scene).CopyTo(row,0);BitConverter.GetBytes((uint)d.Item).CopyTo(row,2);BitConverter.GetBytes((uint)d.Count).CopyTo(row,6);BitConverter.GetBytes((ushort)RepairCatalog.MaxDurability((int)d.Item)).CopyTo(row,11);}b.AddRange(row);Wire.PutU16(b,ushort.MaxValue);Wire.PutU16(b,owner);}b.AddRange(new byte[]{0,0,255,0,0});return b.ToArray();}
 public static byte[] GroundPicked(DungeonGroundDrop d,ushort owner,int slot){var b=new List<byte>();Wire.PutU32(b,d.Key);Wire.PutU16(b,owner);b.AddRange(new byte[8]);Wire.PutU16(b,owner);Wire.PutU16(b,(ushort)slot);b.Add(0);return b.ToArray();}
}
public sealed partial class GameServer {
 private async Task<bool> GrantWisdomLootAsync(Stream stream,GameSession s,uint actor){
  if(s.DungeonId!=100000151u||actor>ushort.MaxValue||Packets.WisdomPhase(s.MapId,(ushort)actor)!=8)return true;if(s.WisdomLootGranted)return true;
  if(!s.KilledByMap.TryGetValue(s.MapId,out var killed)||Packets.ClearedEnemyCount(s.MapId,killed)<Packets.RoomMonsterCount(s.MapId))return false;
  s.WisdomLootPlan??=(s.WisdomRewardPlan??=DungeonRewards.PrepareWisdom(s.DungeonDifficulty)).Rewards;ushort scene=500;foreach(var item in s.WisdomLootPlan){uint key=(uint)(10000+scene);s.GroundDrops[key]=new(key,scene++,item.Item,item.Count,s.MapId);}s.WisdomLootGranted=true;
  await SendAsync(stream,s,0,38,Packets.GroundDeath((ushort)actor,0,s.GroundDrops.Values.Where(d=>d.Map==s.MapId&&!d.Picked)),"wisdom-ground38");return true;
 }
 private async Task<bool> HandleDungeonPickupAsync(Stream stream,GameSession s,byte[] body){
  if ((s.Altar!=null || s.SoulTournament is {PublicMatch:true}) &&
      await HandleTrialPickupAsync(stream,s,body)) return true;
  if(await PickModCoinAsync(stream,s,body)) return true;
  if(body.Length<4)return s.MiangRun!=null || IsStoryDropRoom(s)||WatcherDungeons.Handles(s.DungeonId)||Sanctuary.Handles(s.DungeonId)||StormLane.Is(s.DungeonId);if(!s.GroundDrops.TryGetValue(BitConverter.ToUInt32(body,0),out var drop)){if(s.MiangRun==null && !IsStoryDropRoom(s) && !WatcherDungeons.Handles(s.DungeonId) && s.DungeonId!=100000151u && !Sanctuary.Handles(s.DungeonId) && !StormLane.Is(s.DungeonId))return false;await SendAsync(stream,s,1,43,Packets.Fail(22),"ground-unknown43");return true;}
  if(s.Phase!="Dungeon"||s.Selected==null||s.Account!=s.Selected.AccountId||drop.Map!=s.MapId)return true;
  if(drop.Item==JewelPouch && !drop.Picked && (!CurrentPlayer(s) ||
     drop.Count!=1 || !VisibleTogether(4181))){
   await SendAsync(stream,s,1,43,Packets.Fail(22),"jewel-pouch-expired43");return true;
  }
  if(drop.Item==GoldenDust.Sand){
   await PickDustAsync(stream,s,drop);return true;
  }
  if(drop.Item==JarPiece03){
   await PickBrokenJar03Async(stream,s,drop);return true;
  }
  if(drop.Item==KnightFragment03 && !ValidKnightDrop03(s,drop)){
   await SendAsync(stream,s,1,43,Packets.Fail(22),"knight-expired43");return true;
  }
  if(Sanctuary.Handles(s.DungeonId) || s.SanctuaryRun!=null){
   await PickSanctuaryAsync(stream,s,drop);return true;
  }
  if(s.MiangRun is {} palace && (!CurrentPlayer(s) || !palace.Active(s) ||
     !palace.DropRoom.TryGetValue(drop.Key,out int room) || room!=s.Room)){
   await SendAsync(stream,s,1,43,Packets.Fail(22),"miang-other-room43");return true;
  }
  if(drop.Item==0){
   if(!drop.Picked){
    int goldBefore=CharStore.GetGold(s.Selected);
    var credited=_store.GrantDungeonLoot(s.Selected,$"pickup:{s.DungeonEnteredAt.UtcTicks}:{drop.Key}",new List<(long,long)>(),gold:checked((int)drop.Count));
    if(credited==null){await SendAsync(stream,s,1,43,Packets.Fail(22),"ground-gold-fail43");return true;}
    ApplyTicketRow(s,credited);
    s.GroundDrops[drop.Key]=drop with{Picked=true};
    if (drop.Count>0 && CharStore.GetGold(credited)>goldBefore)
        await UpdateJourneyAsync(s,JourneyFact.Pickup,item:0);
   }
   await SendAsync(stream,s,1,43,new byte[]{1},"ground-gold43");
   await SendAsync(stream,s,0,39,Packets.PickupGoldResult39(drop.Key,(ushort)s.Selected.Id,(uint)drop.Count),"ground-gold39");
   await SendAsync(stream,s,0,14,Packets.GoldWallet14((uint)CharStore.GetGold(s.Selected)),"ground-gold14");
   return true;
  }
  if(!drop.Picked){
   if(s.MiangRun!=null && (JadeInventory.IsJade(drop.Item)||JadeInventory.IsCompass(drop.Item))){
    var saved=_store.PickMiangDrop(s,drop);
    if(saved.Row==null){
     await SendAsync(stream,s,1,43,Packets.Fail(22),"miang-pick-deferred43");
     bool compassDrop=JadeInventory.IsCompass(drop.Item);
     bool full=compassDrop ? JadeInventory.FreeCompassSlot(s.Selected)<0 : JadeInventory.FreeSlot(s.Selected)<0;
     await ActivityFeedbackAsync(stream,s,full
        ? (compassDrop ? "未央幻境 · 司南栏已满，请腾出一格后再拾取。" : "未央幻境 · 辟邪玉和玉荣栏已满，请腾出一格后再拾取。")
        : "未央幻境 · 物品尚未入账，请在当前房间重新拾取。");
     return true;
    }
    bool creditedNow=saved.Row!=s.Selected;
    ApplyTicketRow(s,saved.Row);
    s.GroundDrops[drop.Key]=drop=drop with{Picked=true,Slot=saved.Slot};
    if(JadeInventory.IsJade(drop.Item))await SendJadesAsync(stream,s);
    else await SendCompassesAsync(stream,s);
    if(creditedNow){
     string found=MiangCatalog.Current.FindCompass(drop.Item) is {} pickedCompass
        ? $"{pickedCompass.Floor} 阶司南 ×1 已存入司南栏"
        : (MiangCatalog.Current.FindOdd(drop.Item)?.Real==true ? "辟邪玉" : "玉荣")+" ×1 已存入专用栏";
     await ActivityTextAsync(stream,s,"未央幻境 · "+found+"。");
    }
   }else if(JadeInventory.IsJade(drop.Item)){
    var raw=drop.Raw??JadeInventory.Create(drop.Item,s.MiangRun?.Compass.Floor??1);
    int jslot=JadeInventory.FreeSlot(s.Selected);if(jslot<0){await SendAsync(stream,s,1,43,Packets.Fail(22),"ground-jade-full43");return true;}
    var jrow=_store.AddJadeItem(s.Account!,s.Selected.Id,drop.Item,raw);if(jrow==null){await SendAsync(stream,s,1,43,Packets.Fail(22),"ground-jade-fail43");return true;}
    ApplyTicketRow(s,jrow);drop=drop with{Picked=true,Slot=jslot};await SendJadesAsync(stream,s);
   }else if(JadeInventory.IsCompass(drop.Item)){
    var raw=drop.Raw??JadeInventory.CreateCompass(drop.Item);
    int cslot=JadeInventory.FreeCompassSlot(s.Selected);if(cslot<0){await SendAsync(stream,s,1,43,Packets.Fail(22),"ground-compass-full43");return true;}
    var crow=_store.AddCompassItem(s.Account!,s.Selected.Id,drop.Item,raw);if(crow==null){await SendAsync(stream,s,1,43,Packets.Fail(22),"ground-compass-fail43");return true;}
    ApplyTicketRow(s,crow);drop=drop with{Picked=true,Slot=cslot};await SendCompassesAsync(stream,s);
   }else{
    string pickupKey=$"pickup:{s.DungeonEnteredAt.UtcTicks}:{drop.Key}";
    if(SiroccoChallengeDungeons.IsChallengeDungeon(s.DungeonId))
    {
     if(!CurrentPlayer(s) || CharStore.ConquestPickupReceipt(s,drop,DateTimeOffset.UtcNow) is not {} receipt)
     {
      await SendAsync(stream,s,1,43,Packets.Fail(22),"conquest-pickup-rejected43");return true;
     }
     pickupKey=receipt;
    }
    var specialBefore=CharStore.GetTalismanItems(s.Selected);var before=CharStore.GetInventory(s.Selected);var row=_store.GrantDungeonLoot(s.Selected,pickupKey,new List<(long,long)>{(drop.Item,drop.Count)});if(row==null){await SendAsync(stream,s,1,43,Packets.Fail(22),"ground-full43");return true;}ApplyTicketRow(s,row);
    if(CharStore.IsRune(drop.Item)||CharStore.IsTalisman(drop.Item)){
     var next=CharStore.GetTalismanItems(row).FirstOrDefault(i=>i.Item==drop.Item&&specialBefore.All(old=>old.Slot!=i.Slot));
     if(next==null){await SendAsync(stream,s,1,43,Packets.Fail(22),"ground-stone-already-credited43");return true;}
     drop=drop with{Picked=true,Slot=next.Slot};
     await SendAsync(stream,s,0,13,TalismanInventory(row),"ground-rune-inventory46");
    }else{
     var granted=CharStore.GetInventory(row).Where(i=>i.ItemId==drop.Item&&!before.Contains(i)).ToArray();
     if(granted.Length==0){await SendAsync(stream,s,1,43,Packets.Fail(22),"ground-already-credited43");return true;}
     drop=drop with{Picked=true,Slot=granted[0].Slot};
     s.GroundDrops[drop.Key]=drop;
     await UpdateJourneyAsync(s,JourneyFact.Pickup,item:drop.Item);
     if (s.AcceptedQuests.Contains(6542u) && EquipmentMetadata.Rarity(drop.Item)==0 &&
         EquipmentMetadata.WornSlot(drop.Item) is >=11 and <=23 and not 17)
      await SendAsync(stream,s,0,561,Packets.ActiveQuestList(s.AcceptedQuests,s.Selected),"pickup-title561");
     foreach(var next in granted)await SendAsync(stream,s,0,14,Packets.UpdateItem14(next.Slot,next.ItemId,next.Count,CharStore.GetUnsealed(row),CharStore.GetDurability(row)),"ground-item14");
     if(s.Land!=null && ((drop.Item==10092844 && s.AcceptedQuests.Contains(13613u)) ||
        (LostLandCN.ForestElixir(drop.Item) && s.AcceptedQuests.Contains(13604u))))
      await SendAsync(stream,s,0,561,Packets.ActiveQuestList(QuestCatalog.EffectiveAccepted(row,s.AcceptedQuests),row),"land-material561");
    }
   }
   s.GroundDrops[drop.Key]=drop;}
  await SendAsync(stream,s,1,43,new byte[]{1},"ground-pick43");await SendAsync(stream,s,0,39,Packets.GroundPicked(drop,(ushort)s.Selected.Id,drop.Slot),"ground-remove39");return true;
 }
 // The native movie result grants the saved draw automatically. If any
 // tab is full the same receipt stays pending for town/login recovery.
 private async Task<CharRow> GrantOculusLootAsync(Stream stream,GameSession s)
 {
  var row=SaveRaidFlip(s,true);
  if(row==null)return null;
  s.FreeCardClaimed=true;
  if(s.OculusRewards.Length>0)
  {
   var before=CharStore.GetInventory(row);
   var items=s.OculusRewards.Select(p=>((long)p.Item,(long)p.Count)).ToList();
   var privilege=CharStore.PendingPrivilege(row,CharStore.RaidCardKey(s.DungeonEnteredAt));
   var loot=_store.GrantDungeonLoot(row,CharStore.RaidCardKey(s.DungeonEnteredAt),items,0);
   if(loot==null)
   {
    if(!CharStore.RaidCardSaved(row,s.DungeonEnteredAt))return null;
    _log.Write($"DIAG oculus-award-pending char={row.Id} dungeon={s.DungeonId}");
   }
   else
   {
    ApplyTicketRow(s,loot);
    row=loot;
    foreach(var changed in CharStore.GetInventory(loot).Where(i=>!before.Contains(i)))
     await SendAsync(stream,s,0,14,Packets.UpdateItem14(changed.Slot,changed.ItemId,changed.Count,
      CharStore.GetUnsealed(loot),CharStore.GetDurability(loot)),"oculus-settle-reward14");
    await PrivilegeRewardNoticeAsync(stream,s,privilege);
   }
  }
  await SendDungeonCountsAsync(stream,s);
  return row;
 }
}
