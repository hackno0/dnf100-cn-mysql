using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using System.Xml;
using System.Xml.Linq;

// 只生成增量后的字节。正式文件的替换与回滚由部署事务统一处理。
internal static class ModAudioMerge
{
    private const int SourceLimit = 16 * 1024 * 1024;
    private const string Root = "AudioTagDatabase";
    private static readonly HashSet<string> Known = new(StringComparer.Ordinal)
    {
        "EFFECT", "MUSIC", "AMBIENT", "VOICE", "COMPOSITION", "GROUP", "RANDOM",
        "RANDOMGROUP", "UNINTERRUPTED_EFFECT"
    };
    private static readonly HashSet<string> Common = new(StringComparer.Ordinal)
    {
        "ID", "VOLUME_ADJUST", "VOLUME_ADJUST_RANGE", "LOOP_TIMES", "LOOP_DELAY",
        "LOOP_DELAY_RANGE", "FADE_TIME", "FADE_AUTO", "FADE_IN_TIME", "FADE_OUT_TIME",
        "FADE_IN", "FADE_OUT", "FADE_IN_START_VOL", "FADE_IN_END_VOL",
        "FADE_OUT_START_VOL", "FADE_OUT_END_VOL"
    };
    private sealed record BaseTable(HashSet<string> Names, int Count, int Insert, bool BreakBefore, string NewLine);
    private sealed record Addition(string Label, List<XElement> Units);

    private static XmlReader Reader(string text) => XmlReader.Create(new StringReader(text),
        new XmlReaderSettings
        {
            XmlResolver = null, DtdProcessing = DtdProcessing.Prohibit, IgnoreComments = true,
            IgnoreWhitespace = true, MaxCharactersInDocument = text.Length + 1L
        });

    private static BaseTable ReadBase(byte[] original)
    {
        // 一字节对应一个字符，XML 声明、注释、原有编码和行尾均不重新写出。
        int offset = original.AsSpan().StartsWith(Encoding.UTF8.Preamble) ? 3 : 0;
        string text = Encoding.Latin1.GetString(original, offset, original.Length-offset);
        int eol = text.IndexOfAny(['\r','\n']);
        string nl = eol < 0 ? "\r\n" : text[eol] == '\n' ? "\n" :
            text.AsSpan(eol).StartsWith("\r\n") ? "\r\n" : "\r";
        using var xml = Reader(text);
        if (xml.MoveToContent()!=XmlNodeType.Element || xml.Name!=Root || xml.NamespaceURI!="" || xml.IsEmptyElement)
            throw new InvalidDataException("原版 audio.xml 需要完整的 AudioTagDatabase 根元素。");
        int count = 0, close = -1;
        bool random = false;
        var names = new HashSet<string>(StringComparer.Ordinal);
        while (xml.Read())
        {
            if (xml.NodeType==XmlNodeType.EndElement && xml.Depth==0)
            {
                var line = (IXmlLineInfo)xml;
                int start = 0;
                for (int i=1; i<line.LineNumber; i++)
                {
                    int end = text.IndexOfAny(['\r','\n'],start);
                    if (end<0) throw new InvalidDataException("无法定位 audio.xml 的结束行。");
                    start = end + (text.AsSpan(end).StartsWith("\r\n") ? 2 : 1);
                }
                close = start + line.LinePosition - 3;
                if (close < start || !text.AsSpan(close).StartsWith("</"+Root, StringComparison.Ordinal))
                    throw new InvalidDataException("无法定位 audio.xml 的结束标签。");
                continue;
            }
            if (xml.NodeType!=XmlNodeType.Element) continue;
            if (xml.Depth==1)
            {
                count++;
                random = xml.Name=="RANDOMGROUP";
                if (random || !Known.Contains(xml.Name)) continue;
            }
            else if (xml.Depth!=2 || !random || xml.Name!="PLAYTAG") continue;
            if (xml.GetAttribute("ID") is { Length: >0 } id) names.Add(id);
        }
        if (close<0) throw new InvalidDataException("原版 audio.xml 缺少结束标签。");
        int before = close;
        while (before>0 && text[before-1] is ' ' or '\t') before--;
        bool breakBefore = before>0 && text[before-1] is not ('\r' or '\n');
        return new(names,count,offset+(breakBefore ? close : before),breakBefore,nl);
    }

