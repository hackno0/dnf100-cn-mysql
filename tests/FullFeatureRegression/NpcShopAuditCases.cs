using System.Collections.Concurrent;
using System.Diagnostics;
using System.Reflection;
using System.Text.Json;
using System.Text.Json.Nodes;
using FreshRoot;

internal static class NpcShopAuditCases
{
    internal static void Run(AppConfig cfg,CharStore store,FileLog log,string output,GameServer game,
        ConcurrentDictionary<int,GameSession> online,Action<string,Action> test,Action<bool,string> check,
        Func<GameSession,ushort,byte[],Task> dispatch,Func<GameSession,List<(byte Class,ushort Op,byte[] Body)>> frames,bool catalog)
    {
        string suffix=Guid.NewGuid().ToString("N")[..8];var created=new List<GameSession>();
        var commit=typeof(CharStore).GetMethod("CommitCharacterState",BindingFlags.Instance|BindingFlags.NonPublic,null,[typeof(CharRow),typeof(string)],null)!;
        GameSession Role(int job)
        {
            string account="shop"+job+suffix;store.CreateAccount(account,"synthetic-shop-only");var row=store.CreateCharacter(account,"店"+job+suffix,job,0,0)!;
            row=store.SetLevel(account,row.Id,100)!;row=store.SetGold(account,row.Id,1000000000)!;
            var player=new GameSession{Authed=true,Account=account,Selected=row,Roster=store.ListCharacters(account),Stream=new MemoryStream(),Phase="Town",Town=38,Area=0,GamePort=10019};
            online.TryAdd(row.Id,player);created.Add(player);return player;
        }
        CharRow Seed(GameSession player,Action<JsonObject> edit)
        {
            var root=JsonNode.Parse(player.Selected!.StateJson)!.AsObject();edit(root);
            return player.Selected=(CharRow)commit.Invoke(store,[player.Selected,root.ToJsonString()])!;
        }
        void Send(GameSession player,byte[] body)=>dispatch(player,21,body).GetAwaiter().GetResult();
        byte[] Buy(uint item,uint quantity,uint shop=2,uint npc=1)
        {
            var bytes=new byte[17];BitConverter.GetBytes(item).CopyTo(bytes,0);BitConverter.GetBytes(quantity).CopyTo(bytes,4);
            BitConverter.GetBytes(shop).CopyTo(bytes,8);BitConverter.GetBytes(npc).CopyTo(bytes,12);return bytes;
        }
        static long Held(CharRow row,long product)=>CharStore.GetInventory(row).Where(item=>item.ItemId==product).Sum(item=>item.Count);
        var a=Role(0);
        test("native NPC purchase preserves original prices stack counts and authenticated role",()=>
        {
            var before=a.Selected!;Send(a,Buy(3175,3));
            check(frames(a).Any(frame=>frame.Class==1&&frame.Op==21&&frame.Body[0]==1),"actual NPC 1 shop 2 original product produces native purchase confirmation");
            check(CharStore.GetGold(a.Selected!)==CharStore.GetGold(before)-30&&Held(a.Selected!,3175)==Held(before,3175)+3,"three original ten-gold products debit and grant exactly once");
            Send(a,Buy(3175,2));check(Held(a.Selected!,3175)==Held(before,3175)+5&&CharStore.GetGold(a.Selected!)==CharStore.GetGold(before)-50,"repeated purchases merge their actual quantities at the original price");
            var retired=new GameSession{Authed=true,Account=a.Account,Selected=a.Selected,Stream=new MemoryStream(),Phase="Town",Town=38,Area=0,GamePort=10019};before=a.Selected!;
            Send(retired,Buy(3175,1));check(store.FindCharacter(before.Id)!.StateJson==before.StateJson,"retired connection cannot buy for the current online player");
            check(new CharStore(cfg,log,output).FindCharacter(before.Id)!.StateJson==before.StateJson,"complete purchased bag and wallet survive an independent MySQL reopen");
        });
        test("native NPC buying rejects invalid offer location quantity wallet and locked destination",()=>
        {
            foreach(var invalid in new[]{Buy(3175,0),Buy(3175,uint.MaxValue),Buy(3175,1,9999),Buy(3175,1,2,9999),Buy(uint.MaxValue,1)})
            {
                var before=a.Selected!;Send(a,invalid);check(a.Selected!.StateJson==before.StateJson&&store.FindCharacter(before.Id)!.StateJson==before.StateJson,"invalid native purchase has no durable effect");
            }
            a.Area=2;var original=a.Selected!;Send(a,Buy(3175,1));check(a.Selected!.StateJson==original.StateJson,"another area cannot use this NPC's stock");a.Area=0;
            a.Selected=store.SetGold(a.Account!,a.Selected!.Id,0)!;original=a.Selected;Send(a,Buy(3175,1));check(a.Selected!.StateJson==original.StateJson,"insufficient gold cannot grant goods");a.Selected=store.SetGold(a.Account!,a.Selected.Id,1000000000)!;
            int slot=CharStore.GetInventory(a.Selected).Single(item=>item.ItemId==3175).Slot;
            Seed(a,root=>(root["sort_lock"]??=new JsonObject())[slot.ToString()]=true);original=a.Selected!;
            Send(a,Buy(3175,1));
            check(CharStore.GetInventory(a.Selected!).Single(item=>item.Slot==slot).Count==CharStore.GetInventory(original).Single(item=>item.Slot==slot).Count &&
                Held(a.Selected!,3175)==Held(original,3175)+1 && CharStore.GetGold(a.Selected!)==CharStore.GetGold(original)-10,"purchase uses another unlocked position while preserving the locked stack exactly");
            Seed(a,root=>root.Remove("sort_lock"));
            original=a.Selected!;var range=CharStore.BagRange(original,3175);var bag=CharStore.GetInventory(original);bag.RemoveAll(item=>item.Slot>=range.Start&&item.Slot<=range.End);
            for(int position=range.Start;position<=range.End;position++)bag.Add((position,3161,int.MaxValue));
            if(range.Start==65){bag.RemoveAll(item=>item.Slot is >=3 and <=8);for(int position=3;position<=8;position++)bag.Add((position,3161,int.MaxValue));}
            Seed(a,root=>root["inventory"]=JsonSerializer.SerializeToNode(bag.Select(item=>new long[]{item.Slot,item.ItemId,item.Count})));var full=a.Selected!;Send(a,Buy(3175,1));
            check(a.Selected!.StateJson==full.StateJson&&store.FindCharacter(full.Id)!.StateJson==full.StateJson,"full product tab cannot pay for undelivered goods");
            a.Selected=(CharRow)commit.Invoke(store,[a.Selected,original.StateJson])!;
        });
        if(catalog)test("all original NPC level-shop rows obey their profession tabs prices and actual goods",()=>
        {
            var offers=(LevelShops.Offer[])typeof(LevelShops).GetMethod("Load",BindingFlags.Static|BindingFlags.NonPublic)!.Invoke(null,null)!;
            var locations=new Dictionary<uint,(uint Town,uint Area)>{{1,(38,0)},{42,(43,0)},{57,(6,3)},{4,(39,3)},{65,(9,1)},{11,(40,1)},{124,(11,1)},{154,(17,1)},{29,(40,0)},{13,(40,1)},{72,(38,5)},{126,(11,0)},{5,(39,4)},{610,(54,0)},{77,(14,1)}};
            var failures=new List<object>();int purchases=0,rejections=0,examined=0;var timer=Stopwatch.StartNew();
            for(int job=0;job<16;job++)
            {
                var player=job==0?a:Role(job);var baseline=player.Selected!;
                foreach(var offer in offers)
                {
                    examined++;
                    if(!locations.TryGetValue(offer.Npc,out var location)){failures.Add(new{job,offer,reason="source NPC location absent"});continue;}
                    var result=store.BuyLevelItem(player.Selected!,location.Town,location.Area,offer.Npc,offer.Shop,offer.Item,1);
                    bool permitted=(offer.Jobs & (1<<job))!=0;
                    if(!permitted)
                    {
                        rejections++;if(result!=null){player.Selected=result.Row;failures.Add(new{job,offer,reason="profession-hidden offer was purchased"});}
                    }
                    else if(result==null)failures.Add(new{job,offer,reason="declared original profession offer could not be bought"});
                    else
                    {
                        purchases++;player.Selected=result.Row;
                        if(CharStore.GetGold(result.Row)!=CharStore.GetGold(baseline)-offer.Price || Held(result.Row,offer.Item)!=Held(baseline,offer.Item)+1)
                            failures.Add(new{job,offer,reason="original price or granted quantity differs"});
                        if(offer.Gear && !CharStore.GetInventory(result.Row).Any(item=>item.ItemId==offer.Item&&item.Count==1))failures.Add(new{job,offer,reason="new equipment copy not stored independently"});
                    }
                    if(player.Selected!=baseline)player.Selected=(CharRow)commit.Invoke(store,[player.Selected,baseline.StateJson])!;
                    if(examined%100==0)File.WriteAllText(Path.Combine(output,"npc-shop-catalog-progress.json"),JsonSerializer.Serialize(new{completed=false,purchases,rejections,examined,job,elapsedSeconds=timer.Elapsed.TotalSeconds,failures}));
                }
            }
            File.WriteAllText(Path.Combine(output,"npc-shop-catalog.json"),JsonSerializer.Serialize(new{completed=true,purchases,rejections,examined,offers=offers.Length,professions=16,elapsedSeconds=timer.Elapsed.TotalSeconds,failures},new JsonSerializerOptions{WriteIndented=true}));
            check(failures.Count==0,$"all declared original offers obey source price quantity and profession; failures={failures.Count}");
        });
        foreach(var player in created)online.TryRemove(player.Selected!.Id,out _);
    }
}
