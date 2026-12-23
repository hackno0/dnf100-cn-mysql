using System;using System.Linq;using System.IO;using System.Collections.Generic;using System.Text.Json;using System.Text.Json.Nodes;using System.Threading.Tasks;using Npgsql;
namespace FreshRoot;
public static class PremiumContracts {
 public static readonly Dictionary<long,(byte Type,long Seconds)> Rules=new(){
{30L,(22,86400L)},{2660704L,(22,86400L)},{741L,(22,172800L)},{31L,(22,259200L)},{32L,(22,432000L)},{33L,(22,604800L)},{2660050L,(22,864000L)},{34L,(22,1296000L)},{2660012L,(22,2592000L)},{10096109L,(22,3600L)},{2683454L,(22,518400L)},{2683455L,(22,1209600L)},{490700031L,(22,86400L)},{490700032L,(22,864000L)},{490700033L,(22,8640000L)},{490704739L,(22,1296000L)},{490706833L,(22,604800L)},{43L,(27,86400L)},{2660705L,(27,86400L)},{742L,(27,172800L)},{44L,(27,259200L)},{45L,(27,604800L)},{2660051L,(27,864000L)},{46L,(27,1296000L)},{2660013L,(27,2592000L)},{10096110L,(27,3600L)},{2683452L,(27,518400L)},{2683453L,(27,1209600L)},{490700028L,(27,86400L)},{490700029L,(27,864000L)},{490700030L,(27,8640000L)},{490704740L,(27,1296000L)},{490706834L,(27,604800L)},{2660703L,(84,86400L)},{2660409L,(84,259200L)},{2660410L,(84,604800L)},{2660411L,(84,1296000L)},{10096112L,(84,3600L)},{2683456L,(84,518400L)},{2683457L,(84,2592000L)},{490700021L,(84,86400L)},{490700022L,(84,864000L)},{490700023L,(84,8640000L)},{490706835L,(84,604800L)},{10000391L,(97,86400L)},{10000388L,(97,259200L)},{10000389L,(97,604800L)},{10000390L,(97,1296000L)},{10096113L,(97,3600L)},{2683458L,(97,518400L)},{2683459L,(97,2592000L)},{490700034L,(97,86400L)},{490700035L,(97,864000L)},{490700036L,(97,8640000L)},{490704741L,(97,1296000L)}};
 public static Dictionary<byte,long> Extend(Dictionary<byte,long> current,IEnumerable<GiftCatalog.Reward> rewards,long now){var next=new Dictionary<byte,long>(current);foreach(var r in rewards.Where(r=>r.Kind=="premium")){var rule=Rules[r.Item];next[rule.Type]=checked(Math.Max(now,next.GetValueOrDefault(rule.Type))+rule.Seconds*r.Count);}return next;}
}
public sealed partial class CharStore {
 public Dictionary<byte,long> PremiumExpirations(string account){
  if(!PostgresUp){lock(_gate)return new(_file.PremiumExpirations.GetValueOrDefault(account)??new());}
  using var c=new NpgsqlConnection(_cfg.ConnectionString);c.Open();using var q=new NpgsqlCommand("SELECT body FROM settings WHERE account_id=@a AND kind=10003",c);q.Parameters.AddWithValue("a",account);return q.ExecuteScalar() is byte[] bytes?JsonSerializer.Deserialize<Dictionary<byte,long>>(bytes):new();
 }
 private CharRow CommitPremiumGift(CharRow expected,string state,IEnumerable<GiftCatalog.Reward> rewards){
  if (!PostgresUp)
  {
      lock (_gate)
      {
          int index=_file.Characters.FindIndex(c=>c.Id==expected.Id && c.AccountId==expected.AccountId &&
              c.StateJson==expected.StateJson);
          if (index<0 || state==expected.StateJson) return null;
          try
          {
              var changed=expected with {StateJson=state};
              var previous=_file.PremiumExpirations.GetValueOrDefault(expected.AccountId)??new();
              var expires=PremiumContracts.Extend(previous,rewards,DateTimeOffset.UtcNow.ToUnixTimeSeconds());
              var next=_file.StageRoster();
              next.Characters[index]=changed;
              next.PremiumExpirations=new(_file.PremiumExpirations) { [expected.AccountId]=expires };
              SaveFile(next);
              return changed;
          }
          catch (Exception e) { _log.Write("Premium grant rejected: "+e.Message); return null; }
      }
  }
  try{using var c=new NpgsqlConnection(_cfg.ConnectionString);c.Open();using var tx=c.BeginTransaction();using(var guard=new NpgsqlCommand("SELECT id FROM accounts WHERE id=@a FOR UPDATE",c,tx)){guard.Parameters.AddWithValue("a",expected.AccountId);if(guard.ExecuteScalar()==null)return null;}
   Dictionary<byte,long> old;using(var read=new NpgsqlCommand("SELECT body FROM settings WHERE account_id=@a AND kind=10003",c,tx)){read.Parameters.AddWithValue("a",expected.AccountId);old=read.ExecuteScalar() is byte[] bytes?JsonSerializer.Deserialize<Dictionary<byte,long>>(bytes):new();}
   using(var write=new NpgsqlCommand("UPDATE characters SET state_json=@n,revision=revision+1 WHERE id=@id AND account_id=@a AND state_json=@old",c,tx)){write.Parameters.AddWithValue("n",state);write.Parameters.AddWithValue("id",expected.Id);write.Parameters.AddWithValue("a",expected.AccountId);write.Parameters.AddWithValue("old",expected.StateJson);if(write.ExecuteNonQuery()!=1)return null;}
   var next=PremiumContracts.Extend(old,rewards,DateTimeOffset.UtcNow.ToUnixTimeSeconds());using(var save=new NpgsqlCommand("INSERT INTO settings(account_id,kind,body) VALUES(@a,10003,@b) ON CONFLICT(account_id,kind) DO UPDATE SET body=excluded.body",c,tx)){save.Parameters.AddWithValue("a",expected.AccountId);save.Parameters.AddWithValue("b",JsonSerializer.SerializeToUtf8Bytes(next));save.ExecuteNonQuery();}tx.Commit();return expected with{StateJson=state};
  }catch(Exception e){_log.Write("DIAG premium gift rejected "+e.Message);return null;}
 }
}
public sealed partial class GameServer {
 // CN100 mode 0 before variable name, appearance and pet rows. Name layout
 // 0 gives the diamond priority, while layout 1 can draw both. Always pass
 // both independent flags. S/A are service types, not name flags.
 private static void WriteScenePerks(byte[] template,SoloPerks perks)
 {
     // Mode 0, before inserting the actor name, aura payload, pet name or dyes.
     // The pet name has a four-byte size even when the character has no pet.
     const int petItem = 151 + 4 + 6 + 14 * 25 + 34;
     const int nameLength = petItem + sizeof(uint);
     const int room = nameLength + sizeof(uint) + 1; // skip pet visibility
     if(template.Length!=637 || template[0]!=0 || template[160]!=14 ||
        BitConverter.ToUInt32(template,nameLength)!=0)
         throw new InvalidDataException("Unexpected CN100 scene template.");
     template[room]=perks.HasRoom ? (byte)1 : (byte)0;
     template[room+1]=perks.BlackDiamond ? (byte)1 : (byte)0;
 }

