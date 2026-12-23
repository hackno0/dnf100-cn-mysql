#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Buffers.Binary;
using System.Text;
using System.Text.RegularExpressions;
using PvfCode.Services.PvfNkpi;
using CN100.Mods;

namespace PvfCode;

public static partial class ModArchiveAdapter
{
    private static bool IsTextIndex(string path) => path is "list/n_string.lst" or "list/n_string_cnkr.lst";

    private static void DiscoverStrings(byte[] bytes,NewNkpiStringPool pool,HashSet<string> paths)
    {
        if(bytes.Length%5!=0)throw new InvalidDataException("文字目录的词元被截断。");
        for(int i=0;i<bytes.Length;i+=5)
        {
            if(bytes[i] is not (6 or 8 or 10))continue;
            string path=NewNkpiArchive.NormalizePath(pool.Resolve(BinaryPrimitives.ReadInt32LittleEndian(bytes.AsSpan(i+1))));
            if(path.EndsWith(".str",StringComparison.OrdinalIgnoreCase))paths.Add(path);
        }
    }

    private const string ForestShop="itemshop/chn_2022_laborday_shop.shp";
    private static readonly Regex ForestPage=new(
        @"(?ms)^[ \t]*\[tab\]\s*\{8\s*=\s*\x60<5::(m04_shop_(?:supreme|normal|sky|medal)(?:_[0-9]+)?|mod_shop_[a-z0-9][a-z0-9_]{1,63})>\x60\s*\}(?:(?!^[ \t]*\[/?tab\]).)*?^[ \t]*\[/tab\][ \t]*\r?$",
        RegexOptions.CultureInvariant);

    private const string CollectionMallPath="etc/(r)cerashop.etc";

    // MOD-0002。使用原来的商品号，转入森中仙灵的两盒留空，禁止后续商品前移。
    private static bool ForestAvatar(uint item) => item is 490948162 or 490948161;
    private static int CollectionDisplay(int index)=>490990101+index;
    private static int CollectionPreview(int index)=>490991101+index;
    private static int[] CollectionSales(Edit edit)
    {
        var rows=Lines(edit).Select(x=>x.Line.Trim()).ToArray();
        bool current=rows.Length>1 && rows[0]=="[package]" && rows[^1]=="[/package]";
        bool legacy=rows.Length>1 && rows[0]=="[item etc]" && rows[^1]=="[/item etc]";
        if(!current && !legacy)throw new InvalidDataException("请使用完整的典藏商城增量表。");
        var indexes=new List<int>();
        for(int i=0;i<ModRules.CollectionRoots.Length;i++)
        {
            uint sale=ModRules.FirstCollectionSale+(uint)i, item=ModRules.CollectionItem(sale);
            if(current && ForestAvatar(item))continue;
            // 旧版作品的 [item etc] 只用作编号白名单，继续以点券结算。
            string expected=legacy?$"{sale} {item} 1 1 0 0 `1个` 0 0":
                $"{sale} {item} 0 0 {ModRules.CollectionPrice} `` 0 0 -1 -1 255";
            int pos=indexes.Count+1;
            if(pos>=rows.Length-1 || string.Join(" ",Fields(rows[pos]))!=expected)
                throw new InvalidDataException($"典藏商城商品 {sale} 与本版清单不符。");
            indexes.Add(i);
        }
        if(rows.Length!=indexes.Count+2)throw new InvalidDataException("典藏商城商品数有误。");
        return indexes.ToArray();
    }

