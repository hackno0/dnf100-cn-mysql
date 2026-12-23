using System;using System.Text.Json.Nodes;using System.Linq;using System.Text.Json;using System.IO;using System.Data.Common;using Npgsql;
namespace FreshRoot;
public sealed partial class CharStore {
 // FIX-0017. theoculus.etc: the three resurrection modes share their
 // limits. Abyss consumes 8 fatigue only. It never restores a normal entry.
 public static int SpecialFatigueCost(byte kind,ushort mode)=>kind==6&&mode==3?8:30;
 private static bool OculusEntryBlocked(DungeonCounts c,ushort mode)=>
  mode!=3 && !GmPanelRates.UnlimitedEntries && (c.OculusDaily>=OculusRules.For(mode).Day || c.OculusWeekly>=OculusRules.For(mode).Week);
 private string PlanSpecialRun(CharRow expected,byte kind,ushort mode,DateTimeOffset now){
  if(expected==null||kind is not (5 or 6))return null;
  if(kind==6 && (expected.Level<100 || mode is not (0 or 2 or 3 or 6) || now==default ||
     mode==3 && !GetCompletedQuests(expected).Contains(6229u)))return null;
  if(kind==5 && (expected.Level<95 || mode is not (0 or 1 or 2 or 6) || now==default))return null;
  string state=NormalizeDungeonCountsState(NormalizeFatigueState(expected.StateJson,now),now,out var c);
  var root=JsonNode.Parse(state)!.AsObject();int fatigue=root["fatigue"]?.GetValue<int>()??156;
  int cost=SpecialFatigueCost(kind,mode);
  int debit=GmPanelRates.Cost(cost);
  if(fatigue<debit||(kind==6?OculusEntryBlocked(c,mode):(c.FiendDaily>=1||c.FiendWeekly>=1)))return null;
  root["fatigue"]=fatigue-debit;
  root.Remove("oculus_entry_unlimited");
  if(kind==6){
   root["oculus_entry_id"]=now.UtcTicks;
   root["oculus_entry_mode"]=(int)mode;
   if(mode!=3 && GmPanelRates.UnlimitedEntries)root["oculus_entry_unlimited"]=true;
   else if(mode!=3){root["oculus_daily"]=c.OculusDaily+1;root["oculus_weekly"]=c.OculusWeekly+1;}
  }
  else{root["fiend_daily"]=c.FiendDaily+1;root["fiend_weekly"]=c.FiendWeekly+1;}
  if(kind==5){
   root["evildom_entry_id"]=now.UtcTicks;
   root["evildom_mode"]=(int)mode;
  }
  root["special_entry_kind"]=kind;root["special_entry_day"]=DungeonCountsDay(now);root["special_entry_week"]=DungeonCountsWeek(now);root["special_entry_fatigue"]=cost;
  return root.ToJsonString();
 }
 public CharRow StartSpecialRun(CharRow expected,byte kind,DateTimeOffset now)=>StartSpecialParty(new[]{expected},kind,0,now)?.Single();
 public CharRow[] StartSpecialParty(CharRow[] rows,byte kind,DateTimeOffset now)=>StartSpecialParty(rows,kind,0,now);
 public CharRow[] StartSpecialParty(CharRow[] rows,byte kind,ushort mode,DateTimeOffset now){
  if(rows.Length<1||rows.Length>4||rows.Any(r=>r==null)||rows.Select(r=>r.Id).Distinct().Count()!=rows.Length)return null;
  if(!GameServer.IsSpecialPartySizeAllowed(kind,mode,rows.Length))return null;
  var plans=rows.Select(r=>PlanSpecialRun(r,kind,mode,now)).ToArray();return CommitSpecialParty(rows,plans);
 }
 public CharRow[] RefundSpecialParty(CharRow[] rows,byte kind,DateTimeOffset now){
  if(kind is not (5 or 6)||rows==null||rows.Length<1||rows.Length>4||rows.Any(r=>r==null)||rows.Select(r=>r.Id).Distinct().Count()!=rows.Length)return null;
  var plans=rows.Select(r=>{
   var root=JsonNode.Parse(NormalizeDungeonCountsState(NormalizeFatigueState(r.StateJson,now),now,out _))!.AsObject();
   if(root["special_entry_kind"]?.GetValue<int>()!=kind)return null;
   string prefix=kind==6?"oculus":"fiend";
   if(kind!=6 || !root.Remove("oculus_entry_unlimited") && ReadCount(root,"oculus_entry_mode")!=3)
   {
    if(root["special_entry_day"]?.GetValue<string>()==DungeonCountsDay(now))
     root[prefix+"_daily"]=Math.Max(0,ReadCount(root,prefix+"_daily")-1);
    if(root["special_entry_week"]?.GetValue<string>()==DungeonCountsWeek(now))
     root[prefix+"_weekly"]=Math.Max(0,ReadCount(root,prefix+"_weekly")-1);
   }
   // Leaving an entered run never restores spent fatigue.
   root.Remove("special_entry_kind");root.Remove("special_entry_fatigue");
   root.Remove("special_entry_day");root.Remove("special_entry_week");
   if(kind==5){root.Remove("evildom_entry_id");root.Remove("evildom_mode");}
   else{root.Remove("oculus_entry_id");root.Remove("oculus_entry_mode");}
   return root.ToJsonString();
  }).ToArray();
  return CommitSpecialParty(rows,plans);
 }

