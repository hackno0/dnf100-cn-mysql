#nullable enable
using System;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Collections.Generic;
using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Runtime.CompilerServices;
using PvfCode.Services.PvfNkpi;

namespace PvfCode;

// 仅编入启动器专属的离线合并程序。使用中文 PVF 工具原有的原版模板读写与脚本编译 API。
public static partial class ModArchiveAdapter
{
    private sealed record Part(string Owner,string Target,bool Merge,string Hash,string? RepairKey);
    private sealed record Edit(Part Part,string Content);
    private sealed record Changes(int Count,Dictionary<string,string> Expected,int EmptyMagic,
        string IndexDigest,UiBinding Labels,PoolPrefix Narrow,PoolPrefix WidePool);
    private sealed record ScriptLink(string Where,string Value,string[] Candidates);
    private static readonly UnicodeEncoding Wide=new(false,false,true);
    private static readonly Regex Pair=new(@"^\s*(\d+)\s+`([^`\r\n]+)`\s*(?://.*)?$",RegexOptions.CultureInvariant);
    private static readonly StringComparer Ignore=StringComparer.OrdinalIgnoreCase;

    private static NewNkpiArchive OpenClientArchive(string path,string stage,string work)
    {
        // 从中文工具的整包转换接口取得已验证的同版本模板。每次均从源包转换，
        // 不借用其他版本、发行目录或已导出的缓存。游戏读取的文件仍由原库保存。
        string plain=Path.Combine(work,Guid.NewGuid().ToString("N")+".plain.pvf");
        try
        {
            using var locked=File.OpenRead(path);
            var proof=JsonSerializer.SerializeToElement(PlainNkpiReference.Export(path,plain));
            if(proof.GetProperty("sourceLayout").GetString()!="SegmentedNkpi" ||
                !proof.GetProperty("originalRoundTrip").GetBoolean() ||
                !proof.GetProperty("namePoolsVerified").GetBoolean() ||
                proof.GetProperty("originalSha256").GetString()!=Convert.ToHexString(SHA256.HashData(locked)))
                throw new InvalidDataException("原包回环不一致。");
            using var reference=File.OpenRead(plain);
            if(locked.Length!=reference.Length||
                proof.GetProperty("plainSha256").GetString()!=Convert.ToHexString(SHA256.HashData(reference)))
                throw new InvalidDataException("临时明文与确认的模板不一致。");
            var archive=(NewNkpiArchive)PlainNkpiReference.OpenArchive(plain);
            if(archive.Entries.Count!=proof.GetProperty("entries").GetInt32()||
                archive.OpenedSections!=proof.GetProperty("segments").GetInt32())
                throw new InvalidDataException("原始条目或分段计数与模板不符。");
            archive.SourcePvfPath=path;
            archive.ModTextLayout=new CnTextLayout(reference,archive);
            NewNkpiArchive.Input115Length=locked.Length;
            NewNkpiArchive.Profile115OutputFloor=locked.Length;
            return archive;
        }
        catch (Exception ex) {throw new InvalidDataException(stage+"失败。"+ex.GetBaseException().Message,ex);}
        finally {if(File.Exists(plain))File.Delete(plain);}
    }

