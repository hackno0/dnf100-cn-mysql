#nullable enable
using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using CN100.Mods;
using PvfCode.Services.PvfNkpi;

namespace PvfCode;

public static partial class ModArchiveAdapter
{
    // 0.6.2 以前的单包仍可合并。出现新页或新盒时，新增系列必须全部在对应页中。
    private static readonly uint[] SkySets=Enumerable.Range(490985001,20).Select(id=>(uint)id).ToArray();
    private static readonly uint[] OrdinarySets=[490985031,490985032,490985033,490985034,490985035,490985036];
    private const uint MedalBox=490985041;

    private const uint TradeCoin=490985050,PointProduct=490985051;
    private static readonly uint[] BeadSets=Enumerable.Range(490985061,12).Select(id=>(uint)id).ToArray();

    // 只从本次参与编译的脚本、编号表和原版商店索引生成数据。原版规则优先。
    private static ModRules CompileRules(Dictionary<string,List<Edit>> edits,
        Dictionary<string,byte[]> originals,NewNkpiStringPool pool)
    {
        var data=new ModRules();
        edits.TryGetValue(SanctuaryRelease.BoxPath,out var boxScripts);
        bool withSanctuary=boxScripts?.Any(x=>x.Part.RepairKey==SanctuaryRelease.RepairKey)==true;
        bool withMall=edits.TryGetValue(CollectionMallPath,out var mall) && mall.Any(x=>x.Part.Merge);
        if(!withMall && !withSanctuary && !edits.ContainsKey("list/equipment.lst") && !edits.ContainsKey("list/stackable.lst") &&
            !edits.Keys.Any(path=>path.StartsWith("stackable/",StringComparison.OrdinalIgnoreCase)))return data;
        var sanctuarySources=new Dictionary<int,string>();

        var existing=new HashSet<int>();
        var species=new HashSet<int>();
        var shops=new Dictionary<string,int>(Ignore);
        foreach(string table in new[]{"equipment","stackable","creature","itemshop"})
        {
            if(!originals.TryGetValue("list/"+table+".lst",out var raw))
                throw new InvalidDataException($"本版缺少 {table}.lst，无法确定作品物品编号。");
            for(int i=0;i+10<=raw.Length;i+=10)
            {
                if(raw[i]!=0||raw[i+5]!=6)continue;
                int id=BinaryPrimitives.ReadInt32LittleEndian(raw.AsSpan(i+1));
                if(table=="itemshop")
                {
                    string path=pool.Resolve(BinaryPrimitives.ReadInt32LittleEndian(raw.AsSpan(i+6))).Replace('\\','/');
                    shops.TryAdd(path,id);
                }
                else if(table=="creature")species.Add(id);
                else
                {
                    existing.Add(id);
                    // 用本版原始编号表定位五种可定价灵魂。史诗和晶块不走此规则。
                    if(table!="stackable" || id is not (10100115 or 10100116 or 10099773 or 10099774 or 10099775))continue;
                    string path=pool.Resolve(BinaryPrimitives.ReadInt32LittleEndian(raw.AsSpan(i+6))).Replace('\\','/');
                    if(!edits.TryGetValue(path,out var changed) || changed.Count==0)continue;
                    var item=changed[^1];
                    if(item.Part.Merge || item.Part.RepairKey!=null)continue;
                    string text=string.Join("\n",Lines(item).Select(x=>x.Line.TrimEnd()));
                    if(Word(text,"stackable type")!="[material]")continue;
                    // equipment/pricetable.tbl 的普通卖店倍率为千分之二百。
                    int price=Number(text,"value",0)/5;
                    if(price>0)(data.SoulSales??=new())[id]=price;
                }
            }
        }
        // 精灵宝戒仅在进图时借用附魔表。它们参与资源合并，但不属于可开出的物品。
        var battleOnly=new HashSet<int>();
        Dictionary<int,string> Added(string category)
        {
            var result=new Dictionary<int,string>();
            if(!edits.TryGetValue("list/"+category+".lst",out var parts))return result;
            foreach(var part in parts)
            foreach(var (line,where) in Lines(part))
            {
                var row=Pair.Match(line);
                if(!row.Success || !int.TryParse(row.Groups[1].Value,out int id) || id<=0)continue;
                if((category=="creature"?species:existing).Contains(id))continue;
                string path=row.Groups[2].Value.Replace('\\','/');
                if(!edits.TryGetValue(path,out var value) && !edits.TryGetValue(category+"/"+path,out value))continue;
                if(value.Count!=1||value[0].Part.Merge)throw new InvalidDataException(where+" 物品脚本不唯一。");
                if(category=="equipment" && SanctuaryRelease.Types.ContainsKey(id))
                {
                    var source=value[0].Part;
                    if(!sanctuarySources.TryAdd(id,$"{id}\t{source.Target}\t{source.Hash}"))
                        throw new InvalidDataException($"圣域装备 {id} 有多个编号登记，已保留原组合。");
                }
                if(category=="stackable" && (path.StartsWith("stackable/elfjewel/",StringComparison.OrdinalIgnoreCase)
                    ||path.StartsWith("elfjewel/",StringComparison.OrdinalIgnoreCase)))
                    battleOnly.Add(id);
                string body=string.Join("\n",Lines(value[0]).Select(x=>x.Line.TrimEnd()));
                if(!result.TryAdd(id,body) && result[id]!=body)
                    throw new InvalidDataException(where+" 重复的作品编号 "+id);
            }
            return result;
        }
        var creatures=Added("creature");
        var equipment=Added("equipment");
        var stacks=Added("stackable");
        if(withMall)
        {
            foreach(int i in CollectionSales(mall!.Single()))
            foreach(int id in new[]{CollectionDisplay(i),CollectionPreview(i)})
            {
                if(existing.Contains(id) || species.Contains(id) || equipment.ContainsKey(id) ||
                   stacks.ContainsKey(id) || creatures.ContainsKey(id))
                    throw new InvalidDataException($"商城展示编号 {id} 已占用，保留原组合。");
            }
        }
        var allowed=new HashSet<int>(existing);
        allowed.UnionWith(equipment.Keys);
        allowed.UnionWith(stacks.Keys);
        allowed.ExceptWith(battleOnly);
        if(withSanctuary || sanctuarySources.Count!=0)
        {
            const int box=SanctuaryRelease.Box;
            if(!withSanctuary || !SanctuaryRelease.Sealed || boxScripts is not {Count:1} ||
               boxScripts[0].Part.Merge || boxScripts[0].Part.Hash!=SanctuaryRelease.BoxDigest ||
               !existing.Contains(box) || sanctuarySources.Count!=224 ||
               SanctuaryRelease.Digest(sanctuarySources.Values)!=SanctuaryRelease.EquipmentDigest)
                throw new InvalidDataException("圣域装备、词条或原盒资料未配齐，请使用同版完整的「圣域史诗装备」。已保留原组合。");
            foreach(var (id,kind) in SanctuaryRelease.Types)
            {
                if(!equipment.TryGetValue(id,out string? script) || Word(script,"equipment type")!=kind ||
                   Number(script,"minimum level",0)!=100 || Number(script,"rarity",0)!=4 ||
                   Field(script,"usable job").Length==0)
                    throw new InvalidDataException($"圣域装备 {id} 缺失，或部位、职业、等级、品级与本版不符。");
                data.Kinds.Add(id,kind);
                data.Binding.Add(id,Word(script,"attach type"));
            }
            // Native 490026540 exists in stackable.lst. Do not put any of the
            // other native boxes through the user-defined gift importer.
            string contents=string.Join("\n",Lines(boxScripts[0]).Select(x=>x.Line.TrimEnd()));
            if(Word(contents,"stackable type")!="[booster selection]" ||
               Number(contents,"booster selection num",0)!=1 || Number(contents,"stack limit",0)!=1000 ||
               Word(contents,"attach type")!="[account]" ||
               Regex.Matches(contents,@"(?m)^\[booster select category\]").Count!=108)
                throw new InvalidDataException("巴恩的自选盒缺少完整的 108 组单选资料。");
            CheckGift(box,contents,"[booster selection]",SanctuaryRelease.Types.Keys.ToHashSet());
            data.Gifts.Add(box,contents);
            data.StackLimits.Add(box,1000);
            data.Binding.Add(box,"[account]");
            data.Sanctuary224=SanctuaryRelease.EquipmentDigest;
        }
        foreach(var (id,text) in equipment)
        {
            if(stacks.ContainsKey(id))throw new InvalidDataException($"新增编号 {id} 同时登记为装备和消耗品。");
            string kind=Word(text,"equipment type");
            bool avatar=kind.EndsWith(" avatar]",StringComparison.Ordinal);
            if(!avatar && kind!="[flag]" && kind!="[title name]" && kind!="[creature]")continue;
            data.Kinds.Add(id,kind);
            data.Binding.Add(id,Word(text,"attach type"));
            if(kind=="[flag]")
            {
                var jobs=Regex.Matches(Field(text,"usable job"),@"\x60\[([^\]\r\n]+)\]\x60")
                    .Select(m=>m.Groups[1].Value).Distinct().ToArray();
                int level=Number(text,"minimum level",1),rarity=Number(text,"rarity",-1);
                if(!Regex.IsMatch(Field(text,"equipment type"),@"^\x60\[flag\]\x60\s+21$") ||
                   jobs.Length==0 || level is <1 or >100 || rarity is <0 or >9)
                    throw new InvalidDataException($"勋章 {id} 需要本版勋章类型、等级、品级和职业。");
                var flags=data.Flags??=new();
                flags.Add(id,new(rarity,level,jobs,!jobs.Contains("all"),0));
            }
            if(avatar)
            {
                string[] jobs=Regex.Matches(Field(text,"usable job"),@"\x60\[([^\]\r\n]+)\]\x60")
                    .Select(m=>m.Groups[1].Value).Distinct().ToArray();
                int[] options=Regex.Matches(Field(text,"avatar select ability"),@"(?<!\S)(\d+)\s+\x60\[")
                    .Select(m=>int.Parse(m.Groups[1].Value)).Distinct().ToArray();
                int index=kind=="[coat avatar]"?Number(text,"ability case index",0):0;
                if(index>0 && ModRules.CoatSample(index)==0 && options.Length==0)
                    throw new InvalidDataException($"装扮 {id} 使用本版没有登记的上衣技能表 {index}。");
                data.Avatars.Add(id,new(jobs,options,index));
                if(kind=="[aurora avatar]" && Word(text,"aura ability") is "[upgrade solo teleport]" or "[solo teleport]")
                    data.Travel.Add(id);
            }
            if(kind=="[creature]")
            {
                int pet=Number(text,"creature species",0);
                if(!creatures.TryGetValue(pet,out var script))
                    throw new InvalidDataException($"宠物 {id} 缺少新物种 {pet} 的 creature.lst 登记或 .cre 脚本。");
                int first=Number(script,"start level",1),last=Number(script,"max level",first);
                if(first<1||last<first||last>255)throw new InvalidDataException($"宠物 {id} 等级范围有误。");
                data.Pets.Add((uint)id,new(pet,(byte)first,(byte)last));
            }
        }
        foreach(var (id,text) in stacks)
        {
            if(battleOnly.Contains(id))continue;
            string kind=Word(text,"stackable type");
            if(kind=="[enchant waste]" && Word(text,"expert type")=="[enchanter]")
            {
                int card=Number(text,"monster card id",0);
                int cool=Number(text,"cool time",0);
                if(!allowed.Contains(card) || cool is <0 or >86400000)continue;
                int slot;
                if(stacks.TryGetValue(card,out var definition))
                {
                    if(Word(definition,"stackable type")!="[material expert job]" ||
                        Word(definition,"item category")!="monster card" ||
                        !definition.Contains("[enchant table]",StringComparison.Ordinal) ||
                        Number(definition,"enchant index",-1)!=0)continue;
                    // 只接单部位卡，跳过附魔图像文件名。多部位不能裁成第一个部位。
                    var parts=Regex.Matches(Field(definition,"string data"),@"\x60\[([^\]\r\n]+)\]\x60");
                    if(parts.Count!=1)continue;
                    slot=parts[0].Groups[1].Value switch
                    {
                        "shoulder"=>12,"waist"=>14,"shoes"=>16,"title name"=>17,"support"=>18,_=>0
                    };
                    if(slot==0)continue;
                    string unable=Field(definition,"unable use rarity");
                    if(slot!=17 && (!unable.Contains("\u0060common\u0060",StringComparison.Ordinal) ||
                        !unable.Contains("\u0060uncommon\u0060",StringComparison.Ordinal)))continue;
                    var fame=Field(definition,"fame table").Split('\n');
                    if(fame.Length!=2 || fame[0].Trim().Trim('\x60')!=(slot==17?"title enchant":"enchant")
                        || !int.TryParse(fame[1],out int amount) || amount is <0 or >65535)continue;
                    data.CardFame[(uint)card]=amount;
                }
                else
                {
                    // 本版现有卡沿用原始效果，登记只来自当次启用的新增宝珠。
                    slot=card switch {490705381 or 490708042=>17,490708041=>16,490708171=>12,490708172=>14,_=>0};
                    if(slot==0 || !existing.Contains(card))continue;
                }
                int capacity=Number(text,"stack limit",1);
                if(capacity is <1 or >65535)throw new InvalidDataException($"宝珠 {id} 的堆叠上限有误。");
                data.Beads.Add(id,new((uint)card,1<<slot,slot==17?0:2,cool));
                data.Binding.Add(id,Word(text,"attach type"));
                data.StackLimits.Add(id,capacity);
                continue;
            }
            if(kind is not ("[usable cera package]" or "[booster selection]"))continue;
            CheckGift(id,text,kind,allowed);
            data.Gifts.Add(id,text);
            if(Number(text,"stack limit",1) is >=1 and <=65535 and var cap)data.StackLimits.Add(id,cap);
            data.Binding.Add(id,Word(text,"attach type"));
        }
        var skyPage=new HashSet<uint>();
        var ordinaryPage=new HashSet<uint>();
        var medalPage=new HashSet<uint>();
        var authorSales=new HashSet<uint>();
        bool hasSkyPage=false,exchange=false;
        var supremePage=new HashSet<uint>();
        int CurrencyPrice(uint item)=>item switch
        {
            TradeCoin=>1000000, PointProduct or MedalBox=>1,
            _ when BeadSets.Contains(item)=>20,
            _ when SkySets.Contains(item)=>50,
            _ when OrdinarySets.Contains(item) || item==490718429=>100,
            _=>200
        };
        foreach(var (path,parts) in edits)
        {
            if(!shops.TryGetValue(path,out int shop) || shop<=0 || parts.Count==0)continue;
            string script=string.Join("\n",Lines(parts[^1]).Select(x=>x.Line.TrimEnd()));
            int npc=Number(script,"NPC",0);
            bool forest=shop==400000235 && npc==400001121 && Ignore.Equals(path,ForestShop) &&
                Word(script,"type")=="[etc shop]";
            if(npc<=0 || (!forest && !Field(script,"use category").Contains("basic job")))continue;
            var masks=new Dictionary<int,int>();
            if(forest)
            {
                foreach(Match tab in ForestPage.Matches(script))
                {
                    string key=tab.Groups[1].Value;
                    if(key=="m04_shop_sky")hasSkyPage=true;
                    foreach(var cell in Fields(Field(tab.Value,"item list")))
                    {
                        if(!int.TryParse(cell,out int item))
                            throw new InvalidDataException($"森中仙灵商品编号 {cell} 无效。");
                        bool tender=withMall && key=="m04_shop_medal" && (uint)item is TradeCoin or PointProduct;
                        if(tender)exchange=true;
                        if(key=="m04_shop_supreme")supremePage.Add((uint)item);
                        if(!stacks.ContainsKey(item) || (!tender && !data.Gifts.ContainsKey(item)))
                            throw new InvalidDataException($"森中仙灵作品页的礼盒 {cell} 未登记。");
                        if(!masks.TryAdd(item,65535))
                            throw new InvalidDataException($"森中仙灵礼盒 {item} 重复上架。");
                        if(key.StartsWith("mod_shop_",StringComparison.Ordinal))authorSales.Add((uint)item);
                        if(key=="m04_shop_medal")medalPage.Add((uint)item);
                        if(key=="m04_shop_sky")skyPage.Add((uint)item);
                        if(key=="m04_shop_normal_4")ordinaryPage.Add((uint)item);
                    }
                }
            }
            else foreach(Match block in Regex.Matches(script,@"(?ms)^\[category entry\]\s*(.*?)^\[/category entry\]"))
            {
                string entry=block.Groups[1].Value;
                int job=Number(entry,"id",-1);
                if(job is <0 or >=16)continue;
                foreach(var cell in Fields(Field(entry,"item list")))
                    if(int.TryParse(cell,out int item) && data.Gifts.ContainsKey(item))
                        masks[item]=masks.GetValueOrDefault(item)|(1<<job);
            }
            foreach(var (item,jobs) in masks)
            {
                var box=stacks[item];
                int price=Number(box,"price",0),limit=Number(box,"stack limit",1);
                uint code=(uint)item;
                if(forest && exchange && !authorSales.Contains(code))
                {
                    bool currency=code==TradeCoin,points=code==PointProduct;
                    bool byMaterial=!currency && code!=MedalBox;
                    var needs=Fields(Field(box,"need material"));
                    int cost=CurrencyPrice(code);
                    if(price!=(byMaterial?0:cost) || limit!=(currency?65535:99) ||
                        (byMaterial ? !needs.SequenceEqual(new[]{TradeCoin.ToString(),cost.ToString()}) : needs.Length!=0) ||
                        ((currency || points) && (Word(box,"attach type")!="[account]" ||
                         Word(box,"stackable type")!=(currency?"[material]":"[etc]") ||
                         Number(box,"value",-1)!=(currency?cost*5:0))))
                        throw new InvalidDataException($"典藏兑换商品 {item} 的金币、材料或堆叠数据有误。");
                    if(currency || points)
                    {
                        data.StackLimits.Add(item,limit);
                        data.Binding.Add(item,"[account]");
                        if(currency)data.Coins=new(){[item]=new(cost,100)};
                    }
                    data.Shop.Add(new((uint)npc,(uint)shop,code,cost,jobs,limit,byMaterial?TradeCoin:0,points?200:0));
                    continue;
                }
                if(price<=0 || limit is <1 or >65535)
                    throw new InvalidDataException($"商店 {shop} 中的礼盒 {item} 缺少正数金币价格或有效的堆叠上限。");
                data.Shop.Add(new((uint)npc,(uint)shop,(uint)item,price,jobs,limit));
            }
        }
        if(withMall)
        {
            var shop=data.Shop.Where(s=>s.Npc==400001121 && s.ShopId==400000235 && !authorSales.Contains(s.Item)).ToArray();
            var onSale=CollectionSales(mall!.Single()).Select(i=>ModRules.CollectionRoots[i]).ToHashSet();
            var expected=ModRules.ForestImports.ToArray().ToHashSet();
            expected.UnionWith(ModRules.CollectionRoots.ToArray().Except(onSale));
            var special=new HashSet<uint>{MedalBox};
            if(exchange)
            {
                if(!supremePage.SetEquals(expected.Where(i=>i!=490718429)))
                    throw new InvalidDataException("典藏至尊页与典藏商城不匹配。");
                special.Add(TradeCoin);
                special.Add(PointProduct);
                special.UnionWith(BeadSets);
                expected.UnionWith(special);
            }
            if(hasSkyPage || medalPage.Count!=0 || SkySets.Concat(OrdinarySets).Append(MedalBox).Any(id=>data.Gifts.ContainsKey(id) && !authorSales.Contains(id)))
            {
                if(!skyPage.SetEquals(SkySets) || !ordinaryPage.SetEquals(OrdinarySets.Append(490718429u)) ||
                    !medalPage.SetEquals(special) || SkySets.Concat(OrdinarySets).Append(MedalBox).Any(id=>data.StackLimits.GetValueOrDefault(id)!=99))
                    throw new InvalidDataException("天空套、典藏勋章或典藏普通装扮礼盒页不完整，请重新导入同版 100CN典藏MOD。");
                expected.UnionWith(SkySets);
                expected.UnionWith(OrdinarySets);
                expected.Add(MedalBox);
            }
            if(shop.Length!=expected.Count || !shop.Select(s=>s.Item).ToHashSet().SetEquals(expected) ||
                shop.Any(s=>s.Price!=(exchange?CurrencyPrice(s.Item):1) || s.Jobs!=65535))
                throw new InvalidDataException("典藏商城和森中仙灵的商品必须配套，不能重复上架或漏掉礼盒。");
            foreach(uint item in ModRules.CollectionRoots)
            {
                if(!data.Gifts.TryGetValue(item,out var text) || Number(text,"price",0)!=(exchange && !onSale.Contains(item)?0:1) ||
                   data.StackLimits.GetValueOrDefault(item)!=99 || onSale.Contains(item) && data.Shop.Any(s=>s.Item==item))
                    throw new InvalidDataException($"商城礼盒 {item} 未登记、价格或堆叠有误，或仍在原货架。");
            }
            // CollectionMall 是 0.8.15 及以前的金币货架。旧服务端不能凭它以 1 金币买到新货。
            data.CollectionCera=ModRules.CollectionPrice;
        }
        return data;
    }