    // 商城只展开外盒的第一件。把可穿的装扮和随附赠品分开，避免将子盒、赠品当成可穿部位。
    // 自选盒保持原号、原页列和发奖流程，下面的两个编号只在客户端的清单中登记。
    private static Dictionary<string,List<Edit>> AddCollectionPackages(Dictionary<string,List<Edit>> input)
    {
        if(!input.TryGetValue(CollectionMallPath,out var mall) || !mall.Any(m=>m.Part.Merge))return input;
        const string list="list/stackable.lst", words="string/stackable.chn.str";
        if(mall.Count!=1 || !input.TryGetValue(list,out var sources) || !input.TryGetValue(words,out var strings))
            throw new InvalidDataException("典藏商城与自选盒资料不完整。");
        var edits=new Dictionary<string,List<Edit>>(input,Ignore);
        var extra=new StringBuilder("#PVF_File\n");
        var part=mall[0].Part;
        var labels=new Dictionary<string,string>();
        foreach(var text in strings.Where(t=>t.Part.Owner==part.Owner))
        foreach(var (line,_) in Lines(text))
        {
            var pair=line.Split('>',2);
            if(pair.Length==2 && pair[0].StartsWith("m05_",StringComparison.Ordinal))
                labels[pair[0]]=pair[1].Trim();
        }
        string Root(uint id)
        {
            if(!input.TryGetValue($"stackable/m05/{id}.stk",out var files) ||
                files.Count!=1 || files[0].Part.Merge || files[0].Part.Owner!=part.Owner)
                throw new InvalidDataException($"典藏商城缺少唯一的配套自选盒 {id}。");
            string text=string.Join("\n",Lines(files[0]).Select(x=>x.Line.TrimEnd()));
            if(Word(text,"stackable type")!="[booster selection]" || Field(text,"name").Length==0 ||
               Field(text,"icon").Length==0 || !text.Contains("[booster select category]") || text.Contains("[package data]"))
                throw new InvalidDataException($"自选盒 {id} 缺少名称、图标或选择资料。");
            return text;
        }
        void Register(int display,string content)
        {
            string path=$"stackable/m05mall/{display}.stk";
            extra.Append($"{display}\t`{path}`\n");
            if(!edits.TryAdd(path,new(){new Edit(part with {Target=path,Merge=false},content)}))
                throw new InvalidDataException($"商城礼包路径被其他作品使用 {path}。");
        }
        static string Link(string key)=>"{8=`<13::"+key+">`}";
        static string RoleKey(string label)=>label switch
        {
            "鬼剑士(男)"=>"1","鬼剑士(女)"=>"2","格斗家(男)"=>"4","格斗家(女)"=>"5",
            "神枪手(男)"=>"7","神枪手(女)"=>"8","魔法师(男)"=>"10","魔法师(女)"=>"11",
            "圣职者(男)"=>"13","圣职者(女)"=>"14","暗夜使者"=>"15","守护者"=>"72",
            "魔枪士"=>"73","枪剑士"=>"92","黑暗武士"=>"19","缔造者"=>"20",
            _=>throw new InvalidDataException($"商城预览未知职业 {label}。")
        };
        static IEnumerable<string> Pages(string text) => Regex.Matches(text,
            @"(?ms)^\[booster select category\]\s*(.*?)^\[/booster select category\]").Select(x=>x.Groups[1].Value);
        foreach(int i in CollectionSales(mall[0]))
        {
            uint item=ModRules.CollectionRoots[i];
            string box=Root(item);
            var headings=new List<string>();
            var colors=new List<string>();
            var parts=new StringBuilder();
            int columns=0;
            string? bonus=null;
            void AvatarRows(uint id,string body)
            {
                var shape=Fields(Field(body,"booster category num")).Select(int.Parse).ToArray();
                int width=shape.Length==3?shape[2]:1;
                if(shape.Length is <2 or >3 || shape[0]!=shape.Length-1 || shape[1] is <1 or >16 ||
                   width is <1 or >8 || (columns!=0 && width!=columns))
                    throw new InvalidDataException($"商城预览 {id} 缺少职业或款式。");
                columns=width;
                var pages=Pages(body).ToArray();
                if(pages.Length!=shape[1]*width)throw new InvalidDataException($"商城预览 {id} 缺页。");
                for(int row=0;row<shape[1];row++)
                {
                    string key=$"m05_p{id}_{row}";
                    if(!labels.TryGetValue(key,out var title) || title.Length==0)
                        throw new InvalidDataException($"商城预览 {id} 缺少职业名。");
                    // 共享外观的两个职业分别列出。转职子盒沿用原转职名称和四列款式。
                    foreach(string label in title.Split('/'))
                    {
                        int a=headings.Count;
                        headings.Add(Link(id==item?"booster_category_"+RoleKey(label):key));
                        for(int b=0;b<width;b++)
                        {
                            string entry=pages[row*width+b];
                            var header=Fields(entry);
                            if(header.Length<3 || header[0]!=row.ToString() || header[1]!=b.ToString())
                                throw new InvalidDataException($"商城预览 {id} 行列顺序有误。");
                            var pieces=Fields(Field(entry,"avatar"));
                            if(pieces.Length is <4 or >40 || pieces.Length%4!=0)
                                throw new InvalidDataException($"商城预览 {id} 缺少装扮或部位过多。");
                            parts.Append($"[booster select category]\n{a}\t{b}\n[avatar]\n")
                                .AppendJoin('\t',pieces).Append("\n[/avatar]\n[/booster select category]\n");
                            string color=$"m05_s{id}_{row}_{b}";
                            if(width==1)color="booster_category_avatar_type_1";
                            else if(!labels.TryGetValue(color,out var name) || name.Length==0)
                                throw new InvalidDataException($"商城预览 {id} 缺少款式名。");
                            else if(name.Length==2 && name[1]=='款' && name[0] is >= 'A' and <= 'E')
                                color="booster_category_avatar_type_"+(name[0]-'A'+1);
                            colors.Add(Link(color));
                        }
                    }
                }
            }
            bool layered=item is 490947330 or 490947689;
            foreach(string page in Pages(box))
            {
                var items=Fields(Field(page,"stackable"));
                if(layered)
                {
                    if(items.Length<2 || items[1]!="1" || !uint.TryParse(items[0],out uint child))
                        throw new InvalidDataException($"商城预览 {item} 需要职业子盒。");
                    AvatarRows(child,Root(child));
                    items=items[2..];
                }
                var gifts=string.Join("\t",items);
                if(bonus!=null && bonus!=gifts)throw new InvalidDataException($"商城预览 {item} 存在分支赠品。");
                bonus=gifts;
            }
            if(!layered)AvatarRows(item,box);
            if(headings.Count is <1 or >127 || headings.Count*columns!=colors.Count)
                throw new InvalidDataException($"商城预览 {item} 行列不完整。");
            string name=Field(box,"name"), displayName=labels.ContainsKey($"m05_w{item}")?Link($"m05_w{item}"):name;
            string Header(string title,int rarity,bool outer)=>
                $"#PVF_File\n[name]\n{title}\n[explain]\n{Field(box,"explain")}\n[grade]\n1\n[rarity]\n{rarity}\n"+
                "[usable job]\n`[all]`\n[/usable job]\n"+(outer?"[attach type]\n`[account]`\n":"")+
                $"[minimum level]\n1\n[icon]\n{Field(box,"icon")}\n";
            string preview=Header(name,2,false)+$"[icon mark]\n{Field(box,"icon mark")}\n"+
                "[stackable type]\n`[booster selection]`\n0\n[move wav]\n`BONE_TOUCH`\n"+
                "[default select auto job and growType]\n1\n"+
                $"[booster category num]\n2\t{headings.Count}\t{columns}\n[booster selection num]\n0\n"+
                parts+"[booster category name]\n"+Link("booster_category_defaulttext_0")+"\t"+
                string.Join('\t',headings)+"\t"+Link("booster_category_defaulttext_7")+"\t"+
                string.Join('\t',colors)+"\n[/booster category name]\n"+
                "[action usable place]\n`[seria room]`\n`[village]`\n`[dont use assult]`\n[/action usable place]\n";
            int inner=CollectionPreview(i);
            string outer=Header(displayName,3,true)+
                "[stackable type]\n`[usable cera package]`\n0\n[move wav]\n`BONE_TOUCH`\n"+
                $"[package data]\n{inner}\t1"+(string.IsNullOrEmpty(bonus)?"":"\t"+bonus)+"\n[/package data]\n";
            Register(CollectionDisplay(i),outer);
            Register(inner,preview);
        }
        edits[list]=new List<Edit>(sources){new Edit(part with {Target=list},extra.ToString())};
        return edits;
    }