 internal static bool OculusPaid(CharRow row,OculusRun run,bool open=false)
 {
  if(row==null || run==null || run.StartedAt==default)return false;
  var root=JsonNode.Parse(row.StateJson)!.AsObject();
  return root["oculus_entry_id"] is JsonValue id && id.TryGetValue<long>(out var tick) &&
   tick==run.StartedAt.UtcTicks && root["oculus_entry_mode"] is JsonValue mode &&
   mode.TryGetValue<int>(out var value) && value==run.Rules.Mode &&
   (!open || ReadCount(root,"special_entry_kind")==6 &&
    ReadCount(root,"special_entry_fatigue")==SpecialFatigueCost(6,(ushort)value));
 }
 internal static bool EvildomPaid(CharRow row,EvildomRun run){
  if(row==null || run==null)return false;
  var root=JsonNode.Parse(row.StateJson)!.AsObject();
  return root["evildom_entry_id"] is JsonValue stamp && stamp.TryGetValue<long>(out var tick) &&
     tick==run.StartedAt.UtcTicks && root["evildom_mode"] is JsonValue value &&
     value.TryGetValue<int>(out var mode) && mode==run.Mode;
 }
 private static bool CloseEvildomEntry(JsonObject root){
  if(root["special_entry_kind"]?.GetValue<int>()!=5 || root["special_entry_fatigue"]?.GetValue<int>()!=30)return false;
  root.Remove("special_entry_kind");root.Remove("special_entry_fatigue");
  root.Remove("special_entry_day");root.Remove("special_entry_week");
  return true;
 }
 // 流放者山脉 mtrangeofexile.cos 三种模式均为 30 疲劳，日 1 周 2，开始时一次性扣。
 // 用 exile_entry_* 标记, 与 5/6 的 special_entry_* 分开, 不冲突.
 // 抗魔 5938 无法校验 (服务端无名望/抗魔值); 前置任务 ID 未查到, 不设任务门.
 // FIX-0016. A terminal session may be released before its old debit can be
 // cancelled. Only an expired, still open charge can fund a new solo attempt.
 // A clear removes day/week/fatigue even though it retains the original id.
 private static bool ExpiredOpenCharge(JsonObject root, string prefix, DateTimeOffset now, int seconds, int cost,
                                       out bool sameDay, out bool sameWeek)
 {
  sameDay=sameWeek=false;
  if(root[prefix+"id"] is not JsonValue id || !id.TryGetValue<long>(out long tick) || tick<=0 ||
     now.UtcTicks-tick < (long)seconds*TimeSpan.TicksPerSecond ||
     ReadCount(root,prefix+"fatigue")!=cost ||
     root[prefix+"day"] is not JsonValue d || !d.TryGetValue<string>(out var day) ||
     root[prefix+"week"] is not JsonValue w || !w.TryGetValue<string>(out var week))return false;
  var opened=new DateTimeOffset(tick,TimeSpan.Zero);
  if(day!=DungeonCountsDay(opened) || week!=DungeonCountsWeek(opened))return false;
  sameDay=day==DungeonCountsDay(now);
  sameWeek=week==DungeonCountsWeek(now);
  return sameDay || sameWeek;
 }
 private string PlanExileRun(CharRow expected, ushort mode, DateTimeOffset now, bool solo)
 {
  if (expected == null || expected.Level<100 || mode is not (0 or 2 or 6)) return null;
  string state = NormalizeDungeonCountsState(NormalizeFatigueState(expected.StateJson, now), now, out var c);
  var root = JsonNode.Parse(state)!.AsObject();
  int fatigue = root["fatigue"]?.GetValue<int>() ?? 156;
  int cost=ExileRun.FatigueCost, daily=c.ExileDaily, weekly=c.ExileWeekly;
  bool unlimited=GmPanelRates.UnlimitedEntries;
  bool priorUnlimited=root.Remove("exile_entry_unlimited");
  if(!unlimited && !priorUnlimited && solo && root["exile_entry_mode"] is JsonValue savedMode &&
     savedMode.TryGetValue<int>(out int previous) && previous==mode &&
     ExpiredOpenCharge(root,"exile_entry_",now,ExileRun.PlaySeconds,cost,out bool sameDay,out bool sameWeek))
  {
   CancelReplacedRetry(root,"exile_entry_",7);
   // Replace the old debit and its receipt together. No extra fatigue event.
   if(sameDay && daily>0){ daily--; cost=0; }
   if(sameWeek && weekly>0)weekly--;
  }
  if (!unlimited && TakeRetryCredit(root,"exile_entry_",now,"mode",mode,solo,daily)) cost=0;
  int debit=GmPanelRates.Cost(cost);
  if (fatigue < debit || !unlimited && (daily >= ExileRun.DailyCap || weekly >= ExileRun.WeeklyCap)) return null;
  root["fatigue"] = fatigue - debit;
  if (unlimited) root["exile_entry_unlimited"]=true;
  else
  {
   root["exile_daily"] = daily + 1;
   root["exile_weekly"] = weekly + 1;
  }
  StoreRefundDebit(root,"exile_entry_",debit,ExileRun.FatigueCost,cost==0);
  root["exile_entry_id"] = now.UtcTicks;
  root["exile_entry_mode"] = (int)mode;
  root["exile_entry_day"] = DungeonCountsDay(now);
  root["exile_entry_week"] = DungeonCountsWeek(now);
  root["exile_entry_fatigue"] = ExileRun.FatigueCost;
  return root.ToJsonString();
 }
 public CharRow[] StartExileParty(CharRow[] rows, ushort mode, DateTimeOffset now)
 {
  if (rows.Length < 1 || rows.Length > 4 || rows.Any(r => r == null) || rows.Select(r => r.Id).Distinct().Count() != rows.Length) return null;
  if(now==default || (mode!=ExileRun.ModeNormal && rows.Length!=1))return null;
  var plans = rows.Select(r => PlanExileRun(r, mode, now, rows.Length==1)).ToArray();
  return CommitSpecialParty(rows, plans);
 }
 public CharRow[] RefundExileParty(CharRow[] rows, DateTimeOffset now)
 {
  if (rows == null || rows.Length < 1 || rows.Length > 4 || rows.Any(r => r == null) || rows.Select(r => r.Id).Distinct().Count() != rows.Length) return null;
  var plans = rows.Select(r =>
  {
   var root = JsonNode.Parse(NormalizeDungeonCountsState(NormalizeFatigueState(r.StateJson, now), now, out _))!.AsObject();
   if (root["exile_entry_day"] == null && root["exile_entry_week"] == null) return root.ToJsonString();
   bool unlimited=root.Remove("exile_entry_unlimited");
   if (root["exile_entry_day"]?.GetValue<string>() == DungeonCountsDay(now))
   {
    if (!unlimited) root["exile_daily"] = Math.Max(0, ReadCount(root, "exile_daily") - 1);
    RefundDebit(root,r,"exile_entry_");
   }
   root.Remove("exile_entry_debit");
   if (!unlimited && root["exile_entry_week"]?.GetValue<string>() == DungeonCountsWeek(now)) root["exile_weekly"] = Math.Max(0, ReadCount(root, "exile_weekly") - 1);
   root.Remove("exile_entry_day"); root.Remove("exile_entry_week"); root.Remove("exile_entry_fatigue");
   root.Remove("exile_entry_id"); root.Remove("exile_entry_mode");
   return root.ToJsonString();
  }).ToArray();
  return CommitSpecialParty(rows, plans);
 }

