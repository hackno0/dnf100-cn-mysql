using System.IO.Compression;
using System.Text.Json;
using System.Text.Json.Nodes;
using FreshRoot;

internal static class QuestRewardCatalogCases
{
    internal static void Run(AppConfig cfg,CharStore store,FileLog log,string output,Action<string,Action> test,Action<bool,string> check)
    {
        using var resource=typeof(QuestRewards).Assembly.GetManifestResourceStream("FreshRoot.quest-rewards.json.gz")!;
        using var raw=new GZipStream(resource,CompressionMode.Decompress);using var data=JsonDocument.Parse(raw);
        var entries=data.RootElement.GetProperty("Quests").EnumerateObject().ToDictionary(pair=>uint.Parse(pair.Name),pair=>pair.Value.Deserialize<QuestRewards.QuestEntry>()!);
        var baseline=store.ListAllCharacters().First();var failures=new List<object>();long cases=0,invalidChoices=0;
        test("quest reward fixed and selected items match every native job and branch",()=>{
            for(int job=0;job<16;job++)foreach(int branch in Enumerable.Range(0,6).Where(branch=>branch==0||job is not (9 or 10)&&SkillBranches.HasBranch(job,branch)))
            foreach(int level in new[]{1,50,100}) {
                var state=JsonNode.Parse(baseline.StateJson)!.AsObject();state["grow_type"]=branch;state["job"]=job;
                var row=baseline with {Job=job,Level=level,StateJson=state.ToJsonString()};
                foreach(var (id,entry) in entries) {
                    bool Match(long[] item)=>item.Length>=4&&(item[2]<0||item[2]==job)&&(item[3]<0||item[3]==branch);
                    var fixedItems=(entry.Fix??[]).Where(Match).Where(item=>item[0]>0&&item[1]>0).Select(item=>(Item:item[0],Count:item[1])).ToList();
                    var choices=(entry.Sel??[]).Where(Match).ToArray();int count=Math.Max(1,choices.Length);
                    for(int selection=0;selection<count;selection++) {
                        cases++;var result=QuestRewards.Resolve(row,id,choices.Length==0?ushort.MaxValue:(ushort)selection);
                        bool impossible=entry.Sel is {Length:>0}&&choices.Length==0&&fixedItems.Count==0;
                        if(impossible) {if(result!=null)failures.Add(new{id,job,branch,level,selection,reason="ineligible selectable reward incorrectly resolves"});continue;}
                        var expected=new List<(long Item,long Count)>(fixedItems);if(choices.Length>0)expected.Add((choices[selection][0],choices[selection][1]));
                        if(result==null||!result.Value.Items.SequenceEqual(expected))failures.Add(new{id,job,branch,level,selection,reason="resolved reward diverges from eligible original fixed/choice rows"});
                    }
                    if(choices.Length>0) {
                        invalidChoices++;
                        if(QuestRewards.Resolve(row,id,ushort.MaxValue)!=null)failures.Add(new{id,job,branch,level,reason="unspecified selectable reward accepted"});
                    }
                }
            }
            File.WriteAllText(Path.Combine(output,"quest-reward-catalog.json"),JsonSerializer.Serialize(new{entries=entries.Count,cases,invalidChoices,failures},new JsonSerializerOptions{WriteIndented=true}));
            check(failures.Count==0,"all 2899 original quest reward entries preserve eligible job/branch selection and reject missing choices");
        });
        test("unavailable historical reward templates cannot become current quest offers",()=>{
            using var index=JsonDocument.Parse(File.ReadAllBytes("artifacts/full-audit/resources/item-display-index.json"));
            var items=index.RootElement.GetProperty("items").EnumerateArray().Select(row=>row.GetProperty("id").GetInt64()).ToHashSet();
            var unknown=entries.SelectMany(pair=>(pair.Value.Fix??[]).Concat(pair.Value.Sel??[]).Where(row=>row.Length>=2&&row[0]>0&&row[1]>0).Select(row=>new{quest=pair.Key,item=row[0],count=row[1]}))
                .Where(row=>!items.Contains(row.item)).ToArray();
            var source=JsonDocument.Parse(File.ReadAllBytes("artifacts/full-audit/catalogs/runtime-quests.json"));
            var quests=source.RootElement.EnumerateArray().ToDictionary(row=>row.GetProperty("Id").GetUInt32());
            var offered=new List<object>();
            foreach(uint id in unknown.Select(row=>row.quest).Distinct()) {
                var definition=quests[id];var previous=definition.GetProperty("Previous").EnumerateArray().Select(row=>row.GetUInt32()).ToArray();
                for(int job=0;job<16;job++)foreach(int branch in Enumerable.Range(0,6).Where(branch=>branch==0||job is not (9 or 10)&&SkillBranches.HasBranch(job,branch))) {
                    int min=definition.GetProperty("Min").GetInt32();int level=Math.Clamp(min,1,100);
                    var state=JsonNode.Parse(baseline.StateJson)!.AsObject();state["job"]=job;state["grow_type"]=branch;
                    state["completed_quests"]=JsonSerializer.SerializeToNode(previous);
                    var role=baseline with {Job=job,Level=level,StateJson=state.ToJsonString()};
                    if(QuestCatalog.CanAccept(role,id,store.ActivitySwitches))offered.Add(new{id,job,branch,level});
                }
            }
            File.WriteAllText(Path.Combine(output,"quest-reward-definitions.json"),JsonSerializer.Serialize(new{unknown,historicalClosed=unknown.Length>0&&offered.Count==0,offered},new JsonSerializerOptions{WriteIndented=true}));
            check(offered.Count==0,"missing historical/title/event reward templates are excluded by the current version's actual quest offer rules");
        });
    }
}