    private static byte[] AppendCollectionMall(Edit edit,NewNkpiStringPool pool,byte[] original,List<string> report)
    {
        var indexes=CollectionSales(edit);
        int count=indexes.Length;
        var packages=new StringBuilder();
        var buttons=new StringBuilder();
        var noGift=new StringBuilder();
        foreach(int i in indexes)
        {
            uint sale=ModRules.FirstCollectionSale+(uint)i;
            packages.Append($"{sale} {CollectionDisplay(i)} 0 0 {ModRules.CollectionPrice} `` 0 0 -1 -1 255\n");
            buttons.Append(sale).Append(" 0 1 1\n");
            noGift.Append(sale).Append('\n');
        }
        byte[] Encode(string text)=>NewNkpiScriptCodec.CompileToNewScript(text,pool);
        var additions=new Dictionary<string,byte[]>(StringComparer.Ordinal)
        {
            ["[/package]"]=Encode(packages.ToString()),
            ["[/gift disallowance]"]=Encode(noGift.ToString()),
            ["[/btn control]"]=Encode(buttons.ToString())
        };
        // 只在三个结束标记前插入，保留原商城所有旧词元和位置顺序。
        if(original.Length%ScriptTokenSize!=0)throw new InvalidDataException("商城词元不完整。");
        using var output=new MemoryStream(original.Length+count*16*ScriptTokenSize);
        int start=0;
        for(int pos=0;pos<original.Length;pos+=ScriptTokenSize)
        {
            int n=BinaryPrimitives.ReadInt32LittleEndian(original.AsSpan(pos+1));
            if(original[pos]==0 && ModRules.CollectionItem((uint)n)!=0)
                throw new InvalidDataException($"商城原有编号与典藏商品 {n} 冲突，未合并。");
            if(original[pos]!=3 || !additions.Remove(pool.Resolve(n),out var extra))continue;
            output.Write(original,start,pos-start);
            output.Write(extra);
            start=pos;
        }
        if(additions.Count!=0 || output.Length-start!=count*16*ScriptTokenSize)
            throw new InvalidDataException("商城缺少本版礼包、禁赠或按钮表，未合并。");
        output.Write(original,start,original.Length-start);
        report.Add($"{CollectionMallPath} · 特别礼包上架典藏装扮礼盒 {count} 个，每盒 {ModRules.CollectionPrice} 点券，原商城内容保留。");
        return output.ToArray();
    }