 private static void AddSoloPerks(List<(byte Type,ulong Remaining)> list,SoloPerks perks)
 {
     if (perks.HasRewardGrade) list.Add((perks.RoomType,uint.MaxValue));
     if (perks.BlackDiamond) list.Add((56,uint.MaxValue));
 }

 private static byte[] PremiumList(List<(byte Type,ulong Remaining)> list)
 {
     var body=new List<byte>{checked((byte)list.Count)};
     foreach(var entry in list)
     {
         body.Add(entry.Type);
         body.AddRange(BitConverter.GetBytes(entry.Remaining));
     }
     return body.ToArray();
 }

 // Rebuild after all fixed-offset town and tutorial writes. ACK4 originally
 // contains one hardcoded nine-byte S row, even before N1755 arrives.
 private static byte[] SelectPerks(byte[] packet,SoloPerks perks)
 {
     if(packet.Length<27 || packet[17]!=1 || packet[18]!=128)
         throw new InvalidDataException("Unexpected native select premium list.");
     var entries=new List<(byte Type,ulong Remaining)>();
     AddSoloPerks(entries,perks);
     return [..packet.AsSpan(0,17), ..PremiumList(entries), ..packet.AsSpan(27)];
 }

 private async Task SendPremiumContractsAsync(Stream stream,GameSession s)
 {
     if(s.Selected==null || s.Account==null) return;
     long now=DateTimeOffset.UtcNow.ToUnixTimeSeconds();
     var active=_store.PremiumExpirations(s.Account)
         .Where(p=>p.Value>now && p.Key is not (56 or 128 or 129 or 130)).OrderBy(p=>p.Key).ToList();
     var list=new List<(byte Type,ulong Remaining)>();
     foreach(var p in active) list.Add((p.Key,(ulong)(p.Value-now)));
     AddSoloPerks(list,s.Perks);
     await SendAsync(stream,s,0,1755,PremiumList(list),"premium-active1755");
     foreach(var p in active)
     {
         var change=new List<byte>{2,0,p.Key};
         change.AddRange(BitConverter.GetBytes((ulong)(p.Value-now)));
         await SendAsync(stream,s,0,66,change.ToArray(),"premium-change66");
     }
     await SendPcClaimStateAsync(stream,s,_store.PcDay(s.Account,DateTimeOffset.UtcNow));
     await SendAsync(stream,s,0,1740,new byte[]{s.Perks.Epic?(byte)1:(byte)0},"pcroom-rental1740");
 }
 private async Task SendPcClaimStateAsync(Stream stream,GameSession s,CharStore.PcClaimDay receipt)
 {
     bool noLogin=!s.Perks.HasRewardGrade || receipt.Login;
     bool noRental=!s.Perks.Epic || s.Selected==null || receipt.Rented(s.Selected.Id);
     await SendAsync(stream,s,0,1505,new byte[]{0,0,0,0,noLogin?(byte)1:(byte)0},"pcroom-login1505");
     await SendAsync(stream,s,0,1627,new byte[]{noRental?(byte)1:(byte)0},"pcroom-rentalbox1627");
 }
 private async Task HandlePcRoomRewardAsync(Stream stream,GameSession s,ushort op)
 {
     if(!CurrentPlayer(s) || s.Selected==null || s.Account!=s.Selected.AccountId)
     {
         await SendAsync(stream,s,1,op,new byte[]{0,19,0,1,0,0,0},"pcroom-reward-fail");
         return;
     }
     var now=DateTimeOffset.UtcNow;
     var grant=_store.ClaimPcReward(s.Selected,op,now,s.Perks);
     if (grant==null)
     {
         var current=_store.PcDay(s.Account,now);
         byte reason=(op==1542 ? current.Login : current.Rented(s.Selected.Id)) ? (byte)1 : (byte)3;
         await SendAsync(stream,s,1,op,new byte[]{0,19,0,reason,0,0,0},"pcroom-reward-declined");
         await SendPcClaimStateAsync(stream,s,current);
         return;
     }
     ApplyTicketRow(s,grant.Row);
     await SendAsync(stream,s,1,op,new byte[]{1,0,0,0,0},"pcroom-reward-ack");
     await SendAsync(stream,s,0,14,Packets.UpdateItem14(grant.Slot,grant.Item,grant.Count,
         CharStore.GetUnsealed(grant.Row),CharStore.GetDurability(grant.Row)),"pcroom-reward-item14");
     await SendPcClaimStateAsync(stream,s,grant.Receipt);
 }
}
