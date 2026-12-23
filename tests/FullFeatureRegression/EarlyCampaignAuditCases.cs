using System.Collections.Concurrent;
using System.Reflection;
using System.Text.Json;
using FreshRoot;

internal static class EarlyCampaignAuditCases
{
    internal static void Run(AppConfig cfg,CharStore store,FileLog log,string output,GameServer game,
        ConcurrentDictionary<int,GameSession> online,Action<string,Action> test,Action<bool,string> check,
        Func<GameSession,ushort,byte[],Task> dispatch,Func<GameSession,List<(byte Class,ushort Op,byte[] Body)>> frames,bool later=false,bool fatigueSupport=false,bool toCap=false,bool endgame=false)
    {
        var existing=store.ListAllCharacters().SingleOrDefault(row=>row.AccountId.StartsWith("campaign",StringComparison.Ordinal));
        if(endgame && (existing is not {Level:>=100} || !CharStore.GetCompletedQuests(existing).Contains(12167u)))
            throw new InvalidOperationException("The endgame continuation requires the same already earned level100 campaign role; no replacement fixture is permitted");
        string suffix=Guid.NewGuid().ToString("N")[..8],account=existing?.AccountId??"campaign"+suffix;
        if(existing==null)store.CreateAccount(account,"synthetic-continuous-campaign");
        var original=existing??store.CreateCharacter(account,"路"+suffix,0,0,0)!;
        var player=new GameSession{Authed=true,Account=account,Roster=store.ListCharacters(account),Stream=new MemoryStream(),Phase="Roster",GamePort=10019};
        var events=new List<object>();var runs=new List<StoryBattleAudit.Observation>();var attempts=new Dictionary<(uint Quest,uint Dungeon),int>();
        string progressFile=Path.Combine(output,"early-continuous-campaign.json");
        if(existing!=null&&File.Exists(progressFile))
        {
            using var saved=JsonDocument.Parse(File.ReadAllBytes(progressFile));events.AddRange(saved.RootElement.GetProperty("events").EnumerateArray().Select(e=>(object)e.Clone()));
            runs.AddRange(saved.RootElement.GetProperty("runs").Deserialize<StoryBattleAudit.Observation[]>()??[]);
        }
        using var raw=typeof(QuestCatalog).Assembly.GetManifestResourceStream("FreshRoot.quest-catalog.json")!;using var json=JsonDocument.Parse(raw);
        var epic=json.RootElement.EnumerateArray().Where(q=>q.GetProperty("Grade").GetString()=="`[epic]`").ToDictionary(q=>q.GetProperty("Id").GetUInt32(),q=>q.GetProperty("Min").GetInt32());
        var origins=new Dictionary<uint,(uint Town,uint Area)>();for(uint town=0;town<140;town++)for(uint area=0;area<30;area++)if(StoryEntry.At(town,area) is {} gate)origins.TryAdd(gate.Id,(town,area));
        var npcGate=typeof(GameServer).GetMethod("NpcQuestSession",BindingFlags.NonPublic|BindingFlags.Instance)!;
        var shopOffers=(LevelShops.Offer[])typeof(LevelShops).GetMethod("Load",BindingFlags.NonPublic|BindingFlags.Static)!.Invoke(null,null)!;
        var vendorLocations=new Dictionary<uint,(uint Town,uint Area)>{{1,(38,0)},{42,(43,0)},{57,(6,3)},{4,(39,3)},{65,(9,1)},{11,(40,1)},{124,(11,1)},{154,(17,1)},{29,(40,0)},{13,(40,1)},{72,(38,5)},{126,(11,0)},{5,(39,4)},{610,(54,0)},{77,(14,1)}};
        var destinations=((uint Quest,uint Town,uint Area,int X,int Y,int XRange,int YRange)[])typeof(LevelStory).GetField("Destinations",BindingFlags.NonPublic|BindingFlags.Static)!.GetValue(null)!;
        void Send(ushort op,byte[] body){((MemoryStream)player.Stream!).SetLength(0);dispatch(player,op,body).GetAwaiter().GetResult();}
        void Quest(ushort op,uint id,ushort choice=ushort.MaxValue){var b=new byte[op==31?4:6];b[0]=(byte)op;BitConverter.GetBytes((ushort)id).CopyTo(b,2);if(op==34)BitConverter.GetBytes(choice).CopyTo(b,4);Send(op,b);}
        void Trace(string action,uint quest=0,object? detail=null){events.Add(new{action,quest,level=player.Selected!.Level,experience=CharStore.GetExp(player.Selected),fatigue=CharStore.GetFatigue(player.Selected),detail});Write(false);}
        void Write(bool completed)=>File.WriteAllText(Path.Combine(output,"early-continuous-campaign.json"),JsonSerializer.Serialize(new{
            completed,level=player.Selected?.Level,completedQuests=player.Selected==null?[]:CharStore.GetCompletedQuests(player.Selected),active=player.Selected==null?[]:CharStore.GetAcceptedQuests(player.Selected),
            events,runs,fatigueSupport,toCap,endgame,inventory=player.Selected==null?[]:CharStore.GetInventory(player.Selected).Select(i=>new{i.Slot,i.ItemId,i.Count}),scope=fatigueSupport?
                "Same role retains its actual previous progression. Only fatigue potions may be supplied through owned GM mail/native claim/use, with original limits. No imposed levels experience quest flags or quest materials. Synthetic town/NPC contexts and native combat reports are not graphical natural combat.":
                "One newly created role; original tutorial and native quest/combat reports with MySQL. No imposed level, quest flags, materials or fatigue resets. Town/NPC contexts are synthetic; combat reports are not graphical natural combat."},new JsonSerializerOptions{WriteIndented=true}));
        bool VisitNpc(uint id)
        {
            var current=(player.Town,player.Area);
            foreach(var location in new[]{current}.Concat(Enumerable.Range(0,10).SelectMany(area=>Enumerable.Range(0,140).Select(town=>((uint)town,(uint)area)))).Distinct())
            {
                player.Town=location.Item1;player.Area=location.Item2;
                if(!(bool)npcGate.Invoke(game,[player,id,false])!)continue;
                string before=player.Selected!.StateJson;Quest(33,id);if(player.Selected!.StateJson!=before){Trace("npc",id,new{player.Town,player.Area});return true;}
            }
            player.Town=current.Town;player.Area=current.Area;return false;
        }
        void PickRoom(GameSession s)
        {
            foreach(uint key in s.GroundDrops.Keys.Where(key=>!s.PickedDrops.Contains(key)).ToArray())Send(43,BitConverter.GetBytes(key));
            foreach(uint id in CharStore.GetAcceptedQuests(s.Selected!).Where(NpcQuests.Handles))
                if(s.Phase=="Dungeon"&&(bool)npcGate.Invoke(game,[s,id,false])!&&!AwakeningDialogue.Ready(s.Selected!,id))Quest(33,id);
            // 3817 is an intermediate cinematic in room 91597, before
            // the route's last boss. The parent cannot replace its C33.
            if(s.DungeonId==163&&s.MapId==91597&&s.AcceptedQuests.Contains(3817u))Quest(33,3817);
        }
        bool MakeRewardSpace(uint quest,ushort choice)
        {
            var reward=QuestRewards.Resolve(player.Selected!,quest,choice);if(reward==null)return false;
            int needed=reward.Value.Items.Where(i=>QuestRewards.IsEquipment(i.Item)||EquipmentMetadata.WornSlot(i.Item)>=0).Sum(i=>(int)i.Count);
            var bag=CharStore.GetInventory(player.Selected!);int free=32+CharStore.GetExpansionExtraSlots(player.Selected!)-bag.Count(i=>i.Slot>=9&&i.Slot<=40+CharStore.GetExpansionExtraSlots(player.Selected!));
            if(free>=needed)return false;
            var sell=bag.Where(i=>i.Slot>=9&&i.Slot<=40+CharStore.GetExpansionExtraSlots(player.Selected!)&&i.Count==1&&EquipmentMetadata.SellPrice(i.ItemId)>0&&!CharStore.LockedInBag(player.Selected!,i.Slot))
                .OrderBy(i=>EquipmentMetadata.Level(i.ItemId)).ThenBy(i=>i.Slot).Take(needed-free).ToArray();
            if(sell.Length<needed-free)return false;
            using var memory=new MemoryStream();using var w=new BinaryWriter(memory);w.Write(new byte[8]);w.Write((byte)sell.Length);
            foreach(var i in sell){w.Write((byte)0);w.Write((ushort)i.Slot);w.Write(1u);w.Write((uint)(i.Slot+1)*2);}
            player.Town=40;player.Area=2;Send(22,memory.ToArray());bool ok=frames(player).Last(f=>f.Class==1&&f.Op==22).Body[0]==1;
            if(ok)Trace("npc-sell-for-space",quest,sell.Select(i=>new{i.Slot,i.ItemId}));return ok;
        }
        bool MakeQuestCrystals(IEnumerable<uint> active)
        {
            var costs=new Dictionary<int,long>();
            foreach(uint id in active)
            {
                int[] required=QuestCollectionDrops.Get(id)?.Requirements??(NpcQuests.Handles(id)?NpcQuests.Items(id):[]);
                for(int n=0;n+1<required.Length;n+=2)costs[required[n]]=Math.Max(costs.GetValueOrDefault(required[n]),required[n+1]);
            }
            var need=costs.FirstOrDefault(c=>c.Key is >=3033 and <=3037 or 3166 or 3167 && QuestCollectionDrops.Held(player.Selected!,c.Key)<c.Value);
            if(need.Key==0)return false;
            int rarity=need.Key switch{3037=>0,>=3033 and <=3036=>1,3166=>2,3167=>3,_=>-1};
            long left=need.Value-QuestCollectionDrops.Held(player.Selected!,need.Key);
            var gear=CharStore.GetInventory(player.Selected!).Where(i=>i.Slot is >=9 and <=64&&i.Count==1&&EquipmentMetadata.Rarity(i.ItemId) is >=0 and <=4&&
                (need.Key==3037||EquipmentMetadata.Rarity(i.ItemId)==rarity)&&!CharStore.LockedInBag(player.Selected!,i.Slot)).OrderBy(i=>EquipmentMetadata.Level(i.ItemId)).Take((int)Math.Min(16,left)).ToArray();
            if(gear.Length==0&&CharStore.GetInventory(player.Selected!).Count(i=>i.Slot>=9&&i.Slot<=40+CharStore.GetExpansionExtraSlots(player.Selected!))>=32+CharStore.GetExpansionExtraSlots(player.Selected!))
                gear=CharStore.GetInventory(player.Selected!).Where(i=>i.Slot is >=9 and <=64&&i.Count==1&&EquipmentMetadata.Rarity(i.ItemId) is >=0 and <=4&&!CharStore.LockedInBag(player.Selected!,i.Slot))
                    .OrderBy(i=>EquipmentMetadata.Level(i.ItemId)).Take(1).ToArray();
            if(gear.Length==0)
            {
                var offer=shopOffers.Where(o=>o.Gear&&o.Material==0&&o.Cera==0&&o.Price>0&&o.Price<=CharStore.GetGold(player.Selected!)&&
                    EquipmentMetadata.Rarity(o.Item)==rarity&&(o.Jobs&(1<<player.Selected!.Job))!=0&&vendorLocations.ContainsKey(o.Npc)).OrderBy(o=>o.Price).FirstOrDefault();
                if(offer==null)return false;var place=vendorLocations[offer.Npc];player.Town=place.Town;player.Area=place.Area;
                var buy=new byte[17];BitConverter.GetBytes(offer.Item).CopyTo(buy,0);BitConverter.GetBytes(1u).CopyTo(buy,4);BitConverter.GetBytes(offer.Shop).CopyTo(buy,8);BitConverter.GetBytes(offer.Npc).CopyTo(buy,12);
                Send(21,buy);bool bought=frames(player).Last(f=>f.Class==1&&f.Op==21).Body[0]==1;if(bought)Trace("npc-buy-for-material",detail:new{offer.Item,offer.Price,material=need.Key});return bought;
            }
            var body=new byte[8+2*gear.Length];body[1]=body[2]=255;BitConverter.GetBytes(11u).CopyTo(body,3);body[7]=(byte)gear.Length;
            for(int n=0;n<gear.Length;n++)BitConverter.GetBytes((ushort)gear[n].Slot).CopyTo(body,8+2*n);
            player.Town=40;player.Area=1;Send(26,body);bool ok=frames(player).Last(f=>f.Class==1&&f.Op==26).Body[0]==1;
            if(ok)Trace("npc-disassemble-for-quest",detail:new{count=gear.Length,material=need.Key,held=QuestCollectionDrops.Held(player.Selected!,need.Key)});return ok;
        }
        bool SupplyFatigue()
        {
            if(!fatigueSupport||CharStore.GetFatigue(player.Selected!)>0)return false;
            foreach(long item in new long[]{416,490000031,10008145,10000541,490001940,490002419})
            {
                var held=CharStore.GetInventory(player.Selected!).FirstOrDefault(i=>i.ItemId==item&&i.Count>0);
                if(held.ItemId==0)
                {
                    ulong mail=game.GmSendMailAsync(player.Selected!.Id,account,item,1,0,"连续主线疲劳补给","只用于有标记的合成主线测试").GetAwaiter().GetResult();
                    Send(95,[1,0,0,0,..BitConverter.GetBytes(mail)]);held=CharStore.GetInventory(player.Selected!).FirstOrDefault(i=>i.ItemId==item&&i.Count>0);
                    check(held.ItemId==item,"the controlled campaign fatigue source actually enters through original GM mail and native claim");
                }
                var body=new byte[15];BitConverter.GetBytes((ushort)held.Slot).CopyTo(body,0);BitConverter.GetBytes((uint)item).CopyTo(body,7);Send(44,body);
                if(CharStore.GetFatigue(player.Selected!)>0){Trace("gm-mail-native-fatigue-support",detail:new{item,held.Slot,restored=CharStore.GetFatigue(player.Selected!)});return true;}
            }
            return false;
        }
        bool MakeQuestMaterials(IEnumerable<uint> active)
        {
            foreach(uint id in active)
            {
                int[] costs=QuestCollectionDrops.Get(id)?.Requirements??(NpcQuests.Handles(id)?NpcQuests.Items(id):[]);
                for(int n=0;n+1<costs.Length;n+=2)
                {
                    int item=costs[n];long missing=costs[n+1]-QuestCollectionDrops.Held(player.Selected!,item);if(item<=0||missing<=0)continue;
                    for(uint product=5057;product<=5102;product++)
                    {
                        var recipe=LevelShops.RogerProduct(product);if(recipe?.Result!=item)continue;
                        long amount=Math.Min(missing,QuestCollectionDrops.Held(player.Selected!,recipe.Ingredient)/recipe.Required);if(amount<=0)break;
                        player.Town=40;player.Area=0;var b=new byte[17];BitConverter.GetBytes(product).CopyTo(b,0);BitConverter.GetBytes((uint)amount).CopyTo(b,4);BitConverter.GetBytes(20u).CopyTo(b,8);BitConverter.GetBytes(29u).CopyTo(b,12);Send(21,b);
                        if(frames(player).Last(f=>f.Class==1&&f.Op==21).Body[0]==1){Trace("npc-roger-production",id,new{product,item,amount,recipe.Ingredient});return true;}
                    }
                    var offer=shopOffers.Where(o=>o.Item==item&&o.Material==0&&o.Cera==0&&o.Price>0&&vendorLocations.ContainsKey(o.Npc)&&(o.Jobs&(1<<player.Selected!.Job))!=0).OrderBy(o=>o.Price).FirstOrDefault();
                    if(offer!=null)
                    {
                        long amount=Math.Min(missing,Math.Min(offer.Limit,CharStore.GetGold(player.Selected!)/offer.Price));if(amount<=0)continue;
                        var place=vendorLocations[offer.Npc];player.Town=place.Town;player.Area=place.Area;var b=new byte[17];BitConverter.GetBytes(offer.Item).CopyTo(b,0);BitConverter.GetBytes((uint)amount).CopyTo(b,4);BitConverter.GetBytes(offer.Shop).CopyTo(b,8);BitConverter.GetBytes(offer.Npc).CopyTo(b,12);Send(21,b);
                        if(frames(player).Last(f=>f.Class==1&&f.Op==21).Body[0]==1){Trace("npc-buy-quest-material",id,new{item,amount,offer.Price});return true;}
                    }
                }
            }
            return false;
        }
        bool UseEarnedAirship(List<uint> active)
        {
            if(!active.Contains(CharStore.BoardAirshipQuest)||CharStore.UsedAirshipItem(player.Selected!))return false;
            var item=CharStore.GetInventory(player.Selected!).SingleOrDefault(i=>i.ItemId==CharStore.AirshipItem);
            if(item.ItemId==0)return false;
            var use=new byte[15];BitConverter.GetBytes((ushort)item.Slot).CopyTo(use,0);BitConverter.GetBytes(CharStore.AirshipItem).CopyTo(use,7);var before=player.Selected!;Send(44,use);
            if(CharStore.UsedAirshipItem(player.Selected!)){check(player.Town==76&&player.Area==0,"the actually earned permanent communicator enters the original airship without consuming its source");Trace("native-earned-airship-use",CharStore.BoardAirshipQuest,new{item.Slot});return true;}
            return player.Selected!.StateJson!=before.StateJson;
        }
        bool PlayOriginalSirocoOpening(List<uint> active)
        {
            if(!active.Contains(SirocoStory.Quest))return false;
            player.Town=40;player.Area=7;
            var selection=new byte[25];BitConverter.GetBytes(SirocoStory.Dungeon).CopyTo(selection,0);Send(16,selection);
            check(player.Phase=="DungeonSelect"&&player.DungeonId==SirocoStory.Dungeon,"the same earned level100 role selects the original dedicated Siroco opening scene");
            Send(37,[]);var terminal=new byte[74];BitConverter.GetBytes((uint)SirocoStory.Terminal).CopyTo(terminal,0);
            terminal[4]=terminal[5]=255;terminal[68]=7;Send(39,terminal);
            check(CharStore.SirocoStoryReady(player.Selected!)&&player.Op31Sent,"the original cinematic terminal saves this same role's actual opening-scene receipt");
            Quest(34,SirocoStory.Quest);
            check(CharStore.GetCompletedQuests(player.Selected!).Contains(SirocoStory.Quest),"the original dedicated Siroco scene hand-in actually completes on the continuous role");
            Send(42,[]);check(player.Phase=="Town","the original opening scene returns to town without manufacturing a combat result");
            Trace("native-siroco-opening-scene",SirocoStory.Quest);return true;
        }
        try
        {
            if(existing!=null)test("the persisted actual early campaign resumes its earned progression after reconnecting",()=>{
                Send(4,BitConverter.GetBytes((ushort)original.Slot));check(player.Selected?.Id==original.Id&&player.Selected.Level==original.Level&&CharStore.GetExp(player.Selected)==CharStore.GetExp(original)&&
                    CharStore.GetCompletedQuests(player.Selected).SequenceEqual(CharStore.GetCompletedQuests(original)),"real selection preserves the exact earned level experience and completed story after restart");Trace("reconnect");
            });
            else test("one actual new role finishes its original tutorial without imposed completion or levels",()=>{
                check(original.Level==1&&!CharStore.IsTutorialFinished(original),"campaign starts with a real unmodified level-one character");Send(4,[0,0]);Send(120,[]);
                check(player.Phase=="DungeonSelect"&&player.DungeonId==7115,"the original ready command actually starts the swordman tutorial");
                var layout=TutorialCatalog.Find(7115)!;int rooms=0,kills=0;
                while(rooms++<16)
                {
                    Send(37,[]);var (first,count)=player.Room switch{0=>(402,3),1=>(405,3),2=>(408,5),3=>(416,5),_=>(0,0)};
                    foreach(int actor in Enumerable.Range(first,count)){var death=new byte[38];BitConverter.GetBytes((uint)actor).CopyTo(death,0);Send(39,death);kills++;}
                    var here=layout.Rooms.First(r=>r.Id==player.MapId);if(here.X==layout.BossX&&here.Y==layout.BossY)break;
                    var next=layout.Rooms.First(r=>r.X==here.X+1&&r.Y==here.Y);var move=new byte[64];move[0]=next.X;move[1]=next.Y;Send(45,move);
                }
                check(player.Op31Sent,"the original final enemy enables the tutorial result");Send(46,new byte[16]);Send(42,[]);
                check(player.Phase=="Town"&&CharStore.IsTutorialFinished(player.Selected!),"native tutorial result and town return persist the actual completion");Trace("tutorial",detail:new{rooms,kills});
            });
            test("the same role advances the early main story with only earned quest and battle progress",()=>{
                // Dialogues, individual material purchases and their native
                // disassemblies are separate earned actions. The full early
                // route exceeds 500 such actions before its declared endpoint.
                for(int step=0;step<1200;step++)
                {
                    if(CharStore.GetCompletedQuests(player.Selected!).Contains(endgame?12422u:toCap?12143u:later?3554u:3428u)&&player.Selected!.Level>=(endgame||toCap?100:later?71:50))break;
                    bool progressed=false;var active=CharStore.GetAcceptedQuests(player.Selected!);
                    if(player.Selected!.Level>=15&&CharStore.GetGrowType(player.Selected)==0)
                    {
                        var branch=new byte[14];branch[13]=1;Send(1880,branch);
                        check(CharStore.GetGrowType(player.Selected)==1,"the same earned role selects its actual sword-soul branch through native C1880");Trace("native-first-branch");continue;
                    }
                    foreach(uint id in active.OrderBy(id=>EpicQuests.ParentOf(id)>0?0:1).ThenBy(id=>id))
                    {
                        if(CharStore.QuestRemaining(player.Selected!,id)!=0)continue;
                        ushort choice=QuestRewards.Resolve(player.Selected!,id,ushort.MaxValue)!=null?ushort.MaxValue:(ushort)0;
                        MakeRewardSpace(id,choice);
                        string before=player.Selected!.StateJson;Quest(34,id,choice);
                        if(player.Selected!.StateJson!=before&&CharStore.GetCompletedQuests(player.Selected).Contains(id)){Trace("finish",id);progressed=true;break;}
                    }
                    if(progressed)continue;
                    if(SupplyFatigue())continue;
                    if(MakeQuestCrystals(active))continue;
                    if(MakeQuestMaterials(active))continue;
                    if(UseEarnedAirship(active))continue;
                    if(PlayOriginalSirocoOpening(active))continue;
                    foreach(uint id in active)
                    {
                        if(NpcQuests.Handles(id)&&VisitNpc(id)){progressed=true;break;}
                        if(SirocoQuestChain.ExileRange(id) is {Length:>=4} range)
                        {
                            player.Town=(uint)range[0];player.Area=(uint)range[1];player.X=range[2];player.Y=range[3];string before=player.Selected!.StateJson;
                            Quest(33,id);if(player.Selected!.StateJson!=before){Trace("range",id);progressed=true;break;}
                        }
                        if(id is 3158 or 3187 or 3868 or 3869)
                        {
                            player.Town=id is 3868 or 3869?22u:39u;player.Area=id is 3868 or 3869?3u:id==3158?0u:1u;string before=player.Selected!.StateJson;
                            Quest(33,id);if(player.Selected!.StateJson!=before){Trace("town-cinematic",id);progressed=true;break;}
                        }
                        if(id==CharStore.BoardAirshipQuest&&CharStore.UsedAirshipItem(player.Selected!))
                        {
                            player.Town=76;player.Area=0;string before=player.Selected!.StateJson;Quest(33,id);
                            if(player.Selected!.StateJson!=before){Trace("native-airship-captain",id);progressed=true;break;}
                        }
                        foreach(var destination in destinations.Where(d=>d.Quest==id))
                        {
                            player.Town=destination.Town;player.Area=destination.Area;player.X=destination.X;player.Y=destination.Y;string before=player.Selected!.StateJson;
                            Quest(33,id);if(player.Selected!.StateJson!=before){Trace("proximity",id);progressed=true;break;}
                        }
                        if(progressed)break;
                    }
                    if(progressed)continue;
                    foreach(uint id in QuestCatalog.Available(player.Selected!,store.ActivitySwitches).Where(id=>epic.ContainsKey(id)&&!active.Contains(id)).OrderBy(id=>epic[id]).ThenBy(id=>id))
                    {
                        Quest(31,id);if(CharStore.GetAcceptedQuests(player.Selected!).Contains(id)){Trace("accept",id);progressed=true;break;}
                    }
                    if(progressed)continue;
                    foreach(uint dungeon in SirocoQuestChain.Layouts.Value.Where(r=>active.Contains(r.Quest)).Select(r=>r.Dungeon).Distinct())
                    {
                        var route=SirocoQuestChain.ForDungeon(dungeon,active,player.Selected!);var door=StoryEntry.ForSelection(player.Selected,dungeon);
                        if(door==null&&dungeon is 10 or 11)door=new(185,17,0,0,3,-1,[],[],0,1);
                        if(route==null||door==null||attempts.GetValueOrDefault((route.Quest,dungeon))>=3)continue;
                        if(door.Gate==185){player.Town=40;player.Area=7;}
                        else if(door.Gate==0){player.Town=38;player.Area=1;}else if(origins.TryGetValue(door.Gate,out var origin)){player.Town=origin.Town;player.Area=origin.Area;}else continue;
                        byte difficulty=door.FixedDifficulty>=0?(byte)door.FixedDifficulty:(byte)Enumerable.Range(0,5).First(n=>(door.DifficultyMask&(1<<n))!=0);
                        var selection=new byte[25];BitConverter.GetBytes(dungeon).CopyTo(selection,0);selection[4]=difficulty;Send(16,selection);
                        if(player.Phase!="DungeonSelect")continue;
                        attempts[(route.Quest,dungeon)]=attempts.GetValueOrDefault((route.Quest,dungeon))+1;Send(37,[]);
                        var run=StoryBattleAudit.Traverse(game,player,dispatch,true,PickRoom);runs.Add(run);Trace("dungeon",route.Quest,run);
                        check(run.State is "completed" or "objective","continuous story traversal reaches its real native goal: "+run.Quest+" "+run.Detail);progressed=true;break;
                    }
                    if(!progressed){Write(false);throw new InvalidOperationException("Continuous early campaign blocked at level "+player.Selected!.Level+" active="+string.Join(",",active.Select(id=>$"{id}:{CharStore.QuestRemaining(player.Selected!,id)}")));}
                }
                check(CharStore.GetCompletedQuests(player.Selected!).Contains(endgame?12422u:toCap?12143u:later?3554u:3428u)&&player.Selected!.Level>=(endgame||toCap?100:later?71:50),
                    endgame?"the same earned level100 role continuously completes the original later epic ending through12422":toCap?"the same actual role earns the level100 post-airship main-story hand-in with only documented fatigue support":later?"one original role actually earns the Empyrean-to-Lufthaven main-story transition":"one original role actually earns the Mirror-Arad level-50 main-story transition");Write(true);
                check(new CharStore(cfg,log,output).FindCharacter(original.Id)!.StateJson==player.Selected.StateJson,"the continuous original tutorial story rewards inventory and experience persist in MySQL");
            });
        }
        finally{online.TryRemove(original.Id,out _);}
    }
}