 // FIX-0012. Bind the admission to the exact map, difficulty and start time.
 // A retreat can only resume that run. Daily maps do not consume a weekly slot.
 private string PlanBlackCrowRun(CharRow expected,uint dungeonId,DateTimeOffset now,byte difficulty,bool solo)
 {
  if(expected==null || expected.Level<100 || now==default || !BlackCrowRun.ValidDifficulty(dungeonId,difficulty))return null;
  string state=NormalizeDungeonCountsState(NormalizeFatigueState(expected.StateJson,now),now,out var c);
  var root=JsonNode.Parse(state)!.AsObject();
  int fatigue=root["fatigue"]?.GetValue<int>()??156;
  bool charged=BlackCrowRun.IsChargedDungeon(dungeonId);
  int cost=charged ? BlackCrowRun.FatigueCost : 1;
  int daily=c.BlackCrowDaily, weekly=c.BlackCrowWeekly;
  // FIX-0012. Only replace an expired charge for the same dungeon and a solo
  // attempt. Retrying a live run continues to use its own party and timer.
  bool unlimited=charged && GmPanelRates.UnlimitedEntries;
  bool priorUnlimited=root.Remove("blackcrow_entry_unlimited");
  if(!unlimited && !priorUnlimited && solo && charged &&
     ReadCount(root,"blackcrow_entry_map")==dungeonId &&
     ReadCount(root,"blackcrow_entry_difficulty")==2 &&
     ExpiredOpenCharge(root,"blackcrow_entry_",now,BlackCrowRun.LimitSeconds,cost,out bool sameDay,out bool sameWeek))
  {
   CancelReplacedRetry(root,"blackcrow_entry_",11);
   if(sameDay && daily>0){ daily--; cost=0; }
   if(sameWeek && weekly>0)weekly--;
  }
  if(charged && !unlimited && TakeRetryCredit(root,"blackcrow_entry_",now,"map",(int)dungeonId,solo,daily)) cost=0;
  int debit=GmPanelRates.Cost(cost);
  if(fatigue<debit || charged && !unlimited && (daily>=BlackCrowRun.DailyEntryCap ||
     weekly>=BlackCrowRun.WeeklyEntryCap))return null;
  if(unlimited)root["blackcrow_entry_unlimited"]=true;
  else if(charged)
  {
   root["blackcrow_daily"]=daily+1;
   root["blackcrow_weekly"]=weekly+1;
  }
  if (charged) StoreRefundDebit(root,"blackcrow_entry_",debit,BlackCrowRun.FatigueCost,cost==0);
  else root.Remove("blackcrow_entry_debit");
  root["fatigue"]=fatigue-debit;
  root["blackcrow_entry_id"]=now.UtcTicks;
  root["blackcrow_entry_map"]=(int)dungeonId;
  root["blackcrow_entry_difficulty"]=charged?2:(int)difficulty;
  root["blackcrow_entry_day"]=DungeonCountsDay(now);
  root["blackcrow_entry_week"]=DungeonCountsWeek(now);
  root["blackcrow_entry_fatigue"]=charged?BlackCrowRun.FatigueCost:cost;
  if(charged)root.Remove("blackcrow_daily_rooms");
  else root["blackcrow_daily_rooms"]=1; // Entrance is room zero, already paid.
  return root.ToJsonString();
 }

