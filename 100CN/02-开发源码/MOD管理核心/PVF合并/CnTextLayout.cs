#nullable enable
using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text.RegularExpressions;
using PvfCode.Services.PvfNkpi;

namespace PvfCode;

// 100CN 的 HASH 名称和目录配对有自己的顺序，且多于物理目录条目。
// 原始数据来自本轮工作区读取接口产生的临时明文。这里只扩展索引，不重排旧记录。
internal sealed class CnTextLayout
{
    private readonly byte[] index;
    private readonly int oldCount, pairCount, sortedStart, sortedCount;
    private readonly HashSet<int> protectedGroups=new();
    internal string IndexDigest {get;private set;}

    internal CnTextLayout(FileStream reference,NewNkpiArchive archive)
    {
        oldCount=archive.Entries.Count;
        reference.Position=checked(48L+24L*oldCount);
        index=new byte[archive.Header.HashTableSize];
        reference.ReadExactly(index);
        pairCount=Read(0);
        sortedStart=checked(8+pairCount*8);
        sortedCount=Read(sortedStart-4);
        if(pairCount<0||sortedCount<0||sortedStart+sortedCount*4L!=index.Length)
            throw new InvalidDataException("本版文件查找索引长度不符。");
        IndexDigest=Convert.ToHexString(SHA256.HashData(index));
    }

    internal void Protect(NewNkpiFileEntry entry) => protectedGroups.Add(entry.ChunkIndex);
    internal bool PreserveGroup(int group) => protectedGroups.Contains(group);
    private int Read(int pos)=>BinaryPrimitives.ReadInt32LittleEndian(index.AsSpan(pos));
    private int SortedOffset(int pos)=>Read(sortedStart+pos*4);

    internal byte[] ExtendIndex(List<NewNkpiFileEntry> files,NewNkpiStringPool pool)
    {
        if(files.Count<oldCount)throw new InvalidDataException("不允许删除原包索引。");
        var pairs=new List<long>();
        var unique=new HashSet<long>();
        var names=new HashSet<int>();
        for(int i=oldCount;i<files.Count;i++)
        {
            var entry=files[i];
            if(entry.OriginalIndex>=0||entry.NameOffset<0)
                throw new InvalidDataException("新增文件未按原包目录顺序追加。");
            long tuple=((long)entry.PathOffset<<32)|(uint)entry.NameOffset;
            if(unique.Add(tuple))pairs.Add(tuple);
            names.Add(entry.NameOffset);
            if(entry.PathOffset>=0)names.Add(entry.PathOffset);
        }
        // 原包有仅在查找表中登记的路径。复用已登记项，不依照物理文件数裁掉它们。
        for(int i=0;i<pairCount&&unique.Count!=0;i++)
            unique.Remove(BinaryPrimitives.ReadInt64LittleEndian(index.AsSpan(4+i*8)));
        pairs.RemoveAll(p=>!unique.Contains(p));
        for(int i=0;i<sortedCount&&names.Count!=0;i++)names.Remove(SortedOffset(i));

        var added=names.Select(id=>(Id:id,Text:pool.Resolve(id)))
            .OrderBy(item=>item.Text,StringComparer.Ordinal).ThenBy(item=>item.Id);
        using var buffer=new MemoryStream(checked(index.Length+pairs.Count*8+names.Count*4));
        using var writer=new BinaryWriter(buffer);
        writer.Write(checked(pairCount+pairs.Count));
        writer.Write(index,4,pairCount*8);
        foreach(long pair in pairs)writer.Write(pair);
        writer.Write(checked(sortedCount+names.Count));
        int copied=0;
        foreach(var item in added)
        {
            // 同名时优先保留原包偏移，仅在两段原有数据之间插入新增编号。
            int low=copied,high=sortedCount;
            while(low<high)
            {
                int mid=low+(high-low)/2;
                if(string.CompareOrdinal(pool.Resolve(SortedOffset(mid)),item.Text)<=0)low=mid+1;
                else high=mid;
            }
            writer.Write(index,sortedStart+copied*4,(low-copied)*4);
            writer.Write(item.Id);
            copied=low;
        }
        writer.Write(index,sortedStart+copied*4,(sortedCount-copied)*4);
        byte[] extended=buffer.ToArray();
        IndexDigest=Convert.ToHexString(SHA256.HashData(extended));
        return extended;
    }
}

public static partial class ModArchiveAdapter
{
    // 地址是相对各自名称池的偏移。旧位置的字节必须保持一致，包括未被作品直接引用的名字。
    private sealed record PoolPrefix(int Length,string Digest)
    {
        internal static PoolPrefix Read(ReadOnlySpan<byte> data) =>
            new(data.Length,Convert.ToHexString(SHA256.HashData(data)));
        internal void Require(ReadOnlySpan<byte> data,string name)
        {
            if(data.Length<Length || Read(data[..Length])!=this)
                throw new InvalidDataException($"合并改变了原版{name}名称池的既有内容，已保留原组合。");
        }
    }

    private sealed record UiBinding(int Windows,int Bound,int Unresolved);
    // XUI 用 XML 实体保存文字引用。只读 STR 属性中的完整引用，其他字节按原样保留。
    private static readonly Regex UiAttribute=new(
        @"(?<head>\s(?<name>[\w:.-]+)\s*=\s*""STR:)(?<value>[^""]*)""",
        RegexOptions.CultureInvariant|RegexOptions.NonBacktracking);
    private static readonly Regex UiReference=new(
        @"&lt;(?<slot>[0-9]+)::(?<key>[^<>&""\r\n]+)&gt;",
        RegexOptions.CultureInvariant|RegexOptions.NonBacktracking);
    private static readonly HashSet<string> NonLabels=new(StringComparer.OrdinalIgnoreCase)
        {"ImagePack","UserImagePackName","url","urlLinkPath","webLink","ID","path","fileName","script"};

