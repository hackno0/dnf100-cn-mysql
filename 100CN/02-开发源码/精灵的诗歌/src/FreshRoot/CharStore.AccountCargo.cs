using System;using System.Linq;using System.Collections.Generic;using System.Data.Common;using System.Text.Json;using Npgsql;
namespace FreshRoot;
public sealed partial class CharStore {
 public int AccountCargoCapacity(string account){
  if(!PostgresUp){lock(_gate)return _file.AccountCargoCapacity.GetValueOrDefault(account);}
  using var c=new NpgsqlConnection(_cfg.ConnectionString);c.Open();using var q=new NpgsqlCommand("SELECT body FROM settings WHERE account_id=@a AND kind=10002",c);q.Parameters.AddWithValue("a",account);var bytes=q.ExecuteScalar() as byte[];return bytes==null?0:JsonDocument.Parse(bytes).RootElement.GetProperty("Capacity").GetInt32();
 }
 private static byte[] AccountCargoBody(byte[] existing,int capacity){var root=existing==null?new System.Text.Json.Nodes.JsonObject{["Gold"]=0,["Items"]=new System.Text.Json.Nodes.JsonArray()}:System.Text.Json.Nodes.JsonNode.Parse(existing).AsObject();root["Capacity"]=capacity;return System.Text.Encoding.UTF8.GetBytes(root.ToJsonString());}
 // Current PVF accountcargo.etc creation: level60, one slot, 100000 gold.
 public CharRow CreateAccountCargo(CharRow expected)=>ChangeAccountCargo(expected,0,1,100000,0);
 public CharRow UpgradeAccountCargo(CharRow expected){
 int capacity=expected==null?0:AccountCargoCapacity(expected.AccountId);
 return capacity switch {1=>ChangeAccountCargo(expected,1,8,2000000,0),16=>ChangeAccountCargo(expected,16,24,0,0,4000),24=>ChangeAccountCargo(expected,24,32,0,0,4000),_=>null};
 }
 public static readonly uint[] AccountCargoSales={100534,102045,102108,102316,102659,103665,103666,103667,103668,103669,103670,103671,104893,104894,104895,104896,104897,104898,104899,104900,104901,104902,104903,104904,104905,104906,104907};
 public CharRow BuyAccountCargo(CharRow expected,uint sale,long price){int index=Array.IndexOf(AccountCargoSales,sale);return index<0||price<=0?null:ChangeAccountCargo(expected,index==0?8:24+index*8,index==0?16:32+index*8,0,price);}
 private CharRow ChangeAccountCargo(CharRow expected,int before,int after,long goldCost,long ceraCost,long materialCount=0){
  if(expected==null||expected.Level<60||GetGold(expected)<goldCost||GetCera(expected)<ceraCost)return null;
  var inventory=GetInventory(expected);
  string state=expected.StateJson;
  if(materialCount>0){
   // Account upgrades consume the same real material sources as other
   // purchases: keep locks, unique positions and per-slot metadata intact.
   var costs=new List<(uint,int,long,long)>();
   if(!PlanLandMaterial(expected,3037,materialCount,costs) || PrepareBagRemoval(expected,costs,out var remaining) is not {} root)return null;
   inventory=remaining;state=root.ToJsonString();
  }
  var next=expected with{StateJson=WithCera(WithGold(WithInventory(state,inventory),checked((int)(GetGold(expected)-goldCost))),checked((int)(GetCera(expected)-ceraCost)))};
  if(!PostgresUp){lock(_gate){if(_file.AccountCargoCapacity.GetValueOrDefault(expected.AccountId)!=before)return null;_file.AccountCargoCapacity[expected.AccountId]=after;var saved=CommitCharacterState(expected,next.StateJson);if(saved==null)_file.AccountCargoCapacity[expected.AccountId]=before;return saved;}}
  try{byte[] cargoBody=null;using var c=new NpgsqlConnection(_cfg.ConnectionString);c.Open();using var tx=c.BeginTransaction();
   using(var guard=new NpgsqlCommand("SELECT id FROM accounts WHERE id=@a FOR UPDATE",c,tx)){guard.Parameters.AddWithValue("a",expected.AccountId);if(guard.ExecuteScalar()==null){tx.Rollback();return null;}}
   using(var read=new NpgsqlCommand("SELECT body FROM settings WHERE account_id=@a AND kind=10002",c,tx)){read.Parameters.AddWithValue("a",expected.AccountId);var bytes=read.ExecuteScalar() as byte[];cargoBody=bytes;if((bytes==null?0:JsonDocument.Parse(bytes).RootElement.GetProperty("Capacity").GetInt32())!=before){tx.Rollback();return null;}}
   using(var update=new NpgsqlCommand("UPDATE characters SET state_json=@n,revision=revision+1 WHERE id=@id AND account_id=@a AND state_json=@old",c,tx)){update.Parameters.AddWithValue("n",next.StateJson);update.Parameters.AddWithValue("id",expected.Id);update.Parameters.AddWithValue("a",expected.AccountId);update.Parameters.AddWithValue("old",expected.StateJson);if(update.ExecuteNonQuery()!=1){tx.Rollback();return null;}}
   using(var save=new NpgsqlCommand("INSERT INTO settings(account_id,kind,body) VALUES(@a,10002,@b) ON CONFLICT(account_id,kind) DO UPDATE SET body=excluded.body",c,tx)){save.Parameters.AddWithValue("a",expected.AccountId);save.Parameters.AddWithValue("b",AccountCargoBody(cargoBody,after));save.ExecuteNonQuery();}tx.Commit();return next;
  }catch(Exception e){_log.Write("DIAG account-cargo creation rejected: "+e.Message);return null;}
 }
}
public sealed partial class GameServer {
 private byte[] AccountCargo13(GameSession s)=>Packets.AccountCargoItems13(s.Selected,_store.AccountCargoSnapshot(s.Account));
 private async System.Threading.Tasks.Task CreateAccountCargoAsync(System.IO.Stream stream,GameSession s,byte[] body){
  var row=CurrentPlayer(s)&&s.Phase=="Town"&&body.Length==0?_store.CreateAccountCargo(s.Selected):null;
  if(row==null){await SendAsync(stream,s,1,305,Packets.Fail(20),"account-cargo-create-rejected305");return;}
  ApplyTicketRow(s,row);await SendAsync(stream,s,1,305,new byte[]{1},"account-cargo-created305");await SendItemMain13Async(stream,s);await SendAsync(stream,s,0,13,AccountCargo13(s),"account-cargo12");
 }
 private async System.Threading.Tasks.Task UpgradeAccountCargoAsync(System.IO.Stream stream,GameSession s,byte[] body){
  var row=CurrentPlayer(s)&&s.Phase=="Town"&&body.Length==0?_store.UpgradeAccountCargo(s.Selected):null;
  if(row==null){await SendAsync(stream,s,1,306,Packets.Fail(20),"account-cargo-upgrade-rejected306");return;}
  ApplyTicketRow(s,row);await SendAsync(stream,s,1,306,new byte[]{1},"account-cargo-upgraded306");await SendItemMain13Async(stream,s);await SendAsync(stream,s,0,13,AccountCargo13(s),"account-cargo12");
 }
 private async System.Threading.Tasks.Task<bool> BuyAccountCargoAsync(System.IO.Stream stream,GameSession s,uint sale,int count,CashShopCatalog.Offer offer){
  if(Array.IndexOf(CharStore.AccountCargoSales,sale)<0)return false;
  var row=CurrentPlayer(s)&&s.Phase=="Town"&&count==1?_store.BuyAccountCargo(s.Selected,sale,offer.Cera):null;
  if(row==null){await SendAsync(stream,s,1,64,Packets.CashShopRejected(20,sale),"account-cargo-cash-rejected");return true;}
  ApplyTicketRow(s,row);await SendAsync(stream,s,1,64,Packets.CashShopPurchased(sale,1,1),"account-cargo-cash-accepted");await SendAsync(stream,s,0,53,Packets.CeraWallet53(CharStore.GetCera(row)),"account-cargo-cera");await SendAsync(stream,s,0,13,AccountCargo13(s),"account-cargo12");return true;
 }

}