 // Daily maps use ordinary room costs. Keep the visit and debit in the
 // same character commit so a return, repeat or failed write can't double-pay.
 internal CharRow VisitBlackCrowRoom(CharRow expected,BlackCrowRun run,int index)
 {
  if(index is <0 or >=31 || !BlackCrowRun.IsDailyDungeon(run.EntryDungeon) ||
     !CrowPaid(expected,run,open:true))return null;
  int seen=ReadCount(JsonNode.Parse(expected.StateJson)!.AsObject(),"blackcrow_daily_rooms");
  int bit=1<<index;
  if((seen&bit)!=0)return expected;
  var charge=ChargeFatigueInState(expected.StateJson,1,DateTimeOffset.UtcNow);
  var root=JsonNode.Parse(charge.State)!.AsObject();
  root["blackcrow_daily_rooms"]=seen|bit;
  return CommitCharacterState(expected,root.ToJsonString());
 }

 public CharRow[] StartBlackCrowParty(CharRow[] rows,uint dungeonId,DateTimeOffset now,byte difficulty=0)
 {
  if(rows==null || rows.Length is <1 or >4 || rows.Any(r=>r==null) ||
     rows.Select(r=>r.Id).Distinct().Count()!=rows.Length ||
     BlackCrowRun.IsSoloDungeon(dungeonId) && rows.Length!=1)return null;
  return CommitSpecialParty(rows,rows.Select(r=>PlanBlackCrowRun(r,dungeonId,now,difficulty,rows.Length==1)).ToArray());
 }