    public static void Build(string template,string work,string output)
    {
        var edits=new Dictionary<string,List<Edit>>(Ignore);
        var parts=JsonSerializer.Deserialize<Part[]>(File.ReadAllBytes(Path.Combine(work,"请求.json")))
            ?? throw new InvalidDataException("未找到合并清单。");
        for(int i=0;i<parts.Length;i++)
        {
            var p=parts[i];
            var path=NewNkpiArchive.NormalizePath(p.Target);
            if(path!=p.Target || path.Split('/').Any(s=>s is "" or "." or "..") || path.Contains(':'))
                throw new InvalidDataException("PVF 相对路径不合法。");
            var data=File.ReadAllBytes(Path.Combine(work,"输入",i+".txt"));
            if(Digest(data)!=p.Hash)throw new IOException($"「{p.Owner}」输入已变化，请重新添加。");
            if(!edits.TryGetValue(path,out var list))edits.Add(path,list=new());
            if(p.Merge && path!=CollectionMallPath && Path.GetExtension(path) is not (".lst" or ".str"))
                throw new InvalidDataException($"「{p.Owner}」增量目录仅支持 .lst、.str 和典藏商城指定表，收到 {path}。");
            list.Add(new Edit(p,Decode(data)));
        }
        if(edits.Count==0)throw new InvalidDataException("没有可用的 PVF 文本。");
        var plan=Repack(template,output,edits,work);
        GC.Collect();
        GC.WaitForPendingFinalizers();
        // 仅在玩家实际应用时，回读候选档中受影响的条目；不触碰客户端。
        var candidate=OpenClientArchive(output,"回读合并结果",work);
        try
        {
            if(candidate.Entries.Count!=plan.Count)throw new InvalidDataException("重建后的 PVF 条目数有误。");
            if(candidate.ModTextLayout.IndexDigest!=plan.IndexDigest)
                throw new InvalidDataException("回读时文件查找索引发生变化，已取消合并。");
            plan.Narrow.Require(candidate.StringPool.ModNarrowPool,"窄字符");
            plan.WidePool.Require(candidate.StringPool.ModWidePool,"宽字符");
            int narrowAdded=candidate.StringPool.ModNarrowPool.Length-plan.Narrow.Length;
            int wideAdded=candidate.StringPool.ModWidePool.Length-plan.WidePool.Length;
            // 只有回读时真实登记的空串才有效。Resolve 对越界地址同样返回空文本，
            // 不能单凭返回值为空判断引用有效。
            if(plan.EmptyMagic>=0 && (candidate.StringPool.EmptyStringMagic!=plan.EmptyMagic ||
                candidate.StringPool.Resolve(plan.EmptyMagic)!=string.Empty))
                throw new InvalidDataException("合并后的空文本编号与写入时不一致，已保留原组合。");
            foreach(var e in candidate.Entries)
            {
                var path=NewNkpiArchive.CombinePath(e.Path,e.Name);
                if(!plan.Expected.Remove(path,out var hash))continue;
                if(Digest(candidate.GetFileRawData(e))!=hash)
                    throw new InvalidDataException("重建后资源内容不符。"+path);
                if(plan.Expected.Count==0)break;
            }
            if(plan.Expected.Count!=0)throw new InvalidDataException("重建后缺少 "+plan.Expected.Keys.First());
            File.WriteAllText(Path.Combine(work,"界面核对.txt"),
                $"原版双名称池前缀、文件索引及已登记中文表已回读。窄表新增 {narrowAdded} 字节，宽表新增 {wideAdded} 字节。{plan.Labels.Windows} 份界面展开 {plan.Labels.Bound} 处中文，保留 {plan.Labels.Unresolved} 处未找到唯一原文的已登记表引用。");
        }
        finally{candidate.ReleaseHeavy();}
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static Changes Repack(string template,string output,Dictionary<string,List<Edit>> edits,string work)
    {
        // 客户端展示用的外层礼包不得成为可发放、可开出的服务端物品。
        var gameplayEdits=edits;
        edits=AddCollectionPackages(edits);
        var archive=OpenClientArchive(template,"读取本版原始资料",work);
        archive.SourcePvfPath=template;
        var pool=archive.StringPool;
        var narrow=PoolPrefix.Read(pool.ModNarrowPool);
        var widePool=PoolPrefix.Read(pool.ModWidePool);
        var files=new List<NewNkpiBuildFile>(archive.Entries.Count+edits.Count);
        var expected=new Dictionary<string,string>(Ignore);
        var links=new List<ScriptLink>();
        var baseLists=new Dictionary<string,byte[]>(Ignore);
        var textFiles=new Dictionary<string,NewNkpiFileEntry>(Ignore);
        var windows=new List<NewNkpiFileEntry>();
        var targets=new Dictionary<string,NewNkpiFileEntry>(Ignore);
        var registered=new HashSet<string>(Ignore);
        var report=new List<string>();
        try
        {
            foreach(var e in archive.Entries)
            {
                string path=NewNkpiArchive.CombinePath(e.Path,e.Name);
                var file=new NewNkpiBuildFile{FullPath=path,OriginalIndex=e.OriginalIndex,DataType=e.DataType,
                    IsUpdated=false,RawData=Array.Empty<byte>()};
                files.Add(file);
                if(IsTextIndex(path) || (path.EndsWith(".str",StringComparison.Ordinal) && e.DataType==3))
                {
                    if(IsTextIndex(path) || path is "string/ui.chn.str" or "string/clientonly.chn.str")
                        archive.ModTextLayout.Protect(e);
                    textFiles.TryAdd(path,e);
                }
                else if(e.DataType==3 && path.EndsWith(".xui",StringComparison.OrdinalIgnoreCase))windows.Add(e);
                if(path is "list/equipment.lst" or "list/stackable.lst" or "list/creature.lst" or "list/itemshop.lst")
                    baseLists.Add(path,archive.GetFileRawData(e));
                if(!ReferenceEquals(edits,gameplayEdits) && edits.ContainsKey(path) && !gameplayEdits.ContainsKey(path))
                    throw new InvalidDataException("本版已有同名礼包，请检查展示资料 "+path);
                if(edits.ContainsKey(path)&&!targets.TryAdd(path,e))
                    throw new InvalidDataException("原包里有重复目标 "+path);
            }
            foreach(var (path,entry) in textFiles.Where(p=>IsTextIndex(p.Key)))
            {
                var raw=archive.GetFileRawData(entry);
                DiscoverStrings(raw,pool,registered);
                expected[path]=Digest(raw);
            }
            foreach(var path in edits.Keys.OrderByDescending(IsTextIndex).ThenBy(k=>k,StringComparer.Ordinal).ToArray())
            {
                bool exists=targets.TryGetValue(path,out var entry);
                if(!exists && Path.GetExtension(path) is (".txt" or ".xml" or ".csv"))
                    throw new InvalidDataException($"「{path}」缺少可沿用的原版文本类型，不能作为新脚本加入。");
                int type=exists?entry!.DataType:Path.GetExtension(path) is ".str" or ".lua" or ".xui" or ".cos" or ".json" or ".atlas" ?3:1;
                byte[]? old=exists?archive.GetFileRawData(entry!):null;
                bool crowVisits = path=="list/monster.lst" && edits[path].Any(e=>
                    e.Part.Merge && e.Part.RepairKey=="jewel-crow-monster-v1");
                byte[] raw=Compose(path,edits[path],pool,type,old,registered,links,report);
                if(crowVisits)
                    AddCrowVisits(archive,old??throw new InvalidDataException("缺少怪物清单。"),
                        raw,files,edits,expected,report);
                if(IsTextIndex(path))DiscoverStrings(raw,pool,registered);
                if(exists)
                {
                    var file=files[entry!.OriginalIndex];
                    file.RawData=raw;
                    file.IsUpdated=true;
                }
                else files.Add(new NewNkpiBuildFile{FullPath=path,OriginalIndex=-1,DataType=type,RawData=raw,IsUpdated=true});
                expected[path]=Digest(raw);
            }
            foreach(var path in registered)
                if(!expected.ContainsKey(path)&&textFiles.TryGetValue(path,out var table))
                    expected[path]=Digest(archive.GetFileRawData(table));
            report.Insert(0,$"按优先级处理 {edits.Count} 个 PVF 路径，找到 {textFiles.Keys.Count(IsTextIndex)} 份文字目录，登记 {registered.Count} 张表。");
            File.WriteAllLines(Path.Combine(work,"合并明细.txt"),report,Encoding.UTF8);
            var bound=BindUiLabels(archive,textFiles,windows,files,expected);
            // 仅检查增量物品表明确引用的脚本，允许引用其他已启用作品的新增文件。
            if(links.Count>0)
            {
                var unresolved=links.SelectMany(link=>link.Candidates).ToHashSet(Ignore);
                foreach(var file in files)
                {
                    unresolved.Remove(file.FullPath);
                    if(unresolved.Count==0)break;
                }
                var missing=links.FirstOrDefault(link=>link.Candidates.All(unresolved.Contains));
                if(missing!=null)throw new InvalidDataException($"{missing.Where} 引用了不存在的脚本 {missing.Value}。请检查路径和需要一起启用的作品。");
            }
            var rules=CompileRules(gameplayEdits,baseLists,pool);
            int emptyMagic=pool.EmptyStringMagic;
            archive.SaveWithTemplate(output,files,pool,archive.Header.Guid,null);
            if(!string.IsNullOrEmpty(archive.LastSkDatPath))throw new InvalidDataException("此组合超出本版可直接使用的容量，已取消切换。");
            using(var generated=File.OpenRead(output))rules.Pvf=Convert.ToHexString(SHA256.HashData(generated));
            File.WriteAllBytes(Path.Combine(work,"作品规则.json"),JsonSerializer.SerializeToUtf8Bytes(rules));
            return new Changes(files.Count,expected,emptyMagic,archive.ModTextLayout.IndexDigest,bound,narrow,widePool);
        }
        finally {archive.ReleaseHeavy();}
    }

    private static void AddCrowVisits(NewNkpiArchive archive,byte[] baseline,byte[] active,
        List<NewNkpiBuildFile> files,Dictionary<string,List<Edit>> edits,
        Dictionary<string,string> expected,List<string> report)
    {
        const int offset=300000000;
        const string index="list/monster.lst";
        int[] sourceIds=[109012085,109012100,109012104,109012108,109012116,109012120,
                        109012761,109012766,109012769,109012770,109012771,109012772];
        var pool=archive.StringPool;
        var needed=sourceIds.Concat(sourceIds.Select(v=>v+offset)).ToHashSet();
        Dictionary<int,string> Paths(byte[] bytes)
        {
            int idPos=ListOrder(index,bytes)?5:0;
            var rows=new Dictionary<int,string>();
            for(int i=0;i<bytes.Length;i+=10)
            {
                int id=RowInt(bytes,i+idPos);
                if(!needed.Contains(id)) continue;
                string relative=NewNkpiArchive.NormalizePath(pool.Resolve(RowInt(bytes,i+5-idPos)));
                if(!rows.TryAdd(id,relative))
                    throw new InvalidDataException($"黑鸦之境怪物编号重复 {id}。");
            }
            return rows;
        }
        var old=Paths(baseline);
        var current=Paths(active);
        var sources=new Dictionary<string,(string Target,int Hp)>(Ignore);
        var additions=new HashSet<string>(Ignore);
        foreach(int id in sourceIds)
        {
            if(!old.TryGetValue(id,out var origin) || !origin.EndsWith(".mob",StringComparison.OrdinalIgnoreCase)
                || !current.TryGetValue(id,out var originalTarget) || !Ignore.Equals(origin,originalTarget)
                || old.ContainsKey(id+offset) || !current.TryGetValue(id+offset,out var target)
                || !Ignore.Equals(target,origin[..^4]+"_crow10.mob") || edits.ContainsKey(target)
                || !additions.Add(target))
                throw new InvalidDataException($"黑鸦之境乱入编号或原始路径冲突。{id}");
            int hp=id is 109012100 or 109012104 or 109012108 or 109012766 or 109012769 or 109012770
                ?9360000:7800000;
            sources.Add(origin,(target,hp));
        }

        foreach(var e in archive.Entries)
        {
            var path=NewNkpiArchive.CombinePath(e.Path,e.Name);
            if(additions.Contains(path))
                throw new InvalidDataException("黑鸦之境乱入脚本已被占用。"+path);
            if(!sources.TryGetValue(path,out var item))continue;
            if(e.DataType!=1 || expected.ContainsKey(item.Target))
                throw new InvalidDataException("黑鸦之境乱入原档类型或数量不符。"+path);
            var data=(byte[])archive.GetFileRawData(e).Clone();
            if(data.Length%5!=0)throw new InvalidDataException("黑鸦之境怪物脚本格式不符。"+path);
            int hpCell=-1;
            bool section=false;
            for(int pos=0;pos+5<=data.Length;pos+=5)
            {
                if(data[pos]==3)
                {
                    section=pool.Resolve(RowInt(data,pos))=="[ability category]";
                    continue;
                }
                if(!section || data[pos]!=6 || pool.Resolve(RowInt(data,pos))!="[HP MAX]")continue;
                if(hpCell!=-1 || pos+15>data.Length || data[pos+5]!=6 ||
                    pool.Resolve(RowInt(data,pos+5))!="*" || data[pos+10]!=0 || RowInt(data,pos+10)!=item.Hp)
                    throw new InvalidDataException("黑鸦之境怪物生命系数不符。"+path);
                hpCell=pos+11;
            }
            if(hpCell<0) throw new InvalidDataException("黑鸦之境怪物缺少生命系数。"+path);
            BinaryPrimitives.WriteInt32LittleEndian(data.AsSpan(hpCell,4),item.Hp/10);
            files.Add(new NewNkpiBuildFile {FullPath=item.Target,OriginalIndex=-1,DataType=1,
                RawData=data,IsUpdated=true});
            expected.Add(item.Target,Digest(data));
        }
        if(!additions.All(expected.ContainsKey))
            throw new InvalidDataException("黑鸦之境乱入资料缺少本版怪物脚本。");
        report.Add("黑鸦之境 12 个乱入角色按原表减血 90%，原怪物不变。");
    }

    private static byte[] CompileOne(string path,Edit patch,NewNkpiStringPool pool,int type,byte[]? old)
    {
        try
        {
            string text=patch.Content;
            if(type==3)return EncodeTextLike(old,text);
            if(type!=1)throw new InvalidDataException("此条目不是可编译的脚本或文本。");
            if(!text.TrimStart().StartsWith("#PVF_File",StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("缺少 #PVF_File 文件头。");
            byte[] result=NewNkpiScriptCodec.CompileToNewScript(text,pool,old is not null);
            if(old!=null)
            {
                result=NewNkpiScriptCodec.PreserveNumericTypes(old,result);
                var encoded=result;
                result=NewNkpiScriptCodec.PreserveStringTokenValues(old,result,pool);
                result=NewNkpiScriptCodec.ReplaceEscapePlaceholders(old,result,path,new List<string>());
                // 原档中的无效地址也会被解析为空。只沿用编译器刚刚确认的合法空串，
                // 防止保留旧词元时把 -1 写回。数值字段（例如技能目标 -1）不参与。
                for(int i=0;i+5<=result.Length;i+=5)
                {
                    if(result[i] is not (5 or 6 or 7))continue;
                    var cell=result.AsSpan(i+1,4);
                    int value=BinaryPrimitives.ReadInt32LittleEndian(cell);
                    if(value>=0)continue;
                    if(value!=-1 || pool.EmptyStringMagic<0 || encoded[i]!=result[i] ||
                        BinaryPrimitives.ReadInt32LittleEndian(encoded.AsSpan(i+1,4))!=pool.EmptyStringMagic)
                        throw new InvalidDataException($"第 {i/5+1} 个字段的文本编号无效。");
                    BinaryPrimitives.WriteInt32LittleEndian(cell,pool.EmptyStringMagic);
                }
                NewNkpiScriptCodec.EnsureNoNewOrphanTokens(old,result,pool,path);
            }
            if(result.Length==0)throw new InvalidDataException("编译结果为空。");
            return result;
        }
        catch(Exception e){throw new InvalidDataException($"「{patch.Part.Owner}」{path}　{e.Message}",e);}
    }

    private static IEnumerable<(string Line,string Where)> Lines(Edit e)
    {
        using var reader=new StringReader(e.Content);
        int row=0;
        while(reader.ReadLine() is string line)
        {
            row++;
            var v=line.TrimStart();
            if(v.Length==0||v.StartsWith("//")||v.TrimEnd().Equals("#PVF_File",StringComparison.OrdinalIgnoreCase))continue;
            yield return(v,$"「{e.Part.Owner}」第 {row} 行");
        }
    }

    private static string Digest(byte[] data)=>Convert.ToHexString(SHA256.HashData(data));
    private static string Decode(byte[] data)
    {
        if(data.AsSpan().StartsWith(Encoding.UTF8.GetPreamble()))return new UTF8Encoding(false,true).GetString(data,3,data.Length-3);
        if(data.AsSpan().StartsWith(Encoding.Unicode.GetPreamble()))return Wide.GetString(data,2,data.Length-2);
        if(data.AsSpan().StartsWith(Encoding.BigEndianUnicode.GetPreamble()))return new UnicodeEncoding(true,false,true).GetString(data,2,data.Length-2);
        if(data.Length>=4 && data[1]==0 && data[3]==0)return Wide.GetString(data);
        if(data.Length>=4 && data[0]==0 && data[2]==0)return new UnicodeEncoding(true,false,true).GetString(data);
        try{return new UTF8Encoding(false,true).GetString(data);}
        catch(DecoderFallbackException){return Encoding.GetEncoding(936,EncoderFallback.ExceptionFallback,DecoderFallback.ExceptionFallback).GetString(data);}
    }
}
