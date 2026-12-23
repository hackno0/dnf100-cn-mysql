using System.Collections.Concurrent;
using System.Reflection;
using System.Runtime.ExceptionServices;
using System.Text.Json;
using System.Text.RegularExpressions;
using FreshRoot;

internal static class ContractAuditCases
{
    internal static void Run(AppConfig cfg,CharStore store,FileLog log,string output,GameServer game,
        ConcurrentDictionary<int,GameSession> online,Action<string,Action> test,Action<bool,string> check)
    {
        string source="100CN/02-开发源码/精灵的诗歌/src/FreshRoot";
        var opcodes=Directory.EnumerateFiles(source,"GameServer*.cs",SearchOption.AllDirectories)
            .SelectMany(file=>Regex.Matches(File.ReadAllText(file),@"\bcase\s+(\d+)\s*(?:when\b[^:]+)?:").Select(match=>uint.Parse(match.Groups[1].Value)))
            .Where(value=>value<=ushort.MaxValue).Select(value=>(ushort)value).Distinct().Order().ToArray();
        var failures=new List<object>();var cases=new List<object>();int tested=0,expectedExits=0;
        var entry=typeof(GameServer).GetMethod("DispatchAsync",BindingFlags.Instance|BindingFlags.NonPublic)!;
        var actor=store.ListAllCharacters().First(row=>row.AccountId=="audit100a");
        bool extended=Environment.GetEnvironmentVariable("CN100_AUDIT_EXTENDED_CONTRACTS")=="1";
        var phases=extended?new[]{"Unauthenticated","CharacterList","Town","StaleTown","DungeonSelect","Dungeon"}:new[]{"CharacterList","Town","Dungeon"};
        var patterns=extended?new[]{"zero","ones","high-length"}:new[]{"zero"};
        foreach(string phase in phases) {
            foreach(ushort opcode in opcodes)foreach(int size in new[]{0,1,2,3,4,7,8,11,15,16,19,31})foreach(string pattern in patterns) {
                actor=store.FindCharacter(actor.Id)!;online.Clear();
                bool dungeon=phase is "DungeonSelect" or "Dungeon";
                var session=new GameSession{Authed=phase!="Unauthenticated",Account=phase=="Unauthenticated"?null:actor.AccountId,
                    Selected=phase is "CharacterList" or "Unauthenticated"?null:actor,
                    Roster=phase=="Unauthenticated"?[]:store.ListCharacters(actor.AccountId),Stream=new MemoryStream(),Phase=phase=="StaleTown"?"Town":phase,
                    Town=1,Area=1,GamePort=10019,DungeonId=dungeon&&extended?3u:0,MapId=dungeon&&extended?76121u:0};
                if(session.Selected!=null&&phase!="StaleTown")online.TryAdd(actor.Id,session);
                var body=new byte[size];
                if(pattern=="ones")Array.Fill(body,(byte)255);
                if(pattern=="high-length"&&size>0){Array.Fill(body,(byte)127);body[0]=0;}
                string? failure=null;
                try {
                    var task=(Task)entry.Invoke(game,[session.Stream,session,"audit-contract",opcode,body])!;
                    task.GetAwaiter().GetResult();
                }catch(Exception error) {
                    var actual=error is TargetInvocationException&&error.InnerException!=null?error.InnerException:error;
                    if(opcode==3&&actual is IOException&&actual.Message=="client exit (op3)")expectedExits++;
                    else {
                        failure=actual.GetType().Name;
                        failures.Add(new{phase,opcode,size,pattern,error=failure,message=actual.Message,stack=actual.StackTrace});
                    }
                }
                tested++;
                cases.Add(new{phase,opcode,size,pattern,error=failure,replyBytes=((MemoryStream)session.Stream!).Length});
                if(tested%100==0) {
                    File.WriteAllText(Path.Combine(output,"contract-progress.json"),JsonSerializer.Serialize(new{tested,failures=failures.Count,phase,opcode,size}));
                    Console.WriteLine($"Contract progress: {tested}, exceptions: {failures.Count}");
                }
            }
        }
        File.WriteAllText(Path.Combine(output,extended?"contract-extended-results.json":"contract-results.json"),JsonSerializer.Serialize(new{tested,expectedExits,opcodes,cases,failures},new JsonSerializerOptions{WriteIndented=true}));
        test("native request boundaries retain a functioning session across ingress opcodes",()=>
            check(failures.Count==0,$"{tested} empty/truncated/default requests must not cause unhandled runtime exceptions"));
    }
}