 public CharRow[] RefundBlackCrowParty(CharRow[] rows,DateTimeOffset now)
 {
  if(rows==null || rows.Length is <1 or >4 || rows.Any(r=>r==null) ||
     rows.Select(r=>r.Id).Distinct().Count()!=rows.Length)return null;
  var plans=rows.Select(r=>
  {
   var root=JsonNode.Parse(NormalizeDungeonCountsState(NormalizeFatigueState(r.StateJson,now),now,out _))!.AsObject();
   if(root["blackcrow_entry_day"]==null || root["blackcrow_entry_week"]==null)return null;
   uint id=(uint)ReadCount(root,"blackcrow_entry_map");
   if(!BlackCrowRun.IsBlackCrowDungeon(id))return null;
   if(BlackCrowRun.IsChargedDungeon(id))
   {
    if(ReadCount(root,"blackcrow_entry_fatigue")!=BlackCrowRun.FatigueCost)return null;
    if(root["blackcrow_entry_day"]?.GetValue<string>()==DungeonCountsDay(now))
    {
     if(root["blackcrow_entry_unlimited"]==null) root["blackcrow_daily"]=Math.Max(0,ReadCount(root,"blackcrow_daily")-1);
     RefundDebit(root,r,"blackcrow_entry_");
    }
    if(root["blackcrow_entry_unlimited"]==null && root["blackcrow_entry_week"]?.GetValue<string>()==DungeonCountsWeek(now))
     root["blackcrow_weekly"]=Math.Max(0,ReadCount(root,"blackcrow_weekly")-1);
   }
   // A daily dungeon consumed its first room on entry. It never refunds a weekly run.
   CloseCrowEntry(root);
   root.Remove("blackcrow_entry_id");root.Remove("blackcrow_entry_map");root.Remove("blackcrow_entry_difficulty");
   return root.ToJsonString();
  }).ToArray();
  return CommitSpecialParty(rows,plans);
 }

 // A same-day retry transfers its previous paid balance. Changing the GM
 // multiplier mid-run must not mint fatigue, even after disconnect/retry.
 private static void StoreRefundDebit(JsonObject root,string prefix,int debit,int nominal,bool transferred)
 {
  if (transferred) return;
  root.Remove(prefix+"prepaid");
  if (debit==nominal) root.Remove(prefix+"debit");
  else root[prefix+"debit"]=debit;
 }
 private static void RefundDebit(JsonObject root,CharRow row,string prefix)
 {
  int paid=ReadCount(root,prefix+"fatigue");
  if (paid<=0)return;
  int refund=root[prefix+"debit"]==null ? paid : Math.Min(paid*10,ReadCount(root,prefix+"debit"));
  if (refund>0) root["fatigue"]=Math.Min(GetFatigueLimit(row),ReadCount(root,"fatigue")+refund);
 }

 private CharRow[] CommitSpecialParty(CharRow[] rows,string[] plans){
  if(plans.Any(p=>p==null))return null;
  var next=rows.Select((r,i)=>r with{StateJson=plans[i]}).ToArray();
  if(PostgresUp){try{using var c=new NpgsqlConnection(_cfg.ConnectionString);((DbConnection)(object)c).Open();using var tx=((DbConnection)(object)c).BeginTransaction();
   for(int i=0;i<rows.Length;i++){using var cmd=new NpgsqlCommand("UPDATE characters SET state_json=@next, revision=revision+1 WHERE id=@id AND account_id=@a AND state_json=@old",c);((DbCommand)(object)cmd).Transaction=tx;cmd.Parameters.AddWithValue("next",plans[i]);cmd.Parameters.AddWithValue("id",rows[i].Id);cmd.Parameters.AddWithValue("a",rows[i].AccountId);cmd.Parameters.AddWithValue("old",rows[i].StateJson);if(((DbCommand)(object)cmd).ExecuteNonQuery()!=1){tx.Rollback();return null;}}
   tx.Commit();return next;}catch(Exception e){_log.Write("DIAG special-party persistence rejected: "+e.Message);return null;}}
  lock(_gate){var indices=rows.Select(r=>_file.Characters.FindIndex(c=>c.Id==r.Id&&c.AccountId==r.AccountId&&c.StateJson==r.StateJson)).ToArray();if(indices.Any(i=>i<0))return null;
   try{for(int i=0;i<rows.Length;i++)_file.Characters[indices[i]]=next[i];SaveFile();return next;}
   catch(Exception e){for(int i=0;i<rows.Length;i++)_file.Characters[indices[i]]=rows[i];_log.Write("DIAG special-party save rolled back: "+e.Message);return null;}
  }
 }

}
