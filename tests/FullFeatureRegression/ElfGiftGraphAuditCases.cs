using System.Collections.Concurrent;
using System.IO.Compression;
using System.Reflection;
using System.Text.Json;
using System.Text.RegularExpressions;
using FreshRoot;

internal static class ElfGiftGraphAuditCases
{
    private static string Section(string text,string key)=>Regex.Match(text,@"(?ms)^\["+Regex.Escape(key)+@"\]\s*\r?\n(.*?)(?=^\[|\z)").Groups[1].Value.Trim();
    private static long[] Numbers(string text)=>text.Split((char[]?)null,StringSplitOptions.RemoveEmptyEntries).Select(long.Parse).ToArray();
    internal static void Run(AppConfig cfg,CharStore store,FileLog log,string output,GameServer game,ConcurrentDictionary<int,GameSession> online,
        Action<string,Action> test,Action<bool,string> check,Func<GameSession,ushort,byte[],Task> dispatch,Func<GameSession,List<(byte Class,ushort Op,byte[] Body)>> frames)
    {
        string suffix=Guid.NewGuid().ToString("N")[..8],account="elfgifts"+suffix;store.CreateAccount(account,"synthetic-target-version-gifts");
        var row=store.CreateCharacter(account,"链"+suffix,0,0,0)!;row=store.SetLevel(account,row.Id,100)!;
        using var raw=typeof(GiftCatalog).Assembly.GetManifestResourceStream("FreshRoot.gift-resources.json.gz")!;using var gzip=new GZipStream(raw,CompressionMode.Decompress);
        var definitions=JsonSerializer.Deserialize<Dictionary<long,string>>(gzip)!;
        var roots=ElfForest.Stages.SelectMany(stage=>new long[]{stage.FirstBox,stage.RepeatBox})
            .Concat(FestivalRules.ElderShop.Select(offer=>(long)offer.Item)).Concat(FestivalRules.TreePoints.Select(award=>award.Item))
            .Concat(FestivalRules.TreeMissions.Select(mission=>mission.Item)).Distinct().Order().ToArray();
        var queue=new Queue<long>(roots);var visited=new HashSet<long>();var plans=new List<object>();var failures=new List<object>();var special=new List<long>();
        var commit=typeof(CharStore).GetMethod("CommitCharacterState",BindingFlags.Instance|BindingFlags.NonPublic,null,[typeof(CharRow),typeof(string)],null)!;
        var baseline=row;long now=DateTimeOffset.UtcNow.ToUnixTimeSeconds();int edges=0;
        test("every fixed random or selected gift reachable from the target elf version plans and commits its original rewards",()=>
        {
            while(queue.TryDequeue(out long item))
            {
                if(!visited.Add(item))continue;
                if(!definitions.TryGetValue(item,out var text)){special.Add(item);continue;}
                string type=Section(text,"stackable type");var requests=new List<(ushort Op,byte[] Body,string Case)>();
                var added=store.AddInventoryItem(account,row.Id,item,1);row=added.Row!;
                if(row==null){failures.Add(new{item,reason="original fixture source could not be stored"});continue;}
                ushort slot=checked((ushort)added.Slot);
                if(type.StartsWith("`[usable cera package]`",StringComparison.Ordinal))requests.Add((510,[(byte)slot,(byte)(slot>>8),0],"fixed"));
                else if(type.StartsWith("`[booster]`",StringComparison.Ordinal)||type.StartsWith("`[booster random]`",StringComparison.Ordinal))
                {
                    requests.Add((160,[(byte)slot,(byte)(slot>>8),1,0,0,0],"random"));
                    // Enumerate only supplied positive-weight targets as graph
                    // edges. Draw behavior stays in the original 100 planner.
                    var pool=Regex.Match(text,@"(?ms)^\[booster info\]\s*(.*?)^\[/booster info\]").Groups[1].Value;
                    foreach(Match block in Regex.Matches(pool,@"(?ms)^\[([^/\]\r\n]+)\]\s*(.*?)^\[/\1\]"))
                    {
                        long[] values=Numbers(block.Groups[2].Value);int width=block.Groups[1].Value=="avatar"?5:3;
                        for(int i=1;i+width-1<values.Length;i+=width)if(values[i+1]>0&&definitions.ContainsKey(values[i])){queue.Enqueue(values[i]);edges++;}
                    }
                }
                else if(type.StartsWith("`[booster selection]`",StringComparison.Ordinal))
                {
                    int selection=int.Parse(Section(text,"booster selection num"));
                    foreach(Match group in Regex.Matches(text,@"(?ms)^\[booster select category\]\s*(.*?)^\[/booster select category\]"))
                    {
                        string content=group.Groups[1].Value;var header=Regex.Match(content,@"^\s*(\d+)\s+(\d+)\s+");if(!header.Success)continue;
                        var products=new List<(long Item,string Kind)>();
                        foreach(Match block in Regex.Matches(content[header.Length..],@"(?ms)^\[([^/\]\r\n]+)\]\s*(.*?)^\[/\1\]"))
                        {
                            string kind=block.Groups[1].Value;if(kind is not ("equipment" or "stackable" or "etc" or "avatar" or "creature" or "emblem"))continue;
                            long[] values=Numbers(block.Groups[2].Value);int width=kind=="avatar"?4:2;
                            for(int i=0;i+width-1<values.Length;i+=width){products.Add((values[i],kind));if(definitions.ContainsKey(values[i])){queue.Enqueue(values[i]);edges++;}}
                        }
                        var sets=selection==0?new[]{products.ToArray()} : products.Select((_,start)=>products.Skip(start).Take(selection).ToArray()).Where(set=>set.Length==selection).ToArray();
                        foreach(var set in sets)
                        {
                            int count=set.Length;var avatars=set.Where(product=>GiftCatalog.AvatarSlot(product.Item)>=0).ToArray();
                            var request=new byte[10+4*count+5*avatars.Length];BitConverter.GetBytes(slot).CopyTo(request,0);request[2]=1;request[6]=byte.Parse(header.Groups[1].Value);request[7]=byte.Parse(header.Groups[2].Value);
                            for(int n=0;n<count;n++)BitConverter.GetBytes(checked((uint)set[n].Item)).CopyTo(request,8+4*n);
                            int at=8+4*count;request[at]=(byte)avatars.Length;
                            for(int n=0;n<avatars.Length;n++){BitConverter.GetBytes(checked((uint)avatars[n].Item)).CopyTo(request,at+1+5*n);request[at+5+5*n]=checked((byte)AvatarOptionRules.Default(avatars[n].Item));}
                            requests.Add((160,request,"choice "+request[6]+"/"+request[7]+":"+string.Join(',',set.Select(product=>product.Item))));
                        }
                    }
                }
                else special.Add(item);
                var source=row;
                foreach(var request in requests)
                {
                    try
                    {
                        var plan=GiftCatalog.Build(source,request.Body,request.Op,now,0);
                        check(plan.Source==item&&plan.Rewards.Count>0,"reachable elf gift plans positive original contents");
                        var saved=store.CommitGift(source,plan);check(saved!=null,"reachable original gift commits its complete actual native target containers");
                        check(new CharStore(cfg,log,output).FindCharacter(row.Id)!.StateJson==saved!.StateJson,"complete source consumption and child reward survive independent MySQL reload");
                        plans.Add(new{item,request.Case,rewards=plan.Rewards.Select(reward=>new{reward.Item,reward.Count,reward.Kind}).ToArray()});
                        row=(CharRow)commit.Invoke(store,[saved,source.StateJson])!;source=row;
                    }
                    catch(Exception error){failures.Add(new{item,request.Case,reason=error.GetBaseException().Message});row=store.FindCharacter(row.Id)!;source=row;}
                }
                row=(CharRow)commit.Invoke(store,[store.FindCharacter(row.Id)!,baseline.StateJson])!;baseline=row;
                File.WriteAllText(Path.Combine(output,"elf-reachable-gifts.json"),JsonSerializer.Serialize(new{completed=false,roots,visited=visited.Count,edges,plans,failures,special},new JsonSerializerOptions{WriteIndented=true}));
            }
            File.WriteAllText(Path.Combine(output,"elf-reachable-gifts.json"),JsonSerializer.Serialize(new{completed=true,passed=failures.Count==0,roots,visited=visited.Count,edges,plans,failures,special},new JsonSerializerOptions{WriteIndented=true}));
            check(failures.Count==0,"all reachable target-version gift contents plan and commit; failures="+failures.Count);
        });
    }
}
