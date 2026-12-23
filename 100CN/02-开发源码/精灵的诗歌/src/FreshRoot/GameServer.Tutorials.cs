using System;using System.IO;using System.Linq;using System.Threading.Tasks;
namespace FreshRoot;
public sealed partial class GameServer {
 // Dungeon 7115 uses fixed actor numbers in the original room messages,
 // unlike the per-room numbers in the generic tutorial catalog. The two
 // supporting characters in room 2 are not enemies.
 private static bool SwordTutorialEnemy(int room,uint actor) => room switch {
  0 => actor is >=402 and <=404,
  1 => actor is >=405 and <=407,
  2 => actor is >=408 and <=412,
  3 => actor is >=416 and <=420,
  _ => false
 };

 private async Task<bool> HandleTutorialPotionAsync(Stream stream,GameSession s,byte[] body){
  if(s.Phase!="Dungeon" || !CurrentPlayer(s) || !TutorialCatalog.IsTutorial(s.DungeonId) ||
     (s.DungeonId==7115 && s.Room!=2) || body.Length!=6 || body[0]!=0 || body[5]!=1 ||
     BitConverter.ToUInt32(body,1)!=38u)return false;
  var gift=_store.ReceiveTutorialPotion(s.Selected);
  if(gift.Row==null){
   await SendAsync(stream,s,1,143,Packets.Fail(20),"tutorial-potion-full143");
   return true;
  }
  if(gift.Slot<0){
   await SendAsync(stream,s,1,143,new byte[]{1,0},"tutorial-potion-seen143");
   return true;
  }
  ApplyTicketRow(s,gift.Row);
  var ack=(byte[])S100LogBytes.Op143_Room3_12.Clone();
  BitConverter.GetBytes((ushort)gift.Slot).CopyTo(ack,2);
  await SendAsync(stream,s,1,143,ack,"tutorial-potion143");
  if(s.DungeonId==7115){
   var row=gift.Row;
   await SendAsync(stream,s,0,13,Packets.ItemMain13((uint)CharStore.GetGold(row),CharStore.GetInventory(row),
    CharStore.GetExpansionExtraSlots(row),CharStore.GetUnsealed(row),CharStore.GetDurability(row)),"tutorial-actual-bag13");
  }else if(gift.New)await SendAsync(stream,s,0,916,Packets.NewItem916(gift.Slot,8474u,gift.Count),"tutorial-potion916");
  else await SendAsync(stream,s,0,14,Packets.UpdateItem14(gift.Slot,8474u,gift.Count),"tutorial-potion14");
  return true;
 }

 private async Task HandleFixedTutorialGoldAsync(Stream stream, GameSession s, byte[] body){
  uint key=body.Length>=4?BitConverter.ToUInt32(body,0):0;
  // Match the two published Op38_Clear170 amounts and no other object.
  int amount=key switch {
   415 when s.Room==2 && s.RoomKills.Contains(412u) => 18,
   421 when s.Room==3 && s.RoomKills.Contains(416u) => 17,
   _ => 0
  };
  if(s.DungeonId!=7115 || amount==0 || s.Phase!="Dungeon" || !CurrentPlayer(s)){
   await SendAsync(stream,s,1,43,Packets.Fail(22),"no-published-drop43");
   return;
  }
  if(!s.PickedDrops.Contains(key)){
   var row=_store.GrantDungeonLoot(s.Selected,$"pickup:{s.DungeonEnteredAt.UtcTicks}:{key}",new(),gold:amount);
   if(row==null){
    await SendAsync(stream,s,1,43,Packets.Fail(20),"tutorial-gold-pending43");
    return;
   }
   ApplyTicketRow(s,row);
   s.PickedDrops.Add(key);
   s.Op43Count++;
  }
  await SendAsync(stream,s,1,43,new byte[]{1},"tutorial-gold43");
  await SendAsync(stream,s,0,39,Packets.PickupGoldResult39(key,(ushort)s.Selected.Id,(uint)amount),"tutorial-pickup39");
  await SendAsync(stream,s,0,14,Packets.GoldWallet14((uint)CharStore.GetGold(s.Selected)),"tutorial-wallet14");
 }
 private async Task BeginTutorialIfPendingAsync(Stream stream,GameSession s){
  if(s.Selected==null||s.Account!=s.Selected.AccountId||(s.Phase!="Selected"&&s.Phase!="Town")||CharStore.IsTutorialFinished(s.Selected))return;
  var route=TutorialCatalog.For(s.Selected);
  s.Phase="TutorialStarting";
  _log.Write($"DIAG tutorial-bootstrap char={s.Selected.Id} job={s.Selected.Job} grow={CharStore.GetGrowType(s.Selected)} dungeon={route.Dungeon}");
  await SendAsync(stream,s,1,15,new byte[]{1,1,0},"tutorial-selector15");
  await SendAsync(stream,s,0,27,new byte[47],"tutorial-selector27");
  s.Phase="Town";
  var request=new byte[21];BitConverter.GetBytes(route.Dungeon).CopyTo(request,0);
  await DispatchAsync(stream,s,"tutorial-bootstrap",16,request);
 }
 private async Task CompleteNativeTutorialRoomAsync(Stream stream,GameSession s){
  if(s.Selected==null||s.DungeonId==7115||!TutorialCatalog.IsTutorial(s.DungeonId)||!TutorialCatalog.IsBoss(s.MapId)||s.Op31Sent)return;
  var room=TutorialCatalog.Map(s.MapId);if(room==null)return;
  bool allEnemiesDead=room.Enemies.All(a=>s.RoomKills.Contains((uint)a));
  var bossActors=room.Monsters.Where(m=>m.Length>3&&(m[3]==3||m[3]==8)).Select(m=>(uint)m[0]).ToArray();
  bool allBossesDead=bossActors.Length>0&&bossActors.All(a=>s.RoomKills.Contains(a));
  if(!allEnemiesDead&&!allBossesDead)return;
  s.Op31Sent=true;s.SettlementStarted=true;MarkTutorialFinished(s);
  await SendAsync(stream,s,0,31,new byte[1],"tutorial-clear31");
 }
}
