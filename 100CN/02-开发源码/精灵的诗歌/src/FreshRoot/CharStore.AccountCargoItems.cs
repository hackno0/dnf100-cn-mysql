using System;using System.IO;using System.Linq;using System.Collections.Generic;using System.Text.Json;using System.Text.Json.Nodes;using System.IO.Compression;using System.Threading.Tasks;using Npgsql;
namespace FreshRoot;
public static class AccountCargoPolicy {
 internal static string? Binding(long item)=>ModCatalog.Data.Binding.GetValueOrDefault(item)??Attach.Value.GetValueOrDefault(item);
 private static readonly Lazy<Dictionary<long,string>> Attach=new(()=>{using var f=typeof(AccountCargoPolicy).Assembly.GetManifestResourceStream("FreshRoot.account-cargo-policy.json.gz");using var z=new GZipStream(f,CompressionMode.Decompress);return JsonSerializer.Deserialize<Dictionary<long,string>>(z);});
 public static bool Allows(long item,bool unsealed){if(item==GiftCatalog.PureBloodAura||PrivilegeRentals.Contains(item))return false;var attach=Binding(item);return attach is "[free]" or "[account]" || !unsealed&&attach is "[sealing]" or "[sealing trade]";}
}
public sealed partial class CharStore {
 private static readonly string[] CargoAttributes={"unsealed","durability","equipment_craft","change_ability",AdventureExpiry};
 public JsonObject AccountCargoSnapshot(string account){
  if(!PostgresUp){lock(_gate){var root=JsonNode.Parse(_file.AccountCargoItems.GetValueOrDefault(account,"{}"))!.AsObject();root["Capacity"]=_file.AccountCargoCapacity.GetValueOrDefault(account);root["Items"]??=new JsonArray();root["Gold"]??=0;return root;}}
  using var c=new NpgsqlConnection(_cfg.ConnectionString);c.Open();using var q=new NpgsqlCommand("SELECT body FROM settings WHERE account_id=@a AND kind=10002",c);q.Parameters.AddWithValue("a",account);return q.ExecuteScalar() is byte[] bytes?JsonNode.Parse(bytes)!.AsObject():new JsonObject{["Capacity"]=0,["Gold"]=0,["Items"]=new JsonArray()};
 }
 private static void ReplaceCargoAttributes(JsonObject target,JsonObject source){foreach(string key in CargoAttributes){var attrs=target[key] as JsonObject??new JsonObject();foreach(string old in attrs.Select(x=>x.Key).Where(k=>int.TryParse(k,out int n)&&n>=131072&&n<196608).ToArray())attrs.Remove(old);if(source[key] is JsonObject saved)foreach(var pair in saved)if(int.TryParse(pair.Key,out int n)&&n>=131072&&n<196608)attrs[pair.Key]=pair.Value?.DeepClone();target[key]=attrs;}}
 public static CharRow AccountCargoVirtual(CharRow row,JsonObject snapshot){var state=JsonNode.Parse(row.StateJson)!.AsObject();state["personal_cargo_items"]=snapshot["Items"]?.DeepClone()??new JsonArray();CopySpiritCargoWeek(state,snapshot);CopyRaidCargoWeek(state,snapshot);CopyPcCargoDay(state,snapshot);CopySpecialWeek(state,snapshot);ReplaceCargoAttributes(state,snapshot["Attributes"] as JsonObject??new JsonObject());return row with{StateJson=state.ToJsonString()};}
 public (CharRow Row,int Slot) MoveAccountCargo(CharRow expected,bool deposit,int source,int target,uint count,long item){
  if(expected==null)return(null,0);var snapshot=AccountCargoSnapshot(expected.AccountId);int capacity=snapshot["Capacity"]?.GetValue<int>()??0;if(capacity<=0)return(null,0);
  if(deposit&&(!AccountCargoPolicy.Allows(item,GetUnsealed(expected).ContainsKey(source))||source<=1))return(null,0);
  if(deposit && SharedStone(item) && DatedJarStone(expected,source))return(null,0);
  if(deposit && GetCraftState(expected).GetValueOrDefault(source) is {} craft &&
     craft.Item==item && (craft.PurifiedSoul || craft.Inherited || craft.Fusion!=null || craft.BoundByWear))return(null,0);
  var virtualRow=AccountCargoVirtual(expected,snapshot);var plan=PlanPersonalCargo(virtualRow,deposit,source,target,count,item,capacity);if(plan.State==null)return(null,0);
  return FinishAccountCargoPlan(expected,snapshot,plan);
 }
 private (CharRow Row,int Slot) FinishAccountCargoPlan(CharRow expected,JsonObject snapshot,(string State,int Slot) plan){
  var state=JsonNode.Parse(plan.State)!.AsObject();var next=(JsonObject)snapshot.DeepClone();next["Items"]=state["personal_cargo_items"]!.DeepClone();
  CopySpiritCargoWeek(next,state);CopyRaidCargoWeek(next,state);CopyPcCargoDay(next,state);CopySpecialWeek(next,state);
  var attributes=new JsonObject();
  foreach(string key in CargoAttributes){var selected=new JsonObject();if(state[key] is JsonObject all)foreach(var pair in all)if(int.TryParse(pair.Key,out int n)&&n>=131072&&n<196608)selected[pair.Key]=pair.Value?.DeepClone();attributes[key]=selected;}next["Attributes"]=attributes;
  var original=JsonNode.Parse(expected.StateJson)!.AsObject();if(original["personal_cargo_items"]==null)state.Remove("personal_cargo_items");else state["personal_cargo_items"]=original["personal_cargo_items"]!.DeepClone();CopySpiritCargoWeek(state,original);CopyRaidCargoWeek(state,original);CopyPcCargoDay(state,original);CopySpecialWeek(state,original);ReplaceCargoAttributes(state,original);
  return(CommitAccountCargoItems(expected,state.ToJsonString(),snapshot,next),plan.Slot);
 }
 private CharRow CommitAccountCargoItems(CharRow expected,string state,JsonObject before,JsonObject after){
  if(!PostgresUp)
  {
   lock(_gate)
   {
    if(!JsonNode.DeepEquals(AccountCargoSnapshot(expected.AccountId),before))return null;
    bool existed=_file.AccountCargoItems.TryGetValue(expected.AccountId,out string old);
    CharRow saved=null;
    try
    {
     _file.AccountCargoItems[expected.AccountId]=after.ToJsonString();
     saved=CommitCharacterState(expected,state);
     return saved;
    }
    finally
    {
     if(saved==null)
     {
      if(existed)_file.AccountCargoItems[expected.AccountId]=old;
      else _file.AccountCargoItems.Remove(expected.AccountId);
     }
    }
   }
  }
  try{using var c=new NpgsqlConnection(_cfg.ConnectionString);c.Open();using var tx=c.BeginTransaction();
   using(var guard=new NpgsqlCommand("SELECT id FROM accounts WHERE id=@a FOR UPDATE",c,tx)){guard.Parameters.AddWithValue("a",expected.AccountId);if(guard.ExecuteScalar()==null)return null;}
   using(var read=new NpgsqlCommand("SELECT body FROM settings WHERE account_id=@a AND kind=10002",c,tx)){read.Parameters.AddWithValue("a",expected.AccountId);if(read.ExecuteScalar() is not byte[] bytes||!JsonNode.DeepEquals(JsonNode.Parse(bytes),before))return null;}
   using(var update=new NpgsqlCommand("UPDATE characters SET state_json=@n,revision=revision+1 WHERE id=@id AND account_id=@a AND state_json=@old",c,tx)){update.Parameters.AddWithValue("n",state);update.Parameters.AddWithValue("id",expected.Id);update.Parameters.AddWithValue("a",expected.AccountId);update.Parameters.AddWithValue("old",expected.StateJson);if(update.ExecuteNonQuery()!=1)return null;}
   using(var save=new NpgsqlCommand("UPDATE settings SET body=@b WHERE account_id=@a AND kind=10002",c,tx)){save.Parameters.AddWithValue("b",System.Text.Encoding.UTF8.GetBytes(after.ToJsonString()));save.Parameters.AddWithValue("a",expected.AccountId);if(save.ExecuteNonQuery()!=1)return null;}tx.Commit();return expected with{StateJson=state};
  }catch(Exception e){_log.Write("DIAG account-cargo transfer rejected "+e.Message);return null;}
 }
}
public static partial class Packets {
 internal static void ApplyCraftAttributes(byte[] copy,int at,int key,
     Dictionary<int,CharStore.CraftState> states,Dictionary<int,CharStore.ChangeAbilityState> abilities)
 {
  uint item=BitConverter.ToUInt32(copy,at+2);
  if(states.TryGetValue(key,out var state)&&state.Item==item)
  {
   if(ModCatalog.ShowCard(state.EnchantCard)){BitConverter.GetBytes(state.EnchantCard).CopyTo(copy,at+14);copy[at+18]=state.EnchantStage;}
   if(MedalDaphne.HasSockets(state.Gems))Convert.FromHexString(state.Gems).CopyTo(copy,at+101);
   if(state.Emblems!=null)
   {
    copy[at+60]=(byte)state.Emblems.Length;
    for(int e=0;e<state.Emblems.Length;e++)BitConverter.GetBytes(state.Emblems[e]).CopyTo(copy,at+61+4*e);
   }
   if(state.Quality>0)BitConverter.GetBytes(state.Quality).CopyTo(copy,at+6);
   if(state.Myth?.Length==10)Convert.FromHexString(state.Myth).CopyTo(copy,at+114);
   if(state.PurifiedSoul) copy[at+119]|=1;
   if(state.Fusion is {} fusion) AmalgamationCN.Write(copy,at+114,at+119,at+123,at+124,fusion);
   copy[at+10]=(byte)state.Upgrade;
   if(state.Forge>0)copy[at+87]=state.Forge;
   if(state.GrowthUntil>0)BitConverter.GetBytes(checked((uint)state.GrowthUntil)).CopyTo(copy,at+56);
   copy[at+19]=(byte)(state.Type>=128?128:state.Type);
   BitConverter.GetBytes((ushort)(state.Type>=128?0:state.Value)).CopyTo(copy,at+20);
  }
  if(abilities.TryGetValue(key,out var ab)&&ab.Item==item)BitConverter.GetBytes(ab.Packed).CopyTo(copy,at+144);
 }
 public static byte[] AccountCargoItems13(CharRow owner,JsonObject snapshot){var row=CharStore.AccountCargoVirtual(owner,snapshot);var data=new List<byte>{12};Wire.PutU16(data,(ushort)(snapshot["Capacity"]?.GetValue<int>()??0));Wire.PutU32(data,(uint)(snapshot["Gold"]?.Deserialize<long>()??0));var items=CharStore.GetPersonalCargo(row);Wire.PutU16(data,(ushort)items.Count);
  var seals=CharStore.GetUnsealed(row).Where(p=>p.Key>=131072&&p.Key<196608).ToDictionary(p=>p.Key-131072,p=>p.Value);var dur=CharStore.GetDurability(row).Where(p=>p.Key>=131072&&p.Key<196608).ToDictionary(p=>p.Key-131072,p=>p.Value);var craft=CharStore.GetCraftState(row);
  var abilities=CharStore.GetChangeAbility(row);
  foreach(var item in items.OrderBy(i=>i.Slot)){
   var core=UpdateItem14(item.Slot,item.ItemId,item.Count,seals,dur).AsSpan(3).ToArray();
   ApplyCraftAttributes(core,0,131072+item.Slot,craft,abilities);
   data.AddRange(core);
  }
  return data.ToArray();
 }
}
public sealed partial class GameServer {
 private async Task HandleAccountCargoMoveAsync(Stream stream,GameSession s,byte source,ushort sourceSlot,byte destination,ushort target,uint count,uint item){
  var moved=CurrentPlayer(s)&&s.Phase=="Town"&&(source==0&&destination==12||source==12&&destination==0)?_store.MoveAccountCargo(s.Selected,source==0,sourceSlot,target,count,item):(Row:(CharRow)null,Slot:0);
  if(moved.Row==null){await SendAsync(stream,s,1,19,Packets.MoveItemspaceFail(2,source,destination,item),"account-cargo-move-rejected19");return;}
  ApplyTicketRow(s,moved.Row);await SendAsync(stream,s,1,19,Packets.MoveItemspaceAck(source,sourceSlot,count,destination,(ushort)moved.Slot),"account-cargo-moved19");await SendItemMain13Async(stream,s);
  foreach(var viewer in _online.Values.Where(v=>CurrentPlayer(v)&&v.Account==s.Account&&v.Phase=="Town").ToArray())await SendToSessionAsync(viewer,0,13,AccountCargo13(viewer),"account-cargo-shared13");
 }
}