    private static UiBinding BindUiLabels(NewNkpiArchive archive,Dictionary<string,NewNkpiFileEntry> tables,
        List<NewNkpiFileEntry> windows,List<NewNkpiBuildFile> files,Dictionary<string,string> expected)
    {
        byte[] Table(string path,int type)
        {
            if(!tables.TryGetValue(path,out var entry)||entry.DataType!=type)
                throw new InvalidDataException("缺少本版界面文字文件或类型不匹配。"+path);
            var file=files[entry.OriginalIndex];
            var raw=file.IsUpdated?file.RawData:archive.GetFileRawData(entry);
            expected[path]=Digest(raw);
            return raw;
        }

        // 编号由当前组合的目录决定。只按实际遇到的表取值，未登记的动态编号留给客户端。
        var directory=Table("list/n_string.lst",1);
        var slots=new Dictionary<int,string>();
        if(directory.Length%10!=0)throw new InvalidDataException("文字目录的条目长度不正确。");
        for(int i=0;i<directory.Length;i+=10)
        {
            int id=BinaryPrimitives.ReadInt32LittleEndian(directory.AsSpan(i+1));
            int value=BinaryPrimitives.ReadInt32LittleEndian(directory.AsSpan(i+6));
            if(directory[i]!=0||directory[i+5]!=6||
                !slots.TryAdd(id,NewNkpiArchive.NormalizePath(archive.StringPool.Resolve(value))))
                throw new InvalidDataException($"文字目录第 {id} 项格式不正确或编号重复。");
        }
        if(slots.GetValueOrDefault(20)!="string/ui.chn.str" ||
           slots.GetValueOrDefault(25)!="string/clientonly.chn.str")
            throw new InvalidDataException("本版界面或客户端文字表指向错误。");

        // 动态菜单由客户端按编号取词，不一定能在 XUI 属性中找到文字键。
        // 纳入整个登记目录。按组合后的内容记录摘要，不向无文字属性的控件猜填名称。
        foreach(string path in slots.Values.Distinct(StringComparer.OrdinalIgnoreCase))
            if(tables.TryGetValue(path,out var table) && table.DataType==3 && !expected.ContainsKey(path))
                Table(path,3);

        var labels=new Dictionary<int,Dictionary<string,string>>();
        Dictionary<string,string> ResolveTable(int id)
        {
            if(!labels.TryGetValue(id,out var values))
                labels[id]=values=ReadLabels(Table(slots[id],3));
            return values;
        }
        void RequireLabels(int id,params string[] keys)
        {
            var text=ResolveTable(id);
            foreach(string key in keys)
                if(!text.TryGetValue(key,out var label)||string.IsNullOrWhiteSpace(label))
                    throw new InvalidDataException("缺少本版中文界面文字。"+key);
        }
        RequireLabels(20,"inventory_main_tab01","inventory_item_tab01","inventory_main_bottom01","minimap_npc");
        RequireLabels(25,"MainMenu_0","MainMenu_1","MainMenu_2","MainMenu_3","MainMenu_26","MainMenu_31");

        int total=0,changed=0,missing=0;
        string BindReference(Match match)
        {
            if(!int.TryParse(match.Groups["slot"].Value,out int slot)||!slots.TryGetValue(slot,out var path)
               ||!tables.ContainsKey(path))return match.Value;
            string key=match.Groups["key"].Value;
            if(!ResolveTable(slot).TryGetValue(key,out var label) || string.IsNullOrWhiteSpace(label)
               || label.Any(c=>!System.Xml.XmlConvert.IsXmlChar(c)))
            {
                missing++;
                return match.Value;
            }
            total++;
            // 只做一次 XML 转义，保留 %s、%d 和表内的反斜杠转义，绝不递归解释文案。
            return System.Security.SecurityElement.Escape(label)!;
        }
        string BindAttribute(Match match)
        {
            var value=match.Groups["value"].Value;
            if(!value.Contains("&lt;",StringComparison.Ordinal)||NonLabels.Contains(match.Groups["name"].Value))
                return match.Value;
            string bound=UiReference.Replace(value,BindReference);
            return bound==value?match.Value:match.Groups["head"].Value+bound+"\"";
        }

        // 全部目录使用同一解析流程。保留作者显式覆盖的界面、动态控制码及没有对应翻译的键。
        var marker=Wide.GetBytes("&lt;");
        foreach(var entry in windows)
        {
            var file=files[entry.OriginalIndex];
            if(file.IsUpdated)continue;
            var raw=archive.GetFileRawData(entry);
            if(raw.AsSpan().IndexOf(marker)<0)continue;
            string xml=Wide.GetString(raw);
            string bound=UiAttribute.Replace(xml,BindAttribute);
            if(bound==xml)continue;
            file.RawData=Wide.GetBytes(bound);
            file.IsUpdated=true;
            expected.Add(file.FullPath,Digest(file.RawData));
            changed++;
        }
        return new(changed,total,missing);
    }

    private static Dictionary<string,string> ReadLabels(byte[] raw)
    {
        var values=new Dictionary<string,string>(StringComparer.Ordinal);
        using var text=new StringReader(Wide.GetString(raw).TrimStart('\uFEFF').TrimEnd('\0'));
        while(text.ReadLine() is { } line)
        {
            int split=line.IndexOf('>');
            if(split<=0||line.StartsWith("//",StringComparison.Ordinal))continue;
            string key=line[..split],value=line[(split+1)..];
            if(!values.TryAdd(key,value)&&values[key]!=value)values[key]="";
        }
        return values;
    }
}