    private static XElement[] ReadSource(string file)
    {
        using var stream = File.OpenRead(file);
        if (stream.Length is <=0 or >SourceLimit) throw new InvalidDataException("音效登记 XML 不能为空或超过 16 MB。");
        byte[] data = new byte[(int)stream.Length];
        stream.ReadExactly(data);
        var bytes = data.AsSpan();
        if (bytes.StartsWith(Encoding.UTF8.Preamble)) bytes=bytes[3..];
        foreach (byte b in bytes)
            if (b is not (9 or 10 or 13 or >=32 and <=126))
                throw new InvalidDataException("音效登记 XML 仅支持可见 ASCII、制表和换行。");
        string text = Encoding.ASCII.GetString(bytes);
        if (text.StartsWith("<?xml",StringComparison.Ordinal) && text.Length>5 && char.IsWhiteSpace(text[5]))
        {
            int end=text.IndexOf("?>",StringComparison.Ordinal);
            if (end<0) throw new InvalidDataException("音效 XML 声明不完整。");
            // 先让 XML 读取器处理声明，再剥离声明以兼容多条并列的增量片段。
            using var declaration=Reader(text[..(end+2)]+"<root/>");
            declaration.MoveToContent();
            text=new string(text[..(end+2)].Select(c=>c is '\r' or '\n' ? c : ' ').ToArray()) + text[(end+2)..];
        }
        using var xml=Reader("<__extend>"+text+"</__extend>");
        var wrapper=XElement.Load(xml);
        foreach (var node in wrapper.DescendantNodes())
        {
            if (node is not XElement element || element.Name.NamespaceName!="" ||
                element.Attributes().Any(a=>a.IsNamespaceDeclaration || a.Name.NamespaceName!="" ||
                    a.Value.Any(c=>c is <' ' or >'~')))
                throw new InvalidDataException("音效 XML 不允许文本节点、处理指令、命名空间或非 ASCII 属性。");
        }
        var units=wrapper.Elements().ToArray();
        if (!units.Any(e=>e.Name==Root)) return units;
        if (units.Length!=1) throw new InvalidDataException("AudioTagDatabase 不能与其他顶层音效并列。");
        return units[0].Elements().ToArray();
    }

    private static bool Allowed(string scope, string attr) => scope switch
    {
        "GROUP/ITEM" => attr is "TAG" or "DELAY" or "DELAY_RANGE",
        "RANDOM/ITEM" => attr is "TAG" or "PROB",
        "CHOICE/ITEM" => attr is "ID" or "PROB",
        "PLAYTAG/ITEM" => attr is "TAG" or "GROUP",
        "CHOICE" or "RANDOMGROUP" => false,
        "PLAYTAG" => attr=="ID",
        _ => Common.Contains(attr) || (scope is "VOICE" or "EFFECT" && attr is "FILE" or "SUBGROUP" or "DUPLICATE_LIMIT") ||
            (scope is "MUSIC" or "AMBIENT" && attr=="FILE")
    };

