using System.Collections.Concurrent;
using System.IO.Compression;
using System.Text.Json;
using FreshRoot;

internal static class AvatarModelAuditCases
{
    internal static void Run(AppConfig cfg,CharStore store,FileLog log,string output,GameServer game,ConcurrentDictionary<int,GameSession> online,
        Action<string,Action> test,Action<bool,string> check,Func<GameSession,ushort,byte[],Task> dispatch,Func<GameSession,List<(byte Class,ushort Op,byte[] Body)>> frames)
    {
        using var raw=File.OpenRead("100CN/02-开发源码/精灵的诗歌/src/FreshRoot/avatar-model-jobs.json.gz");using var gzip=new GZipStream(raw,CompressionMode.Decompress);
        var models=JsonSerializer.Deserialize<Dictionary<long,int>>(gzip)!;
        string suffix=Guid.NewGuid().ToString("N")[..8],account="model"+suffix;store.CreateAccount(account,"synthetic-avatar-model-compatibility");var row=store.CreateCharacter(account,"模"+suffix,0,0,0)!;row=store.SetCera(account,row.Id,100000)!;
        var player=new GameSession{Authed=true,Account=account,Selected=row,Roster=store.ListCharacters(account),Stream=new MemoryStream(),Phase="Town",Town=38,Area=1,GamePort=10019};online.TryAdd(row.Id,player);
        var product=CashShopCatalog.AvatarOffers.First(pair=>pair.Value.Cera>0&&pair.Value.Period==3&&models.TryGetValue(pair.Value.Item,out int mask)&&(mask&1)!=0&&!AvatarOptionRules.TryDefinition(pair.Value.Item,out _));
        byte[] Buy(){var body=new byte[19];body[2]=1;body[6]=(byte)product.Value.Period;BitConverter.GetBytes(product.Key).CopyTo(body,7);return body;}
        test("missing explicit option metadata does not allow another profession's native avatar model",()=>
        {
            var other=row with{Job=1};check(!AvatarOptionRules.CanPurchase(other,product.Value.Item,0)&&!AvatarOptionRules.CanWear(other,product.Value.Item,0),
                "unknown-option swordman appearance retains its actual model family and cannot be bought or worn by a fighter");
            var before=player.Selected!;dispatch(player,64,Buy()).GetAwaiter().GetResult();
            check(frames(player).Last(frame=>frame.Class==1&&frame.Op==64).Body[0]==1&&CharStore.GetAvatarInventory(player.Selected!).Any(item=>item.ItemId==product.Value.Item),
                "the actual matching original model may still be bought through its native C64 product without inventing a new attribute list");
            check(CharStore.GetCera(player.Selected!)==CharStore.GetCera(before)-product.Value.Cera,"native model validation preserves the exact original wardrobe price");
        });
        test("all supplied original avatar model namespaces reject unrelated native professions",()=>
        {
            long positive=0,negative=0;var failures=new List<object>();int count=0;
            foreach(var (item,mask) in models)
            {
                if(AvatarOptionRules.TryDefinition(item,out _))continue;
                count++;
                for(int job=0;job<16;job++)
                {
                    var candidate=row with{Job=job};bool expected=(mask&(1<<job))!=0;bool actual=AvatarOptionRules.CanWear(candidate,item,0);
                    if(expected)positive++;else negative++;
                    if(expected!=actual&&failures.Count<20)failures.Add(new{item,job,mask,actual});
                }
            }
            File.WriteAllText(Path.Combine(output,"avatar-native-models.json"),JsonSerializer.Serialize(new{modelItems=models.Count,withoutExplicitOptions=count,positive,negative,failures,
                scope="Native model-family compatibility from supplied plain item index, crosschecked against 18,665 explicit usable-job rows. Explicit option rules stay authoritative; this does not invent missing per-item attributes."},new JsonSerializerOptions{WriteIndented=true}));
            check(failures.Count==0,"all unindexed native appearances obey their original model family for all sixteen professions");
        });
        online.TryRemove(row.Id,out _);
    }
}