    private static string Field(string script,string name) =>
        Regex.Match(script,@"(?ms)^\["+Regex.Escape(name)+@"\][ \t]*\n(.*?)(?=^\[|\z)").Groups[1].Value.Trim();
    private static string[] Fields(string text)=>text.Split((char[]?)null,StringSplitOptions.RemoveEmptyEntries);
    private static string Word(string script,string name) =>
        Field(script,name).Split('\n')[0].Trim().Trim('\x60');
    private static int Number(string script,string name,int fallback) =>
        int.TryParse(Fields(Field(script,name)).FirstOrDefault(),out int value)?value:fallback;

    private static void CheckGift(int id,string text,string type,HashSet<int> allowed)
    {
        int Products(string body,int width)
        {
            var cells=Fields(body);
            if(cells.Length==0 || cells.Length%width!=0)
                throw new InvalidDataException($"礼盒 {id} 奖励字段不完整。");
            for(int i=0;i<cells.Length;i+=width)
            {
                if(!int.TryParse(cells[i],out int item)||item<=0||!allowed.Contains(item))
                    throw new InvalidDataException($"礼盒 {id} 引用未登记的物品 {cells[i]}。");
                if(!int.TryParse(cells[i+1],out int count)||count<=0)
                    throw new InvalidDataException($"礼盒 {id} 中物品 {item} 数量有误。");
                if(width==4 && (!int.TryParse(cells[i+2],out _)||cells[i+3]!="0"))
                    throw new InvalidDataException($"礼盒 {id} 中物品 {item} 需使用永久装扮格式。");
            }
            return cells.Length/width;
        }
        if(type=="[usable cera package]")
        {
            if(Products(Field(text,"package data"),2)>4096)throw new InvalidDataException($"礼盒 {id} 奖励过多。");
            return;
        }
        int selection=Number(text,"booster selection num",-1);
        var pages=new HashSet<(byte,byte)>();
        foreach(Match category in Regex.Matches(text,@"(?ms)^\[booster select category\]\s*(.*?)^\[/booster select category\]"))
        {
            string page=category.Groups[1].Value;
            var header=Regex.Match(page,@"^(\d+)\s+(\d+)\s+");
            if(!byte.TryParse(header.Groups[1].Value,out var a)||!byte.TryParse(header.Groups[2].Value,out var b)||!pages.Add((a,b)))
                throw new InvalidDataException($"礼盒 {id} 页码错误或重复。");
            int count=0;
            var extra=Regex.Replace(page[header.Length..],@"(?ms)^\[(avatar|equipment|stackable|etc|creature|emblem)\]\s*(.*?)^\[/\1\]",m=>{
                count+=Products(m.Groups[2].Value,m.Groups[1].Value=="avatar"?4:2);
                return "";
            });
            if(extra.Trim().Length!=0 || count==0 || selection<0 || selection>count || (selection==0?count:selection)>255)
                throw new InvalidDataException($"礼盒 {id} 第 {a}/{b} 页的奖励或选择数量不支持。");
        }
        if(pages.Count==0)throw new InvalidDataException($"礼盒 {id} 缺少可选页。");
    }
}
