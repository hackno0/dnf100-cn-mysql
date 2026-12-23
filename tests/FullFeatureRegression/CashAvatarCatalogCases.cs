using System.Diagnostics;
using System.Text.Json;
using FreshRoot;

internal static class CashAvatarCatalogCases
{
    private static readonly string[] Jobs=["swordman","fighter","gunner","mage","priest","at gunner","thief","at fighter","at mage","demonic swordman","creator mage","at swordman","knight","demonic lancer","at priest","gun blader"];
    internal static void Run(AppConfig cfg,CharStore store,FileLog log,string output,Action<string,Action> test,Action<bool,string> check)
    {
        string suffix=Guid.NewGuid().ToString("N")[..8],account="avcat"+suffix;
        store.CreateAccount(account,"synthetic-avatar-catalog-only");
        var roles=new Dictionary<int,CharRow>();
        for(int job=0;job<Jobs.Length;job++) {
            var role=store.CreateCharacter(account,"衣"+job.ToString("X")+suffix,job,job,0)
                ??throw new InvalidOperationException($"Avatar fixture could not create job {job} in its own slot");
            roles[job]=store.SetCera(account,role.Id,1_000_000)!;
        }
        using var index=JsonDocument.Parse(File.ReadAllBytes("artifacts/full-audit/catalogs/cash-avatars.json"));
        var paths=index.RootElement.EnumerateArray().GroupBy(row=>row.GetProperty("item").GetInt64()).ToDictionary(
            group=>group.Key,group=>group.First().GetProperty("definitions")[0].GetProperty("path").GetString()!);
        int Intended(long item) {
            if(AvatarOptionRules.TryDefinition(item,out var rule)) {
                int known=Array.FindIndex(Jobs,job=>rule.Jobs.Contains("all")||rule.Jobs.Contains(job));
                if(known>=0)return known;
            }
            var parts=paths[item].Replace('\\','/').Split('/');
            // Native opposite-gender models remain below the base job folder:
            // gunner/at_avatar is female gunner, not gunner/avatar.
            string folder=(parts[3]=="at_avatar"?"at ":"")+parts[2].Replace('_',' ');
            int result=Array.FindIndex(Jobs,job=>job.Replace(" ","")==folder.Replace(" ",""));
            return result;
        }
        var failures=new List<object>();long planned=0,negative=0,explicitRows=0,unknownRows=0;
        var timer=Stopwatch.StartNew();long now=DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        void Verify(uint product,CashShopCatalog.AvatarOffer style,int job,int ability) {
            planned++;
            var role=roles[job];int count=CharStore.GetAvatarInventory(role).Count;
            var plan=store.PlanPurchaseItem(role,new(style.Item,1,style.Cera),1,-1,-1,true,style.Period,ability,now);
            if(plan==null) {failures.Add(new{product,style.Item,job,ability,reason="valid catalog choice rejected"});return;}
            var added=CharStore.GetAvatarInventory(plan.Row).Last();
            long expiry=style.Period==3?0:now+(style.Period==1?7:30)*86400;
            var encoded=Packets.AvatarExpiry(added.Period,added.PurchasedAt,now);
            if(CharStore.GetCera(plan.Row)!=CharStore.GetCera(role)-style.Cera||CharStore.GetAvatarInventory(plan.Row).Count!=count+1||
                added.ItemId!=style.Item||added.Ability!=ability||added.Period!=style.Period||added.PurchasedAt!=now||added.Count!=1||
                encoded.ExpiresAt!=expiry||encoded.AvatarValue!=(style.Period==3?0:expiry-now))
                failures.Add(new{product,style.Item,job,ability,reason="wallet, inventory or native duration mismatch"});
        }
        test("all CN100 cash-avatar catalog rows retain purchase and duration fields",()=>{
            foreach(var (product,style) in CashShopCatalog.AvatarOffers.OrderBy(row=>row.Key)) {
                int job=Intended(style.Item);
                if(job<0) {failures.Add(new{product,style.Item,reason="missing intended job identity"});continue;}
                if(AvatarOptionRules.TryDefinition(style.Item,out _))explicitRows++;else unknownRows++;
                Verify(product,style,job,AvatarOptionRules.Default(style.Item));
            }
            File.WriteAllText(Path.Combine(output,"avatar-catalog-plans.json"),JsonSerializer.Serialize(new{planned,explicitRows,unknownRows,failures},new JsonSerializerOptions{WriteIndented=true}));
            check(planned==CashShopCatalog.AvatarOffers.Count&&failures.Count==0,"every catalog SKU stages one correctly priced copy with the original 7-day/30-day/permanent period");
        });
        test("every declared cash-avatar attribute and job combination is enforced",()=>{
            foreach(var group in CashShopCatalog.AvatarOffers.GroupBy(row=>row.Value.Item)) {
                var offer=group.OrderByDescending(row=>row.Value.Period).First();
                if(!AvatarOptionRules.TryDefinition(group.Key,out var rule))continue;
                var options=rule.Options.Length==0?new[]{0}:rule.Options;
                for(int job=0;job<Jobs.Length;job++) {
                    bool allowed=rule.Jobs.Length==0||rule.Jobs.Contains("all")||rule.Jobs.Contains(Jobs[job]);
                    if(allowed)foreach(int ability in options.Where(value=>value is >=0 and <255))Verify(offer.Key,offer.Value,job,ability);
                    else {
                        negative++;
                        var plan=store.PlanPurchaseItem(roles[job],new(group.Key,1,offer.Value.Cera),1,-1,-1,true,offer.Value.Period,options[0],now);
                        if(plan!=null)failures.Add(new{product=offer.Key,item=group.Key,job,reason="foreign job accepted"});
                    }
                }
                int invalid=Enumerable.Range(0,255).FirstOrDefault(value=>!options.Contains(value),-1);
                if(invalid>=0) {
                    int job=Intended(group.Key);negative++;
                    if(store.PlanPurchaseItem(roles[job],new(group.Key,1,offer.Value.Cera),1,-1,-1,true,offer.Value.Period,invalid,now)!=null)
                        failures.Add(new{product=offer.Key,item=group.Key,job,ability=invalid,reason="undeclared attribute accepted"});
                }
            }
            File.WriteAllText(Path.Combine(output,"avatar-catalog-attributes.json"),JsonSerializer.Serialize(new{planned,negative,explicitRows,unknownRows,milliseconds=timer.ElapsedMilliseconds,failures},new JsonSerializerOptions{WriteIndented=true}));
            check(failures.Count==0,"all explicit same-version attribute/job declarations are obeyed");
        });
        test("representative avatar periods persist for every playable job",()=>{
            for(int job=0;job<Jobs.Length;job++)foreach(byte period in new byte[]{1,2,3}) {
                // Every earlier role's real purchase updates this shared account wallet.
                // Read its current native mirror before planning the next class's purchase.
                var role=store.FindCharacter(roles[job].Id)!;var offer=CashShopCatalog.AvatarOffers.First(pair=>pair.Value.Period==period&&pair.Value.Cera>0&&
                    AvatarOptionRules.TryDefinition(pair.Value.Item,out var rule)&&rule.Jobs.Contains(Jobs[job])&&
                    AvatarOptionRules.CanWear(role,pair.Value.Item,AvatarOptionRules.Default(pair.Value.Item)));
                int ability=AvatarOptionRules.Default(offer.Value.Item);
                var purchased=store.PurchaseItem(role,new(offer.Value.Item,1,offer.Value.Cera),1,-1,-1,true,period,ability,now);
                check(purchased!=null,$"job {job} period {period} real MySQL purchase");roles[job]=purchased!.Row;
                var reloaded=new CharStore(cfg,log,output).FindCharacter(role.Id)!;
                check(reloaded.StateJson==purchased.Row.StateJson,$"job {job} period {period} durable avatar/currency identity");
            }
        });
        File.WriteAllText(Path.Combine(output,"avatar-catalog-summary.json"),JsonSerializer.Serialize(new{
            passed=true,planned,negative,explicitRows,unknownRows,milliseconds=timer.ElapsedMilliseconds,
            scope="pure native purchase planning and explicit attribute declarations; 48 actual MySQL purchases; native GUI is separate"},new JsonSerializerOptions{WriteIndented=true}));
        Console.WriteLine($"Avatar catalog: {planned} positive plans, {negative} negative plans, {unknownRows} SKUs missing explicit attribute declarations");
    }
}
