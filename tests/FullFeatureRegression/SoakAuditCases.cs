using System.Diagnostics;
using System.Collections.Concurrent;
using System.Reflection;
using System.Text.Json;
using System.Text.Json.Nodes;
using FreshRoot;

internal static class SoakAuditCases
{
    internal static void Run(AppConfig cfg,CharStore store,FileLog log,string output,double hours)
    {
        if(hours is <=0 or >12)throw new InvalidOperationException("Soak duration must be between zero and twelve hours");
        if(store.ListAllCharacters().Any(row=>!row.AccountId.StartsWith("audit100",StringComparison.Ordinal)))
            throw new InvalidOperationException("Only the newly created dedicated soak schema may be used");
        var people=store.ListAllCharacters().OrderBy(row=>row.Id).ToArray();
        if(people.Length!=4)throw new InvalidOperationException("Four synthetic participants are required");
        for(int n=0;n<people.Length;n++)people[n]=store.SetLevel(people[n].AccountId,people[n].Id,100)!;
        var timer=Stopwatch.StartNew();var start=DateTimeOffset.UtcNow;var end=start.AddHours(hours);
        var day=CharStore.FatigueDay(start);int dayChanges=0;
        long cycles=0,mailGrants=0,duplicates=0,itemDebits=0,revivals=0,partyEntries=0,partyRefunds=0,reopens=0,checks=0;
        var durations=new List<double>(12000);var samples=new List<object>();
        var wallets=new ConcurrentDictionary<int,(int Gold,int Cera)>(people.ToDictionary(row=>row.Id,row=>(Gold:CharStore.GetGold(row),Cera:CharStore.GetCera(row))));
        string progress=Path.Combine(output,"soak-progress.json");
        void Check(bool condition,string message){Interlocked.Increment(ref checks);if(!condition)throw new InvalidOperationException("SOAK FAIL "+message);}
        void Write(bool completed,string? error=null) {
            var sorted=durations.Order().ToArray();
            double Percent(double p)=>sorted.Length==0?0:sorted[Math.Min(sorted.Length-1,(int)((sorted.Length-1)*p))];
            var state=new{completed,passed=completed&&error==null,error,startedUtc=start,updatedUtc=DateTimeOffset.UtcNow,targetEndUtc=end,
                activeSeconds=timer.Elapsed.TotalSeconds,cycles,mailGrants,duplicates,itemDebits,revivals,partyEntries,partyRefunds,reopens,checks,dayChanges,
                recentCycleMilliseconds=new{p50=Percent(.50),p95=Percent(.95),p99=Percent(.99),max=sorted.LastOrDefault()},
                memoryBytes=GC.GetTotalMemory(false),workingSetBytes=Environment.WorkingSet,
                database=MySqlNativeStorage.Connection(cfg).Split(';').First(part=>part.StartsWith("Database=",StringComparison.OrdinalIgnoreCase)).Split('=')[1],
                scope="four real native MySQL role states; bounded native mail receipts, duplicate delivery, item/coin consumption, party entry/refund and repeated independent reopen; not native client battle"};
            string temporary=progress+".pending";File.WriteAllText(temporary,JsonSerializer.Serialize(state,new JsonSerializerOptions{WriteIndented=true}));File.Move(temporary,progress,true);
            if(completed||error!=null)File.WriteAllText(Path.Combine(output,"soak-result.json"),JsonSerializer.Serialize(state,new JsonSerializerOptions{WriteIndented=true}));
        }
        try {
            Write(false);
            while(DateTimeOffset.UtcNow<end) {
                long iteration=timer.ElapsedTicks;var now=DateTimeOffset.UtcNow;long unix=now.ToUnixTimeSeconds();
                string actualDay=CharStore.FatigueDay(now);if(actualDay!=day){day=actualDay;dayChanges++;}
                var pending=Task.WhenAll(people.Select((row,index)=>Task.Run(()=>{
                    row=store.RefreshDailyFatigue(row,DateTimeOffset.UtcNow)!;
                    var expected=wallets[row.Id];long oldMaterial=CharStore.GetInventory(row).Where(item=>item.ItemId==3300).Sum(item=>item.Count);
                    long oldCoins=CharStore.GetInventory(row).Where(item=>item.ItemId==1).Sum(item=>item.Count);
                    ulong mail=checked((ulong)(1+cycles*4+index));
                    var received=store.ReceiveMail(row,mail,unix,unix+120,unix,[(0,3300L,1L,null),(1,1L,1L,null)],1,1,out _);
                    Check(received!=null,"all native mail attachments and both wallets commit together");Interlocked.Increment(ref mailGrants);
                    Check(CharStore.GetGold(received!)==expected.Gold+1&&CharStore.GetCera(received!)==expected.Cera+1,"mail wallet delta matches expected ledger");
                    var duplicate=store.ReceiveMail(received!,mail,unix,unix+120,unix,[(0,3300L,1L,null),(1,1L,1L,null)],1,1,out _);
                    Check(duplicate==null,"same mail cannot credit a second time");Interlocked.Increment(ref duplicates);
                    var slot=CharStore.GetInventory(received!).Single(item=>item.ItemId==3300);
                    row=store.DeleteBagItems(received!,[(0u,slot.Slot,3300L,1L)])!;
                    Check(row!=null,"native material consumption succeeds");Interlocked.Increment(ref itemDebits);
                    row=store.SpendRevivalCoin(row!);Check(row!=null,"native revival consumes exactly one coin");Interlocked.Increment(ref revivals);
                    Check(CharStore.GetInventory(row!).Where(item=>item.ItemId==3300).Sum(item=>item.Count)==oldMaterial&&
                        CharStore.GetInventory(row!).Where(item=>item.ItemId==1).Sum(item=>item.Count)==oldCoins,"grant and consume preserve expected material and coin totals");
                    wallets[row!.Id]=(expected.Gold+1,expected.Cera+1);return row;
                }))).GetAwaiter().GetResult();
                people=pending;
                if(cycles%30==0) {
                    for(int n=0;n<people.Length;n++)people[n]=store.SetFatigue(people[n].AccountId,people[n].Id,156)!;
                    var entered=DateTimeOffset.UtcNow;
                    var paid=store.StartSpecialParty(people,5,0,entered);
                    Check(paid is {Length:4},"whole four-person party enters in one real native transaction");partyEntries++;
                    Check(store.StartSpecialParty(people,5,0,entered)==null,"old pre-entry revisions cannot charge party again");
                    people=store.RefundSpecialParty(paid!,5,entered)!;
                    Check(people is {Length:4},"whole party refunds its entry count");partyRefunds++;
                    Check(store.RefundSpecialParty(people,5,entered)==null,"repeated refund cannot reduce counts twice");
                }
                if(cycles%20==0) {
                    store=new CharStore(cfg,log,output);reopens++;people=people.Select(row=>store.FindCharacter(row.Id)!).ToArray();
                    foreach(var row in people) {
                        var expected=wallets[row.Id];Check(CharStore.GetGold(row)==expected.Gold&&CharStore.GetCera(row)==expected.Cera,"independent reload preserves every expected wallet");
                    }
                }
                cycles++;
                double ms=(timer.ElapsedTicks-iteration)*1000.0/Stopwatch.Frequency;durations.Add(ms);if(durations.Count>12000)durations.RemoveRange(0,1000);
                if(cycles%20==0){Write(false);Console.WriteLine($"Soak cycles={cycles} checks={checks} elapsed={timer.Elapsed:hh\\:mm\\:ss}");}
                // Four players each produce one transaction sequence per second.
                // This sustained pace tests contention and the real 06:00 reset.
                int wait=Math.Max(0,1000-(int)ms);if(wait>0)Thread.Sleep(wait);
            }
            Write(true);
        }catch(Exception error){Write(false,error.GetBaseException().Message);throw;}
    }
}