    private static byte[] Compose(string path,List<Edit> edits,NewNkpiStringPool pool,int type,byte[]? original,
        HashSet<string> strings,List<ScriptLink> links,List<string> report)
    {
        if(path==CollectionMallPath && edits.Any(e=>e.Part.Merge))
        {
            if(type!=1 || original==null || edits.Count!=1)
                throw new InvalidDataException("缺少本版商城或有多个作品同时修改商城，请保留一份典藏商城。");
            return AppendCollectionMall(edits[0],pool,original,report);
        }
        // 保留原店与其他来源。独立作者在 mod_shop_ 下以自己的唯一文字键追加页签。
        if(type==1 && original!=null && Ignore.Equals(path,ForestShop))
        {
            var pages=new Dictionary<string,string>(StringComparer.Ordinal);
            var remaining=new List<Edit>();
            Edit? owner=null;
            foreach(var edit in edits)
            {
                var tabs=ForestPage.Matches(edit.Content);
                if(tabs.Count==0){remaining.Add(edit);continue;}
                owner=edit;
                foreach(Match tab in tabs)
                {
                    string key=tab.Groups[1].Value;
                    if(!pages.TryAdd(key,tab.Value.Trim()))
                        throw new InvalidDataException($"森中仙灵页签 {key} 重复，请使用不同的文字键。");
                }
            }
            if(owner!=null)
            {
                var currentShop=remaining.Count==0?original:
                    Compose(path,remaining,pool,type,original,strings,links,report);
                var active=NewNkpiScriptCodec.DecompileNewScript(currentShop,pool);
                active=ForestPage.Replace(active,"");
                int end=active.LastIndexOf("[/sell info]",StringComparison.Ordinal);
                if(end<0 || !active.Contains("[sell info]",StringComparison.Ordinal))
                    throw new InvalidDataException("森中仙灵原店缺少商品列表，无法添加作品页。");
                if(!active.TrimStart().StartsWith("#PVF_File",StringComparison.OrdinalIgnoreCase))
                    active="#PVF_File\n"+active;
                end=active.LastIndexOf("[/sell info]",StringComparison.Ordinal);
                var joined=new Edit(owner.Part,active.Insert(end,"\n"+string.Join("\n\n",pages.Values)+"\n\n"));
                var compiled=CompileOne(path,joined,pool,type,currentShop);
                edits.Clear();
                edits.Add(joined);
                report.Add($"{path} · 保留本期商店，按文字键追加 {pages.Count} 个作品页签。");
                return compiled;
            }
        }
        var first=edits[0];
        if(original==null&&first.Part.Merge)
            throw new InvalidDataException($"「{first.Part.Owner}」找不到可追加的表 {path}。新文件请放到 pvf 目录。");
        if(type==3 && (strings.Contains(path) || (path.EndsWith(".str") && edits.Any(e=>e.Part.Merge))))
        {
            var merged=MergeRegisteredText(path,original??Array.Empty<byte>(),edits,report);
            report.Add($"{path} · 文字按键合并，来源 {string.Join("、",edits.Select(e=>e.Part.Owner).Distinct())}。");
            return merged;
        }
        if(type!=1)
        {
            if(edits.Any(e=>e.Part.Merge))throw new InvalidDataException($"不支持此表的增量类型 {path}。");
            if(edits.Count>1)report.Add($"{path} · 普通文本按顺序覆盖，采用「{edits[^1].Part.Owner}」。");
            return CompileOne(path,edits[^1],pool,type,original);
        }

        byte[]? current=original;
        string? last=null;
        var owners=new Dictionary<int,string>();
        bool list=path.EndsWith(".lst",StringComparison.Ordinal);
        bool needsRules=path is "list/equipment.lst" or "list/stackable.lst" or "list/creature.lst";
        foreach(var part in edits)
        {
            if(part.Part.Merge)
            {
                if(!list || current==null)throw new InvalidDataException("增量目标不是已有清单。"+path);
                current=OverlayList(path,current,part,pool,owners,report);
            }
            else
            {
                var incoming=CompileOne(path,part,pool,type,original);
                if(last==null)current=incoming;
                else if(original!=null)
                    current=MergeScriptVersions(path,original,current!,incoming,last,part.Part.Owner,report);
                else
                {
                    if(!incoming.AsSpan().SequenceEqual(current))
                        report.Add($"{path} · 新文件没有共同原版，采用「{part.Part.Owner}」覆盖「{last}」。");
                    current=incoming;
                }
                owners.Clear();
            }
            last=part.Part.Owner;
        }
        if(current==null)throw new InvalidDataException("未生成脚本。"+path);
        // 服务规则和引用检查必须使用最终胜出的路径，低优先级的旧路径不再生效。
        if(needsRules || (list && edits.Any(e=>e.Part.Merge)))
        {
            var text=SummarizeList(path,current,original,pool,links,needsRules);
            var final=edits[^1];
            edits.Clear();
            edits.Add(new Edit(final.Part with {Merge=true},text));
        }
        else if(edits.Count>1)
        {
            var final=edits[^1];
            string active=original==null?final.Content:NewNkpiScriptCodec.DecompileNewScript(current,pool);
            edits.Clear();
            edits.Add(new Edit(final.Part,active));
        }
        return current;
    }

