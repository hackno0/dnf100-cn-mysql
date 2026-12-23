using System.Collections.Concurrent;
using System.Text.Json;
using FreshRoot;

internal static class SkillAuditCases
{
    internal static void Run(AppConfig cfg,CharStore store,FileLog log,string output,GameServer game,
        ConcurrentDictionary<int,GameSession> online,Action<string,Action> test,Action<bool,string> check,
        Func<GameSession,ushort,byte[],Task> dispatch,
        Func<GameSession,List<(byte Class,ushort Op,byte[] Body)>> frames)
    {
        string suffix=Guid.NewGuid().ToString("N")[..8];var coverage=new List<object>();var failures=new List<object>();
        int jobs=0,branches=0,learned=0,refunded=0,resets=0;
        static byte[] Learn(int skill,bool refund) {
            var body=new byte[7];body[1]=1;BitConverter.GetBytes((ushort)skill).CopyTo(body,2);body[4]=(byte)(refund?1:0);body[5]=1;return body;
        }
        int Candidate(CharRow row) {
            var skills=CharStore.GetSkills(row);byte grow=CharStore.GetGrowType(row);
            return Enumerable.Range(1,2000).FirstOrDefault(id=>{
                var def=SkillBranches.Get(row.Job,id,grow);
                if(def==null||def.UsesTp||SkillCatalog.Cap(def,100)<=skills.GetValueOrDefault(id).Level||id==FixedSkillLevels.BasicAttack||
                    id==FixedSkillLevels.Awakening(row.Job,grow)||ExpertJobs.IsSkill(id))return false;
                for(int at=0;at+1<def.Prereq.Length;at+=2)if(skills.GetValueOrDefault(def.Prereq[at]).Level<def.Prereq[at+1])return false;
                return true;
            });
        }
        GameSession Session(CharRow row)=>new(){Authed=true,Account=row.AccountId,Selected=row,Roster=store.ListCharacters(row.AccountId),
            Stream=new MemoryStream(),Phase="Town",Town=1,Area=1,GamePort=10019};
        test("every playable base job and branch learns refunds and resets native skills",()=>{
            for(int job=0;job<16;job++) {
                jobs++;string account="sk"+job.ToString("X")+suffix;store.CreateAccount(account,"synthetic-skills-only");
                foreach(int branch in Enumerable.Range(0,6).Where(branch=>branch==0||job is not (9 or 10)&&SkillBranches.HasBranch(job,branch))) {
                    branches++;var row=store.CreateCharacter(account,"技"+job.ToString("X")+branch+suffix,job,branch,(byte)branch)!;
                    row=store.SetLevel(account,row.Id,100)!;var session=Session(row);online.TryAdd(row.Id,session);
                    int id=Candidate(row);
                    if(id==0){failures.Add(new{job,branch,reason="no learnable skill"});continue;}
                    var def=SkillBranches.Get(job,id,(byte)branch)!;var skills=CharStore.GetSkills(row);int old=skills.GetValueOrDefault(id).Level;long sp=CharStore.GetSpSpent(row);
                    dispatch(session,29,Learn(id,false)).GetAwaiter().GetResult();
                    if(!frames(session).Any(frame=>frame.Class==1&&frame.Op==29&&frame.Body[0]==1)){failures.Add(new{job,branch,id,reason="valid learn rejected"});continue;}
                    learned++;long cost=AwakeningSp.Cost(AwakeningSp.Enabled(row),job,id,def,old+1);
                    check(CharStore.GetSkills(session.Selected!).GetValueOrDefault(id).Level==old+1&&CharStore.GetSpSpent(session.Selected!)==sp+cost,$"job {job} branch {branch} exact rank and SP increase");
                    ((MemoryStream)session.Stream!).SetLength(0);dispatch(session,29,Learn(id,true)).GetAwaiter().GetResult();refunded++;
                    check(CharStore.GetSkills(session.Selected!).GetValueOrDefault(id).Level==old&&CharStore.GetSpSpent(session.Selected!)==sp,$"job {job} branch {branch} exact refund preserves free floor");
                    dispatch(session,29,Learn(id,false)).GetAwaiter().GetResult();dispatch(session,483,[0,0]).GetAwaiter().GetResult();resets++;
                    var reset=CharStore.GetSkills(session.Selected!);
                    check(CharStore.GetSpSpent(session.Selected!)==0&&reset.Values.Select(skill=>skill.Slot).Distinct().Count()==reset.Count,$"job {job} branch {branch} reset preserves unique native slots");
                    check(new CharStore(cfg,log,output).FindCharacter(row.Id)!.StateJson==session.Selected!.StateJson,$"job {job} branch {branch} durable complete skill state");
                    coverage.Add(new{job,branch,skill=id,cost});online.TryRemove(row.Id,out _);
                }
            }
            File.WriteAllText(Path.Combine(output,"skill-job-coverage.json"),JsonSerializer.Serialize(new{jobs,branches,learned,refunded,resets,coverage,failures},new JsonSerializerOptions{WriteIndented=true}));
            check(failures.Count==0,"all actual job and branch combinations have accepted native skill coverage");
        });
        test("replaced native game connection cannot buy or reset skills",()=>{
            string account="staleskill"+suffix;store.CreateAccount(account,"synthetic-stale-skill");
            var row=store.CreateCharacter(account,"旧技"+suffix,0,0,0)!;row=store.SetLevel(account,row.Id,100)!;
            var current=Session(row);var stale=Session(row);online.TryAdd(row.Id,current);int id=Candidate(row);
            dispatch(stale,29,Learn(id,false)).GetAwaiter().GetResult();
            check(store.FindCharacter(row.Id)!.StateJson==row.StateJson,"stale session cannot persist another skill rank");
            dispatch(current,29,Learn(id,false)).GetAwaiter().GetResult();stale.Selected=current.Selected;var paid=current.Selected!;
            dispatch(stale,483,[0,0]).GetAwaiter().GetResult();
            check(store.FindCharacter(row.Id)!.StateJson==paid.StateJson,"stale connection cannot erase the current session's paid tree");online.TryRemove(row.Id,out _);
        });
    }
}