    private static XElement Filter(XElement source, string scope, Action<string> note)
    {
        var output=new XElement(source.Name);
        foreach (var attr in source.Attributes())
        {
            string key=attr.Name.LocalName, value=attr.Value;
            if (!Allowed(scope,key)) { note($"忽略 {scope} 不使用的属性 {key}。"); continue; }
            switch (key)
            {
                case "PROB":
                    if (!Regex.IsMatch(value,@"\A[0-9]{1,9}\z"))
                        throw new InvalidDataException("PROB 需要 0 至 999999999 之间的整数。");
                    break;
                case "DELAY_RANGE":
                    if (!Regex.IsMatch(value,@"\A[0-9]{1,9}(?:\.[0-9]{1,9})?\z"))
                        throw new InvalidDataException("DELAY_RANGE 需要非负数，整数和小数部分各最多 9 位。");
                    break;
                case "FILE":
                    if (value.IndexOfAny([':','?','*','<','>','"','|'])>=0 ||
                        value.Replace('\\','/').Split('/').Any(p=>p is "" or "." or ".." || p.EndsWith('.') || p.EndsWith(' ')))
                        throw new InvalidDataException($"音效 FILE 应使用有效的相对资源路径「{value}」。");
                    break;
                case "SUBGROUP":
                    if (value is not ("CHARACTER" or "MONSTER" or "NPC" or "CREATURE" or "HOOKUP" or "UI" or "SPECIAL"))
                        note($"客户端可能无法识别 SUBGROUP「{value}」。");
                    break;
                case "FADE_IN": case "FADE_OUT":
                    if (value is not ("LOG" or "LIN" or "EXP")) note($"客户端可能无法识别 {key}「{value}」。");
                    break;
                case "ID": case "TAG": case "GROUP": break;
                default:
                    if (!Regex.IsMatch(value,@"\A[+-]?[0-9]{1,9}(?:\.[0-9]{1,9})?\z"))
                        note($"{key} 不是常规数值，客户端可能使用默认值。");
                    break;
            }
            output.Add(new XAttribute(attr));
        }
        foreach (var child in source.Elements())
        {
            string? role=(scope,child.Name.LocalName) switch
            {
                ("RANDOMGROUP","GROUP") => "CHOICE",
                ("RANDOMGROUP","PLAYTAG") => "PLAYTAG",
                ("GROUP" or "RANDOM" or "CHOICE" or "PLAYTAG","ITEM") => scope+"/ITEM",
                _ => null
            };
            if (role==null) { note($"忽略 {scope} 不使用的子项 {child.Name}。"); continue; }
            output.Add(Filter(child,role,note));
        }
        if (scope=="RANDOM" && output.Elements().Sum(c=>(long?)c.Attribute("PROB")??0)>100)
            note("RANDOM 的 PROB 合计超过 100，靠后的选择可能永远不会播放。");
        return output;
    }