    private static readonly Regex ReversePair=new(@"^\s*\x60([^\x60\r\n]+)\x60\s+(\d+)\s*(?://.*)?$",RegexOptions.CultureInvariant);
    private static int RowInt(byte[] raw,int pos) => BinaryPrimitives.ReadInt32LittleEndian(raw.AsSpan(pos+1));
    private static bool ListOrder(string path,byte[] raw,bool fallback=false)
    {
        if(raw.Length==0)return fallback;
        bool reverse=raw[0]!=0;
        if(raw.Length%10!=0)throw new InvalidDataException($"清单 {path} 存在不完整的编号或路径。");
        for(int i=0;i<raw.Length;i+=10)
            if(raw[i+(reverse?5:0)]!=0||raw[i+(reverse?0:5)] is not (6 or 8 or 10))
                throw new InvalidDataException($"清单 {path} 第 {i/10+1} 项不是编号与字符串。");
        return reverse;
    }

    private static byte[] OverlayList(string table,byte[] old,Edit edit,NewNkpiStringPool pool,
        Dictionary<int,string> owners,List<string> report)
    {
        var rows=Lines(edit).ToList();
        if(rows.Count==0)throw new InvalidDataException($"{table} 未提供清单条目。");
        bool reverse=ListOrder(table,old,ReversePair.IsMatch(rows[0].Line));
        int idPos=reverse?5:0, textPos=5-idPos;
        var positions=new Dictionary<int,int>();
        for(int i=0;i<old.Length;i+=10)positions.TryAdd(RowInt(old,i+idPos),i);
        int tail=old.Length,added=0,replaced=0;
        var data=new byte[checked(old.Length+10*rows.Count)];
        old.CopyTo(data,0);
        foreach(var (line,where) in rows)
        {
            var m=(reverse?ReversePair:Pair).Match(line);
            if(!m.Success||!int.TryParse(m.Groups[reverse?2:1].Value,out int id))
                throw new InvalidDataException(where+" 应与原表的编号和字符串顺序一致。");
            string value=m.Groups[reverse?1:2].Value.Replace('\\','/');
            if(value.Split('/').Any(s=>s is "" or "." or "..")||value.Contains(':')||value.Any(char.IsControl))
                throw new InvalidDataException(where+" 资料路径不合法。");
            if(!positions.TryGetValue(id,out int pos))
            {
                pos=tail;tail+=10;positions.Add(id,pos);added++;
                BinaryPrimitives.WriteInt32LittleEndian(data.AsSpan(pos+idPos+1),id);
                data[pos+textPos]=6;
            }
            else
            {
                if(pool.Resolve(RowInt(data,pos+textPos))==value){owners[id]=where;continue;}
                if (edit.Part.RepairKey is "jewel-crow-monster-v1" or "jewel-crow-effect-v1")
                    throw new InvalidDataException($"{table} 的编号 {id} 已指向其他资源，保留当前组合，未覆盖。");
                if(owners.TryGetValue(id,out var prev))report.Add($"{table} · 编号 {id} 采用 {where}，覆盖 {prev}。");
                replaced++;
            }
            owners[id]=where;
            BinaryPrimitives.WriteInt32LittleEndian(data.AsSpan(pos+textPos+1),pool.GetOrAddMagic(value));
        }
        report.Add($"{table} · 「{edit.Part.Owner}」按编号新增 {added}，改写 {replaced}。");
        Array.Resize(ref data,tail);
        return data;
    }

