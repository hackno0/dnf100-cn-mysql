using System.Collections.Concurrent;
using System.Reflection;
using System.Text.Json;
using System.Text.Json.Nodes;
using FreshRoot;

internal static class SkillRankCatalogAuditCases
{
    internal static void Run(AppConfig cfg,CharStore store,FileLog log,string output,GameServer game,ConcurrentDictionary<int,GameSession> online,
        Action<string,Action> test,Action<bool,string> check,Func<GameSession,ushort,byte[],Task> dispatch,Func<GameSession,List<(byte Class,ushort Op,byte[] Body)>> frames)
    {
        string suffix=Guid.NewGuid().ToString("N")[..8];
        using var raw=typeof(SkillBranches).Assembly.GetManifestResourceStream("FreshRoot.all-job-skills.json")!;using var catalog=JsonDocument.Parse(raw);
        var metadata=catalog.RootElement.EnumerateObject().ToDictionary(job=>int.Parse(job.Name),job=>job.Value.EnumerateObject().Select(skill=>int.Parse(skill.Name)).Order().ToArray());
        var commit=typeof(CharStore).GetMethod("CommitCharacterState",BindingFlags.Instance|BindingFlags.NonPublic,null,[typeof(CharRow),typeof(string)],null)!;
        var failures=new List<object>();var skipped=new List<object>();long learned=0,refunded=0,candidates=0,definitions=0;
        var selected=new List<object>();
        string? profileFilter=Environment.GetEnvironmentVariable("CN100_AUDIT_SKILL_PROFILE");
        test("original skills across every native job and supported awakening profile learn and refund exact SP or TP",()=>
        {
            foreach(int job in Enumerable.Range(0,16))
            {
                string account="rank"+job+suffix;store.CreateAccount(account,"synthetic-skill-rank-catalog");var role=store.CreateCharacter(account,"阶"+job+suffix,job,0,0)!;role=store.SetLevel(account,role.Id,100)!;
                foreach(int branch in Enumerable.Range(0,6).Where(branch=>branch==0||job is not (9 or 10)&&SkillBranches.HasBranch(job,branch)))
                foreach(int stage in branch==0&&job is not (9 or 10)?new[]{0}:new[]{0,1,2,3})
                {
                    if(stage>0&&AwakeningProfiles.Get(job,branch,stage)==null)continue;
                    if(profileFilter!=null&&profileFilter!=$"{job}:{branch}:{stage}")continue;
                    byte grow=(byte)((stage<<4)|branch);var current=store.FindCharacter(role.Id)!;var initial=JsonNode.Parse(current.StateJson)!.AsObject();initial["grow_type"]=grow;
                    initial["skills"]=JsonSerializer.SerializeToNode(SkillBranches.Initial(grow,100,job));initial["sp_spent"]=0;
                    current=(CharRow)commit.Invoke(store,[current,initial.ToJsonString()])!;
                    var player=new GameSession{Authed=true,Account=account,Selected=current,Roster=store.ListCharacters(account),Stream=new MemoryStream(),Phase="Town",Town=38,Area=1,GamePort=10019};online.TryRemove(role.Id,out _);online.TryAdd(role.Id,player);
                    var floors=CharStore.GetSkills(current);var stack=new List<int>();
                    void Send(int id,bool refund)
                    {
                        var body=new byte[7];body[1]=1;BitConverter.GetBytes((ushort)id).CopyTo(body,2);body[4]=(byte)(refund?1:0);body[5]=1;
                        ((MemoryStream)player.Stream!).SetLength(0);dispatch(player,29,body).GetAwaiter().GetResult();
                    }
                    bool Accepted()=>frames(player).Last(frame=>frame.Class==1&&frame.Op==29).Body[0]==1;
                    var pending=new HashSet<int>();
                    foreach(int id in metadata[job])
                    {
                        definitions++;var def=SkillBranches.Get(job,id,grow);
                        if(def==null||id==FixedSkillLevels.BasicAttack||id==FixedSkillLevels.Awakening(job,grow)||ExpertJobs.IsSkill(id)||
                            SkillCatalog.Cap(def,100)<=floors.GetValueOrDefault(id).Level)continue;
                        pending.Add(id);candidates++;
                    }
                    while(pending.Count>0)
                    {
                        var eligible=pending.Where(id=>
                        {
                            var def=SkillBranches.Get(job,id,grow)!;var skills=CharStore.GetSkills(player.Selected!);
                            for(int index=0;index+1<def.Prereq.Length;index+=2)if(skills.GetValueOrDefault(def.Prereq[index]).Level<def.Prereq[index+1])return false;
                            return def.UsesTp?CharStore.AvailableTp(player.Selected!)>=SkillCatalog.Cost(def,skills.GetValueOrDefault(id).Level+1):CharStore.AvailableSp(player.Selected!)>=SkillCatalog.Cost(def,skills.GetValueOrDefault(id).Level+1);
                        }).OrderBy(id=>SkillBranches.Get(job,id,grow)!.RequiredLevel).ThenBy(id=>id).ToArray();
                        if(eligible.Length==0)break;
                        bool advanced=false;
                        foreach(int id in eligible)
                        {
                            var before=player.Selected!;var old=CharStore.GetSkills(before).GetValueOrDefault(id);var def=SkillBranches.Get(job,id,grow)!;
                            long sp=CharStore.GetSpSpent(before);int tp=CharStore.AvailableTp(before);long cost=AwakeningSp.Cost(AwakeningSp.Enabled(before),job,id,def,old.Level+1);
                            // Earlier rows of this same native batch observation
                            // may have spent the last points. Recheck the current
                            // actual budget before expecting another acceptance.
                            if(def.UsesTp?tp<cost:CharStore.AvailableSp(before)<cost)continue;
                            Send(id,false);
                            if(!Accepted()){failures.Add(new{job,branch,stage,id,reason="declared affordable one-rank native learn was rejected"});pending.Remove(id);continue;}
                            learned++;stack.Add(id);advanced=true;
                            check(CharStore.GetSkills(player.Selected!).GetValueOrDefault(id).Level==old.Level+1,"original native learn persists exactly one rank");
                            check(def.UsesTp?CharStore.GetSpSpent(player.Selected!)==sp&&CharStore.AvailableTp(player.Selected!)==tp-cost:
                                CharStore.GetSpSpent(player.Selected!)==sp+cost&&CharStore.AvailableTp(player.Selected!)==tp,"original native rank charges exact declared SP or TP independently");
                            if(CharStore.GetSkills(player.Selected!).GetValueOrDefault(id).Level>=SkillCatalog.Cap(def,100))pending.Remove(id);
                        }
                        if(!advanced)break;
                    }
                    foreach(int id in pending)skipped.Add(new{job,branch,stage,id,reason="not affordable together or prerequisite not in the learned fixture"});
                    foreach(int id in stack.AsEnumerable().Reverse())
                    {
                        var before=player.Selected!;var old=CharStore.GetSkills(before).GetValueOrDefault(id);var def=SkillBranches.Get(job,id,grow)!;long sp=CharStore.GetSpSpent(before);int tp=CharStore.AvailableTp(before);
                        long cost=AwakeningSp.Cost(AwakeningSp.Enabled(before),job,id,def,old.Level);Send(id,true);
                        if(!Accepted()){failures.Add(new{job,branch,stage,id,reason="reverse-order refund rejected after valid original purchase"});continue;}
                        refunded++;check(CharStore.GetSkills(player.Selected!).GetValueOrDefault(id).Level==old.Level-1,"reverse native refund restores exactly one original rank");
                        check(def.UsesTp?CharStore.GetSpSpent(player.Selected!)==sp&&CharStore.AvailableTp(player.Selected!)==tp+cost:
                            CharStore.GetSpSpent(player.Selected!)==sp-cost&&CharStore.AvailableTp(player.Selected!)==tp,"reverse native refund restores its exact original SP or TP cost");
                    }
                    var restored=CharStore.GetSkills(player.Selected!);
                    if(!restored.OrderBy(pair=>pair.Key).SequenceEqual(floors.OrderBy(pair=>pair.Key))||CharStore.GetSpSpent(player.Selected!)!=0)
                    {
                        var difference=restored.Keys.Union(floors.Keys).Where(id=>restored.GetValueOrDefault(id)!=floors.GetValueOrDefault(id)).Select(id=>new{id,
                            expectedRank=floors.GetValueOrDefault(id).Level,expectedSlot=floors.GetValueOrDefault(id).Slot,
                            actualRank=restored.GetValueOrDefault(id).Level,actualSlot=restored.GetValueOrDefault(id).Slot}).ToArray();
                        File.WriteAllText(Path.Combine(output,"skill-rank-restore-difference.json"),JsonSerializer.Serialize(new{job,branch,stage,difference,spent=CharStore.GetSpSpent(player.Selected!),stack},new JsonSerializerOptions{WriteIndented=true}));
                    }
                    check(restored.OrderBy(pair=>pair.Key).SequenceEqual(floors.OrderBy(pair=>pair.Key))&&CharStore.GetSpSpent(player.Selected!)==0,"all valid rank purchases unwind to the complete original free profile");
                    check(new CharStore(cfg,log,output).FindCharacter(role.Id)!.StateJson==player.Selected!.StateJson,"original profile skill state survives an independent MySQL reader");
                    selected.Add(new{job,branch,stage,purchased=stack.Count});online.TryRemove(role.Id,out _);
                    File.WriteAllText(Path.Combine(output,"skill-rank-catalog.json"),JsonSerializer.Serialize(new{completed=false,candidates,definitions,learned,refunded,selected,failures,skipped},new JsonSerializerOptions{WriteIndented=true}));
                }
            }
            File.WriteAllText(Path.Combine(output,"skill-rank-catalog.json"),JsonSerializer.Serialize(new{completed=true,passed=failures.Count==0,candidates,definitions,learned,refunded,selected,failures,skipped},new JsonSerializerOptions{WriteIndented=true}));
            check(failures.Count==0,"all selected affordable original native skill ranks and refunds succeed without a runtime or point discrepancy; failures="+failures.Count);
        });
    }
}