    internal static byte[] Build(byte[] original, IReadOnlyList<(string Owner,string Path,string File)> ordered, Action<string> log)
    {
        if (ordered.Count==0) return original;
        BaseTable baseline;
        try { baseline=ReadBase(original); }
        catch (XmlException e) { throw new InvalidDataException($"原版 audio.xml 第 {e.LineNumber} 行格式有误。", e); }
        var owners=new Dictionary<string,string>(StringComparer.Ordinal);
        var blocks=new List<Addition>();
        // 调用方已按优先级从高到低排好。同一作品内同名时保留第一条。
        foreach (var (owner,path,file) in ordered)
        {
            string label=owner+"/"+path;
            void Note(string message) => log($"音效「{label}」{message}");
            bool Claim(XElement element)
            {
                string? id=(string?)element.Attribute("ID");
                if (string.IsNullOrWhiteSpace(id)) { Note($"{element.Name} 没有 ID，已跳过。"); return false; }
                if (baseline.Names.Contains(id)) { Note($"「{id}」与原版同名，保留原版。"); return false; }
                if (owners.TryAdd(id,owner)) return true;
                Note(owners[id]==owner ? $"「{id}」重复，保留本作品第一条。" : $"「{id}」重复，采用优先的「{owners[id]}」。");
                return false;
            }
            var units=new List<XElement>();
            try
            {
                foreach (var element in ReadSource(file))
                {
                    string kind=element.Name.LocalName;
                    if (!Known.Contains(kind)) { Note($"客户端不识别 {kind}，已跳过。"); continue; }
                    var unit=Filter(element,kind,Note);
                    if (kind=="RANDOMGROUP")
                    {
                        foreach (var tag in unit.Elements("PLAYTAG").ToArray())
                            if (!Claim(tag)) tag.Remove();
                        if (!unit.Elements("PLAYTAG").Any()) { Note("没有可新增的 PLAYTAG，已跳过该组。"); continue; }
                    }
                    else if (!Claim(unit)) continue;
                    units.Add(unit);
                }
            }
            catch (XmlException e) { throw new InvalidDataException($"音效「{label}」第 {e.LineNumber} 行 XML 格式有误。",e); }
            catch (InvalidDataException e) { throw new InvalidDataException($"音效「{label}」{e.Message}",e); }
            if (units.Count>0) blocks.Add(new(label,units));
            Note($"新增 {units.Count} 项。");
        }
        if (blocks.Count==0) return original;
        blocks.Reverse();
        string nl=baseline.NewLine;
        var buf=new StringBuilder();
        if (baseline.BreakBefore) buf.Append(nl);
        foreach (var block in blocks)
        {
            string label=Uri.EscapeDataString(block.Label).Replace("-","%2D").Replace("%2F","/");
            buf.Append("\t<!-- extend: ").Append(label).Append(" -->").Append(nl);
            foreach (var unit in block.Units)
            {
                foreach (var tag in unit.Descendants().Attributes("TAG"))
                    if (!baseline.Names.Contains(tag.Value) && !owners.ContainsKey(tag.Value))
                        log($"音效「{block.Label}」引用了未登记的「{tag.Value}」。");
                WriteUnit(buf,unit,nl,1);
            }
        }
        byte[] add=Encoding.ASCII.GetBytes(buf.ToString());
        byte[] merged=new byte[checked(original.Length+add.Length)];
        original.AsSpan(0,baseline.Insert).CopyTo(merged);
        add.CopyTo(merged,baseline.Insert);
        original.AsSpan(baseline.Insert).CopyTo(merged.AsSpan(baseline.Insert+add.Length));
        // 在交给部署事务前限制损坏的结果，避免影响原版整张表的读取。
        try
        {
            var result=ReadBase(merged);
            if (result.Count!=baseline.Count+blocks.Sum(b=>b.Units.Count) ||
                !result.Names.SetEquals(baseline.Names.Concat(owners.Keys)))
                throw new InvalidDataException("合并后的音效数量或名称不符，已取消写入。");
            using var reader=Reader("<__extend>"+buf+"</__extend>");
            using var elements=XElement.Load(reader).Elements().GetEnumerator();
            foreach (var unit in blocks.SelectMany(b=>b.Units))
                if (!elements.MoveNext() || !XNode.DeepEquals(unit,elements.Current))
                    throw new InvalidDataException("合并后的音效内容有变化，已取消写入。");
            if (elements.MoveNext()) throw new InvalidDataException("合并后的音效条目多出内容，已取消写入。");
        }
        catch (XmlException ex) { throw new InvalidDataException("合并后的音效 XML 格式有误，已取消写入。",ex); }
        return merged;
    }

    private static void WriteUnit(StringBuilder buf,XElement unit,string nl,int depth)
    {
        buf.Append('\t',depth);
        if (!unit.HasElements) buf.Append(unit.ToString(SaveOptions.DisableFormatting));
        else
        {
            buf.Append('<').Append(unit.Name);
            foreach (var attr in unit.Attributes()) buf.Append(' ').Append(attr);
            buf.Append('>').Append(nl);
            foreach (var child in unit.Elements()) WriteUnit(buf,child,nl,depth+1);
            buf.Append('\t',depth).Append("</").Append(unit.Name).Append('>');
        }
        buf.Append(nl);
    }
}