    private static string SummarizeList(string table,byte[] final,byte[]? old,NewNkpiStringPool pool,
        List<ScriptLink> links,bool includeRows)
    {
        bool reverse=ListOrder(table,final);
        int idAt=reverse?5:0, textAt=5-idAt;
        var prior=new Dictionary<int,int>();
        if(old is {Length:>0})
        {
            if(ListOrder(table,old)!=reverse)throw new InvalidDataException("清单方向与原版不一致。"+table);
            for(int i=0;i<old.Length;i+=10)prior.TryAdd(RowInt(old,i+idAt),RowInt(old,i+textAt));
        }
        var lines=new StringBuilder();
        for(int i=0;i<final.Length;i+=10)
        {
            int id=RowInt(final,i+idAt), offset=RowInt(final,i+textAt);
            if(prior.TryGetValue(id,out var oldOffset)&&oldOffset==offset)continue;
            string name=pool.Resolve(offset).Replace('\\','/');
            if(includeRows)lines.Append(id).Append(" \x60").Append(name).AppendLine("\x60");
            string ext=Path.GetExtension(name).ToLowerInvariant();
            if(ext is not (".equ" or ".stk"))continue;
            string root=ext==".stk"?"stackable/":"equipment/";
            links.Add(new ScriptLink($"{table} 编号 {id}",name,[name,table[..(table.LastIndexOf('/')+1)]+name,root+name]));
        }
        return lines.ToString();
    }
}
