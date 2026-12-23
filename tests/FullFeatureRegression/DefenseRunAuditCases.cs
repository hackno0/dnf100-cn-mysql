using System.Collections.Concurrent;
using System.Reflection;
using System.Text.Json;
using System.Text.Json.Nodes;
using FreshRoot;

internal static class DefenseRunAuditCases
{
    internal static void Run(AppConfig cfg,CharStore store,FileLog log,string output,GameServer game,ConcurrentDictionary<int,GameSession> online,
        Action<string,Action> test,Action<bool,string> check,Func<GameSession,ushort,byte[],Task> dispatch,Func<GameSession,List<(byte Class,ushort Op,byte[] Body)>> frames)
    {
        var activities=store.ActivitySwitches;var target=JsonSerializer.Deserialize<ActivityControl.Snapshot>(File.ReadAllBytes("config/100cn-elf20220421.activities.json"))!;
        var before=activities.Read();activities.Update(before.Revision,true,before.Events.Select(entry=>target.Events.FirstOrDefault(item=>item.Id==entry.Id)??entry with{Enabled=false}).ToArray());
        string suffix=Guid.NewGuid().ToString("N")[..8],account="defense"+suffix;store.CreateAccount(account,"synthetic-defense-contract");
        var row=store.CreateCharacter(account,"歌"+suffix,0,0,0)!;row=store.SetLevel(account,row.Id,100)!;
        var player=new GameSession{Authed=true,Account=account,Selected=row,Roster=store.ListCharacters(account),Stream=new MemoryStream(),Phase="Town",Town=WorldTreeStory.Town,Area=0,X=594,Y=237,GamePort=10019};online.TryAdd(row.Id,player);
        byte[]? lastView=null;
        void Send(ushort opcode,byte[] body)
        {
            ((MemoryStream)player.Stream!).SetLength(0);dispatch(player,opcode,body).GetAwaiter().GetResult();
            var update=frames(player).LastOrDefault(frame=>frame.Class==0&&frame.Op==2149).Body;
            if(update!=null)lastView=update;
        }
        bool Accepted(ushort opcode)=>frames(player).Last(frame=>frame.Class==1&&frame.Op==opcode).Body[0]==1;
        byte[] View()=>lastView??throw new InvalidDataException("No native defense projection has been received");
        JsonObject Market()=>JsonNode.Parse(store.ReadNativeDocument("auction-mailbox")!)!.AsObject();
        JsonNode Festival()=>Market()["Festivals"]![account]!;
        JsonNode Song()=>Festival()["Song"]!;
        byte[] Action(int action){var bytes=new byte[261];BitConverter.GetBytes(action).CopyTo(bytes,13);return bytes;}
        byte[] Report(int round,int action,byte[] view)
        {
            var bytes=Action(action);view.AsSpan(727,108).CopyTo(bytes.AsSpan(17));view.AsSpan(835,132).CopyTo(bytes.AsSpan(125));
            BitConverter.GetBytes(ElfDefenseTable.Stages.Single(stage=>stage.Round==round).Entries.Sum(enemy=>enemy.Count)).CopyTo(bytes,257);return bytes;
        }
        byte[] Place(int kind,int tag,int variant)
        {
            var bytes=new byte[30];BitConverter.GetBytes(kind).CopyTo(bytes,13);BitConverter.GetBytes(tag).CopyTo(bytes,17);bytes[21]=checked((byte)variant);return bytes;
        }
        int[] Money(JsonNode defense)=>defense["Money"]!.AsArray().Select(item=>item!.GetValue<int>()).ToArray();
        var trace=new List<object>();int studies=0,placements=0;
        test("native defense preparation is one paid account entry with an exact original projection",()=>
        {
            Send(1955,Action(2));check(Accepted(1955)&&player.ElfDefensePlay!=Guid.Empty,"native action two binds one actual defense play");
            var view=View();check(view.Length==981&&view[2]==ElfDefenseTable.InitialPopulation&&view[4]==FestivalRules.SongDaily-1,"native 981-byte projection retains original population and remaining entries");
            check(Song()["Entries"]!.GetValue<int>()==1&&Festival()["Defense"]!["Play"]!.GetValue<Guid>()==player.ElfDefensePlay,"entry and matching defense play share one durable account ledger");
            var old=Festival().ToJsonString();Send(1955,Action(2));check(!Accepted(1955)&&Festival().ToJsonString()==old,"duplicate prepare cannot advance the native window or debit a second entry");
        });
        test("all thirty native defense wave contracts preserve resources research rosters and reward receipts",()=>
        {
            for(int round=1;round<=FestivalRules.SongStages;round++)
            {
                // Choose only a research option actually marked available in the
                // native projection; payment is checked against the supplied EVT.
                var projection=View();
                foreach(var candidate in FestivalRules.Research.Select((rule,index)=>(rule,index)))
                {
                    var rule=candidate.rule;int state=BitConverter.ToInt32(projection,7+7*candidate.index+3);
                    var price=ElfDefenseTable.Prices.SingleOrDefault(item=>item.Id==rule[6]);var money=Money(Festival()["Defense"]!);
                    if(state!=2||rule[2]<=0||price==null||price.Resources.Where((cost,index)=>cost>money[index]).Any())continue;
                    var request=new byte[15];BitConverter.GetBytes(checked((short)rule[0])).CopyTo(request,13);Send(1954,request);
                    check(Accepted(1954),"native available research accepts its declared original cost");
                    var afterMoney=Money(Festival()["Defense"]!);check(afterMoney.SequenceEqual(money.Zip(price.Resources,(amount,cost)=>amount-cost)),"research charges original resource columns without consuming an unrelated item");studies++;break;
                }
                projection=View();
                foreach(var recruit in ElfDefenseTable.Recruits)
                {
                    int variant=BitConverter.ToInt32(projection,727+12*recruit.Tag+8);
                    var done=Festival()["Defense"]!["Done"]!.AsArray().Select(item=>item!.GetValue<int>()).ToHashSet();
                    var money=Money(Festival()["Defense"]!);var price=ElfDefenseTable.Prices.Single(item=>item.Id==recruit.Fields[11]);
                    if(variant!=recruit.Variant||variant<1||!done.Contains(recruit.Fields[10])||price.Resources.Where((cost,index)=>cost>money[index]).Any())continue;
                    int count=Festival()["Defense"]!["Troops"]!.AsArray().Sum(item=>item!.GetValue<int>());
                    if(count>=projection[2])break;
                    Send(1953,Place(1,recruit.Tag,variant));check(Accepted(1953),"native researched troop fits its available population and actual resource cost");
                    check(Money(Festival()["Defense"]!).SequenceEqual(money.Zip(price.Resources,(amount,cost)=>amount-cost)),"troop placement pays only its original resource vector");placements++;break;
                }
                projection=View();Send(1955,Action(0));check(Accepted(1955)&&Festival()["Defense"]!["Started"]!.GetValue<long>()>0,"next native wave enters the actual started state");
                string running=Festival().ToJsonString();Send(1955,Action(0));check(!Accepted(1955)&&Festival().ToJsonString()==running,"duplicate start cannot restart or debit a running wave");
                Send(1953,Place(1,0,1));check(!Accepted(1953)&&Festival().ToJsonString()==running,"troops cannot be added while a wave is running");
                var report=Report(round,round==FestivalRules.SongStages?4:1,projection);var forged=(byte[])report.Clone();BitConverter.GetBytes(int.MaxValue).CopyTo(forged,21);
                Send(1955,forged);check(!Accepted(1955)&&Festival().ToJsonString()==running,"reported survivors cannot exceed the actual recruited roster");
                forged=(byte[])report.Clone();BitConverter.GetBytes(-1).CopyTo(forged,257);Send(1955,forged);
                check(!Accepted(1955)&&Festival().ToJsonString()==running,"a changed defeated count cannot advance the original wave");
                Send(1955,report);check(Accepted(1955)&&Song()["Cleared"]!.GetValue<int>()==round,"valid original native wave report persists its exact next round");
                string paid=Festival().ToJsonString();int letters=Market()["Mails"]!.AsArray().Count;Send(1955,report);
                check(!Accepted(1955)&&Festival().ToJsonString()==paid&&Market()["Mails"]!.AsArray().Count==letters,"duplicate victory grants no additional research progress wave credit or mail");
                trace.Add(new{round,studies,placements,letters});
            }
            check(studies>0&&placements>0,"complete native wave flow actually exercises research and troop construction");
            check(Song()["Play"]!.GetValue<Guid>()==Guid.Empty&&Song()["Best"]!.GetValue<int>()==30&&Festival()["Defense"]==null,"final victory closes its actual saved play with original best wave thirty");
            var leafLetters=Market()["Mails"]!.AsArray().Where(mail=>mail!["ToCharId"]!.GetValue<int>()==row.Id&&mail["Items"]!.AsArray().Any(item=>item!["ItemId"]!.GetValue<long>()==WorldTreeStory.Reward)).ToArray();
            check(leafLetters.Sum(mail=>mail!["Items"]!.AsArray().Where(item=>item!["ItemId"]!.GetValue<long>()==WorldTreeStory.Reward).Sum(item=>item!["Count"]!.GetValue<long>()))==30,"original thirty cleared waves create exactly thirty daily leaves in durable letters");
            var reload=new CharStore(cfg,log,output);check(JsonNode.DeepEquals(JsonNode.Parse(reload.ReadNativeDocument("auction-mailbox")!),Market()),"native defense completion and leaf limit survive a separate MySQL reader");
            File.WriteAllText(Path.Combine(output,"defense-native-waves.json"),JsonSerializer.Serialize(new{passed=true,studies,placements,trace,
                scope="native command contracts, original server-owned research/cost/roster and synthetic valid wave reports; not actual graphical tower-defense battle"},new JsonSerializerOptions{WriteIndented=true}));
        });
        test("native defense daily entries and original additional-entry ticket never duplicate",()=>
        {
            for(int entry=1;entry<FestivalRules.SongDaily;entry++)
            {
                Send(1955,Action(2));check(Accepted(1955),"remaining original daily participation can prepare once");
                Send(1955,Action(3));check(Accepted(1955)&&Song()["Play"]!.GetValue<Guid>()==Guid.Empty,"explicit first-wave exit closes without inventing a victory");
            }
            var before=Festival().ToJsonString();Send(1955,Action(2));check(!Accepted(1955)&&Festival().ToJsonString()==before,"daily participation cap cannot be exceeded by repeated native prepare");
            var add=store.AddInventoryItem(account,row.Id,490026072,1);player.Selected=add.Row!;
            var ticket=new byte[19];BitConverter.GetBytes((ushort)add.Slot).CopyTo(ticket,0);BitConverter.GetBytes(490026072u).CopyTo(ticket,7);
            Send(507,ticket);check(Accepted(507)&&Song()["BonusEntries"]!.GetValue<int>()==1&&!CharStore.GetInventory(player.Selected!).Any(item=>item.ItemId==490026072),"native additional-entry ticket consumes its actual slot and grants one account attempt");
            Send(507,ticket);check(Song()["BonusEntries"]!.GetValue<int>()==1,"same emptied ticket slot cannot grant another participation");
            Send(1955,Action(2));check(Accepted(1955)&&Song()["Entries"]!.GetValue<int>()==FestivalRules.SongDaily+1,"one original bonus attempt can prepare exactly one additional run");Send(1955,Action(3));
        });
        online.TryRemove(row.Id,out _);
    }
}
