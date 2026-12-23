using System.Collections.Concurrent;
using System.Reflection;
using System.Text.Json;
using System.Text.Json.Nodes;
using FreshRoot;

internal static class StoryEntryAuditCases
{
    internal static void Run(AppConfig cfg,CharStore store,FileLog log,string output,GameServer game,ConcurrentDictionary<int,GameSession> online,
        Action<string,Action> test,Action<bool,string> check,Func<GameSession,ushort,byte[],Task> dispatch,Func<GameSession,List<(byte Class,ushort Op,byte[] Body)>> frames,bool battle=false,bool scenes=false)
    {
        string suffix=Guid.NewGuid().ToString("N")[..8];var roles=new Dictionary<int,CharRow>();
        using var raw=typeof(QuestCatalog).Assembly.GetManifestResourceStream("FreshRoot.quest-catalog.json")!;using var catalog=JsonDocument.Parse(raw);
        var metadata=catalog.RootElement.EnumerateArray().ToDictionary(entry=>entry.GetProperty("Id").GetUInt32(),entry=>entry.Clone());
        var origins=new Dictionary<uint,(uint Town,uint Area)>();
        for(uint town=0;town<=200;town++)for(uint area=0;area<=60;area++)if(StoryEntry.At(town,area) is {} gate)origins.TryAdd(gate.Id,(town,area));
        var commit=typeof(CharStore).GetMethod("CommitCharacterState",BindingFlags.Instance|BindingFlags.NonPublic,null,[typeof(CharRow),typeof(string)],null)!;
        var admitted=new List<object>();var rejected=new List<object>();var specialized=new List<object>();var unexpected=new List<object>();int observed=0;
        var battleRuns=new List<StoryBattleAudit.Observation>();
        CharRow Role(int job)
        {
            if(roles.TryGetValue(job,out var row))return row;
            string account="storyentry"+job+suffix;store.CreateAccount(account,"synthetic-native-story-admission");row=store.CreateCharacter(account,"入"+job+suffix,job,0,0)!;
            row=store.SetLevel(account,row.Id,100)!;row=store.SetTutorialFinished(account,row.Id)!;row=store.SetGold(account,row.Id,500000000)!;roles[job]=row;return row;
        }
        void Prerequisites(uint id,HashSet<uint> done,HashSet<uint> visiting)
        {
            if(!visiting.Add(id)||!metadata.TryGetValue(id,out var entry))return;
            foreach(uint prior in entry.GetProperty("Previous").EnumerateArray().Select(value=>value.GetUInt32()))
            {Prerequisites(prior,done,visiting);done.Add(prior);}
            if(entry.TryGetProperty("AnswerParent",out var answer)&&answer.GetUInt32()>0)done.Add(answer.GetUInt32());
        }
        void Write(bool complete)
        {
            File.WriteAllText(Path.Combine(output,scenes?"story-scene-observations.json":battle?"story-battle-observations.json":"story-entry-observations.json"),JsonSerializer.Serialize(new{completed=complete,observed,admitted,rejected,specialized,unexpected,battleRuns,
                interpretation="Synthetic prerequisite and active-quest fixtures exercise native C16/C37 and original room contracts. Rejected candidates need route-specific review and are not counted as failed playable quests. This does not validate story fights or hand-ins."},new JsonSerializerOptions{WriteIndented=true}));
        }
        test("original story layout admission observations retain exact native room contracts",()=>
        {
            foreach(var route in SirocoQuestChain.Layouts.Value.Where(route=>route.Quest>0).OrderBy(route=>route.Quest))
            {
                if(scenes&&!StoryBattleAudit.NeedsScene(route))continue;
                observed++;
                if(!metadata.TryGetValue(route.Quest,out var definition))
                {specialized.Add(new{route.Quest,route.Dungeon,reason="layout has a dedicated generated quest definition"});continue;}
                uint parent=EpicQuests.ParentOf(route.Quest);var done=new HashSet<uint>();Prerequisites(route.Quest,done,[]);if(parent>0)Prerequisites(parent,done,[]);
                if(parent>0&&EpicQuests.NeedsAllSteps(parent))foreach(uint prior in EpicQuests.RequiredSubs(parent).TakeWhile(id=>id!=route.Quest))done.Add(prior);
                done.Remove(route.Quest);done.Remove(parent);var active=parent>0?new List<uint>{parent,route.Quest}:new List<uint>{route.Quest};
                EpicQuests.AddNextSteps(active,done);
                CharRow? prepared=null;StoryEntry.Door? door=null;
                for(int job=0;job<16&&prepared==null;job++)foreach(int branch in Enumerable.Range(0,6).Where(branch=>branch==0||SkillBranches.HasBranch(job,branch)))
                {
                    for(int stage=0;stage<=3;stage++)
                    {
                        var basis=Role(job);var state=JsonNode.Parse(basis.StateJson)!.AsObject();state["grow_type"]=(stage<<4)|branch;state["accepted_quests"]=JsonSerializer.SerializeToNode(active);state["completed_quests"]=JsonSerializer.SerializeToNode(done);
                        var candidate=basis with{StateJson=state.ToJsonString()};if(!QuestCatalog.CharacterEligible(candidate,route.Quest))continue;
                        var entry=StoryEntry.ForSelection(candidate,route.Dungeon)??StoryEntry.Linked(route.Dungeon);
                        if(entry==null && route.Dungeon is 10 or 11)
                            entry=new(185,17,0,0,3,-1,[],[],0,1); // Fixture origin for the dedicated native SkyCastle gate.
                        if(entry==null)continue;
                        prepared=candidate;door=entry;break;
                    }
                    if(prepared!=null)break;
                }
                if(prepared==null||door==null)
                {specialized.Add(new{route.Quest,route.Dungeon,reason="no ordinary WDM admission or no matching ordinary profession route"});continue;}
                bool episode=route.Dungeon==5346 && route.Quest is 8666 or 8667 or 8668;
                if(!episode && SpecialDungeons.Find(route.Dungeon)!=null||AeternaStory.Linked(route.Dungeon)!=null||NeoDimensionCN.Dungeon(route.Dungeon)||AbaddonCN.Is(route.Dungeon)||
                    RubyFloor03.Managed(route.Dungeon)||WatcherDungeons.Handles(route.Dungeon)||DarkDimensionCN.Selectable(route.Dungeon)||GriefTowerCN.Handles(route.Dungeon)||DazzlementCN.Handles(route.Dungeon))
                {specialized.Add(new{route.Quest,route.Dungeon,reason="dedicated operation admission owns this route"});continue;}
                if(door.Gate!=0&&!origins.ContainsKey(door.Gate))
                {specialized.Add(new{route.Quest,route.Dungeon,reason="source WDM has a dedicated nonordinary town context",door.Gate});continue;}
                var origin=door.Gate==0?(Town:38u,Area:1u):origins[door.Gate];
                var actualGate=StoryEntry.At(origin.Town,origin.Area);if(actualGate?.Finished>0)done.Add(actualGate.Finished);
                if(door.Finished.Length>0)done.Add(door.Finished[0]);if(door.LockQuest>0)done.Add(door.LockQuest);
                if(route.Dungeon==10)done.Add(3167);
                var json=JsonNode.Parse(prepared.StateJson)!.AsObject();json["completed_quests"]=JsonSerializer.SerializeToNode(done);json["fatigue"]=156;json["fatigue_day"]=CharStore.FatigueDay(DateTimeOffset.UtcNow);
                json["inventory"]=new JsonArray();prepared=prepared with{StateJson=json.ToJsonString()};
                var rule=EpicQuests.DungeonEntry(route.Dungeon);var bag=CharStore.GetInventory(prepared);bool capacity=true;
                if(rule!=null)for(int index=0;index+1<rule.Cost.Length;index+=2)
                {
                    int item=rule.Cost[index],count=rule.Cost[index+1];if(item==0)continue;
                    if(!CharStore.PlaceInBag(prepared,bag,item,count,out _)){capacity=false;break;}
                }
                if(!capacity){specialized.Add(new{route.Quest,route.Dungeon,reason="original entry materials use a dedicated container"});continue;}
                json=JsonNode.Parse(prepared.StateJson)!.AsObject();json["inventory"]=JsonSerializer.SerializeToNode(bag.Select(item=>new long[]{item.Slot,item.ItemId,item.Count}));
                var old=store.FindCharacter(prepared.Id)!;prepared=(CharRow)commit.Invoke(store,[old,json.ToJsonString()])!;
                roles[prepared.Job]=prepared;var player=new GameSession{Authed=true,Account=prepared.AccountId,Selected=prepared,AcceptedQuests=CharStore.GetAcceptedQuests(prepared),Roster=store.ListCharacters(prepared.AccountId),Stream=new MemoryStream(),Phase="Town",Town=origin.Town,Area=origin.Area,GamePort=10019};online.TryRemove(prepared.Id,out _);online.TryAdd(prepared.Id,player);
                byte difficulty=door.FixedDifficulty>=0?(byte)door.FixedDifficulty:(byte)Enumerable.Range(0,5).First(value=>(door.DifficultyMask&(1<<value))!=0);
                if(rule is {Difficulty:>=0})difficulty=(byte)rule.Difficulty;
                var selection=new byte[25];BitConverter.GetBytes(route.Dungeon).CopyTo(selection,0);selection[4]=difficulty;
                try
                {
                    dispatch(player,16,selection).GetAwaiter().GetResult();
                    if(player.Phase=="DungeonSelect")
                    {
                        var expected=SirocoQuestChain.ForDungeon(route.Dungeon,CharStore.GetAcceptedQuests(prepared),prepared);
                        var info=frames(player).Last(frame=>frame.Class==0&&frame.Op==28).Body;var map=frames(player).Last(frame=>frame.Class==0&&frame.Op==29).Body;
                        check(info.Length>9&&map.Length>=7&&player.MapId>0,"admitted native story fixture publishes actual map and dungeon contracts");
                        check(player.MapId==route.First,"native admitted story selection loads the exact original quest's first room");
                        dispatch(player,37,[]).GetAwaiter().GetResult();check(player.Phase=="Dungeon","admitted original story fixture completes native first loading");
                        admitted.Add(new{route.Quest,route.Dungeon,town=origin.Town,area=origin.Area,job=prepared.Job,grow=CharStore.GetGrowType(prepared),difficulty,first=player.MapId,expected=expected?.First,selectedQuest=player.SirocoChainQuest,
                            original=player.MapId==route.First});
                        if(battle)
                        {
                            var result=StoryBattleAudit.Traverse(game,player,dispatch,scenes);battleRuns.Add(result);
                            if(result.State is "completed" or "objective")check(true,"native original story combat traversal reaches its actual goal and returns");
                            if(result.State=="blocked")Console.WriteLine($"STORY REVIEW quest={route.Quest} dungeon={route.Dungeon} map={result.LastMap} detail={result.Detail}");
                        }
                    }
                    else rejected.Add(new{route.Quest,route.Dungeon,town=origin.Town,area=origin.Area,job=prepared.Job,grow=CharStore.GetGrowType(prepared),difficulty,phase=player.Phase,
                        storyGate=StoryEntry.Check(player,door,1,difficulty),requirements=QuestCatalog.RequirementsMet(prepared,route.Quest),
                        code=frames(player).LastOrDefault(frame=>frame.Class==1&&frame.Op==16).Body});
                }
                catch(Exception error){unexpected.Add(new{route.Quest,route.Dungeon,error=error.GetBaseException().Message});}
                online.TryRemove(prepared.Id,out _);roles[prepared.Job]=store.FindCharacter(prepared.Id)!;
                if(observed%10==0)Write(false);
            }
            Write(true);check(unexpected.Count==0&&admitted.Count>(scenes?20:100),"all generated story admission observations complete without an unexpected runtime exception");
        });
    }
}
