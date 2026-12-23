using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;

internal sealed partial class ModManager
{
    private sealed record ItemPatch(string Owner, string SourcePath, ModFile File);
    private sealed record ItemValue(string Text, string Owner);
    private sealed record ItemListPatch(bool Replace, Dictionary<int, ItemValue> Entries);

    // 表号仅对应构建期核实的 BasePvf 的 list/n_string.lst。
    private static readonly string[] BaseItemTables =
    [
        "character", "common", "dungeon", "equipment", "etc", "itemshop", "map", "monster", "npc",
        "passiveobject", "pet", "quest", "skill", "stackable", "town", "worldmap", "creature", "aicharacter",
        "epicquest", "region", "ui", "mission", "randomoption", "event", "chatemoticon", "clientonly",
        "storybookquest", "gameservermsg", "live_quest", "cinematic", "skin", "aradadventure", "cos"
    ];
    private static readonly Regex ItemListLine = new(@"^(\d+)\s+\x60([^\x60\r\n]+)\x60\s*(?://.*)?$", RegexOptions.CultureInvariant);
    private static readonly Regex ItemNameLine = new(@"^(?:\{\s*(?:8|9|10)\s*=\s*)?\x60([^\x60\r\n]+)\x60\s*\}?\s*(?://.*)?$", RegexOptions.CultureInvariant);

    private List<CatalogItem> OverlayItems(List<CatalogItem> rows, string digest, CancellationToken stop)
    {
        YieldToLaunch(stop);
        RequireIdle();
        ModImport.CheckParents(catalog);
        using var hold = File.OpenRead(catalog);
        var data = Load();
        if (digest == BasePvf || digest != data.AppliedPvfHash || !ActiveScripts(data.Packs).Any())
            throw new InvalidDataException("客户端 PVF 与已应用的游戏资料不匹配，无法从原版还原物品目录。");

        ValidateRules(data);
        // 按 PrepareScript 的清单顺序处理。文字表由合并器按键依次覆盖。
        var edits = new Dictionary<string, List<ItemPatch>>(Names);
        foreach (var pack in ActiveScripts(data.Packs))
        foreach (var file in pack.Files.Where(IsScript))
        {
            string target = file.Path[(file.Kind.Length + 1)..].ToLowerInvariant();
            var patch = new ItemPatch(pack.RepairKey==null?pack.Name:"", Source(pack, file), file);
            if (!edits.TryGetValue(target, out var parts)) edits[target] = parts = [];
            parts.Add(patch);
        }

        var verified = new HashSet<string>(Names);
        IEnumerable<(string Line, string Owner)> Lines(IEnumerable<ItemPatch> parts)
        {
            foreach (var part in parts)
            {
                YieldToLaunch(stop);
                using var reader = new StringReader(ReadItemPatch(part));
                verified.Add(part.SourcePath);
                while (reader.ReadLine() is string line)
                {
                    line = line.TrimStart();
                    if (line.Length == 0 || line.StartsWith("//") || Names.Equals(line.TrimEnd(), "#PVF_File")) continue;
                    yield return (line, part.Owner);
                }
            }
        }

        ItemListPatch ListChanges(string category)
        {
            var values = new Dictionary<int, ItemValue>();
            if (!edits.TryGetValue($"list/{category}.lst", out var parts)) return new(false, values);
            if (parts.Count > 1 && parts.Any(p => p.File.Kind != "merge"))
                throw new InvalidDataException($"多个作品整表修改了 {category}.lst，无法确认最终的物品编号。");
            bool replace = parts[0].File.Kind == "pvf";
            foreach (var (line, owner) in Lines(parts))
            {
                var pair = ItemListLine.Match(line);
                if (!pair.Success || !int.TryParse(pair.Groups[1].Value, out int id))
                    throw new InvalidDataException($"「{owner}」的 {category}.lst 中有无法辨认的编号或路径。");
                string path = pair.Groups[2].Value.Replace('\\', '/').ToLowerInvariant();
                if (path.Contains(':') || path.Split('/').Any(s => s is "" or "." or ".."))
                    throw new InvalidDataException($"「{owner}」的 {category}.lst 路径异常。");
                // 与合并器 OverlayList 相同，依次覆盖同一编号。整表内不接受重复编号。
                if (replace && values.ContainsKey(id))
                    throw new InvalidDataException($"{category}.lst 中编号 {id} 对应多个条目。");
                values[id] = new(path, owner);
            }
            if (!replace && values.Count == 0) throw new InvalidDataException($"{category}.lst 缺少合并条目。");
            return new(replace, values);
        }

        var oldTables = BaseItemTables.Select((stem, id) => (path: $"string/{stem}.chn.str", id))
            .ToDictionary(pair => pair.path, pair => pair.id, Names);
        var tables = ListChanges("n_string");
        if (!tables.Replace)
            foreach (var (path, id) in oldTables) tables.Entries.TryAdd(id, new(path, ""));
        var baseNames = new Dictionary<string, string>(StringComparer.Ordinal);
        var byPath = new Dictionary<string, CatalogItem>(Names);
        foreach (var row in rows)
        {
            byPath.TryAdd(row.path, row);
            if (row.key.Length != 0) baseNames.TryAdd(row.key, row.name);
        }

        var strings = new Dictionary<string, Dictionary<string, ItemValue>>(Names);
        ItemValue Translate(string key)
        {
            int sep = key.IndexOf("::", StringComparison.Ordinal);
            if (sep < 1 || !int.TryParse(key.AsSpan(0, sep), out int id) || !tables.Entries.TryGetValue(id, out var table))
                throw new InvalidDataException($"无法确定文字引用 {key} 使用的中文表。");
            string token = key[(sep + 2)..], path = table.Text;
            if (!edits.ContainsKey(path) && !oldTables.ContainsKey(path)) path = "string/" + path;
            if (edits.TryGetValue(path, out var parts))
            {
                if (!strings.TryGetValue(path, out var contents))
                {
                    contents = new(StringComparer.Ordinal);
                    strings.Add(path, contents);
                    foreach (var (line, owner) in Lines(parts))
                    {
                        int split = line.IndexOf('>');
                        if (split <= 0) continue;
                        string k = line[..split].Trim(), v = line[(split + 1)..];
                        contents[k] = new(v, owner);
                    }
                }
                if (contents.TryGetValue(token, out var change) && !string.IsNullOrWhiteSpace(change.Text))
                    return change with { Text = change.Text.Trim() };
                if (contents.ContainsKey(token))
                    throw new InvalidDataException($"作品替换了 {path}，但缺少物品名称 {token}。");
            }
            if (oldTables.TryGetValue(path, out int oldId) && baseNames.TryGetValue($"{oldId}::{token}", out var name))
                return new(name, table.Owner);
            throw new InvalidDataException($"无法从已核实的原版和作品中还原物品名称 {key}。");
        }

        var scripts = new Dictionary<string, (ItemValue Caption,string Icon,int Frame)>(Names);
        CatalogItem Resolve(int id, string kind, string path, string owner)
        {
            YieldToLaunch(stop);
            string name, key, icon="";int frame=-1;
            if (edits.TryGetValue(path, out var parts))
            {
                if (parts.Any(p=>p.File.Kind != "pvf")) throw new InvalidDataException($"物品脚本 {path} 的来源异常。");
                if (!scripts.TryGetValue(path, out var resolved))
                {
                    // 新增脚本以高优先级整件覆盖，原版脚本可能合并多个字段，无法确认时拒绝猜测。
                    if (parts.Count > 1 && byPath.ContainsKey(path) && parts.Select(p=>p.File.Hash).Distinct().Count() > 1)
                        throw new InvalidDataException($"多个作品同时修改原版物品 {path}，请检查合并明细。");
                    var source = parts[^1];
                    string content = ReadItemPatch(source);
                    verified.Add(source.SourcePath);
                    var lines = content.Split(['\r','\n'],StringSplitOptions.RemoveEmptyEntries)
                        .Select(x=>x.TrimStart()).Where(x=>x.Length!=0&&!x.StartsWith("//"))
                        .Select(x=>(x,source.Owner));
                    var value = ReadItemCaption(lines,path,kind=="装备");
                    var image=Regex.Match(content,@"(?im)^\s*\[icon\]\s*\u0060([^\u0060\r\n]+)\u0060\s*(\d+)");
                    if(image.Success && int.TryParse(image.Groups[2].Value,out frame))icon=image.Groups[1].Value;
                    scripts[path] = resolved = (value,icon,frame);
                }
                var caption=resolved.Caption;
                name=caption.Text;
                icon=resolved.Icon;
                frame=resolved.Frame;
                key = name.StartsWith('<') && name.EndsWith('>') && name.Contains("::") ? name[1..^1] : "";
                owner = caption.Owner;
            }
            else if (byPath.TryGetValue(path, out var originalRow))
            {
                name = originalRow.name;
                key = originalRow.key;icon=originalRow.icon;frame=originalRow.frame;
            }
            else throw new InvalidDataException($"清单中 {kind} {id} 指向的脚本无法还原：{path}");
            if (key.Length != 0)
            {
                var translation = Translate(key);
                name = translation.Text;
                if (owner.Length == 0) owner = translation.Owner;
            }
            return new CatalogItem(id, name, kind, path, key, owner,icon,frame);
        }

        var result = new List<CatalogItem>(rows.Count);
        var originalLists = rows.Where(row=>row.id>=0).ToLookup(row => row.kind switch
        {
            "装备" => "equipment", "道具" => "stackable", "皮肤" => "skin",
            "宠物" when row.path.StartsWith("pet/", StringComparison.OrdinalIgnoreCase)
                || row.path.EndsWith(".pet", StringComparison.OrdinalIgnoreCase) => "pet",
            "宠物" => "creature", _ => throw new InvalidDataException("原版物品目录含未知分类。")
        });
        foreach (var (category, kind) in new[] { ("equipment","装备"), ("stackable","道具"), ("creature","宠物"), ("skin","皮肤"), ("pet","宠物") })
        {
            var changes = ListChanges(category);
            CatalogItem Redirect(int id, ItemValue link)
            {
                string raw = link.Text;
                string path = new[] { raw, "list/" + raw, category + "/" + raw }
                    .FirstOrDefault(p => edits.ContainsKey(p) || byPath.ContainsKey(p)) ?? raw;
                return Resolve(id, kind, path, link.Owner);
            }
            var replaced = new HashSet<int>();
            if (!changes.Replace)
            foreach (var row in originalLists[category])
            {
                if (changes.Entries.TryGetValue(row.id, out var link))
                {
                    if (!replaced.Add(row.id)) throw new InvalidDataException($"原版 {category}.lst 的 {row.id} 不唯一。");
                    result.Add(Redirect(row.id, link));
                }
                else result.Add(Resolve(row.id, kind, row.path, ""));
            }
            foreach (var (id, link) in changes.Entries)
                if (!replaced.Contains(id) && !IsJewelAttribute(id)) result.Add(Redirect(id, link));
        }

        // 未涉及名称的脚本也必须来自同一份导入副本。
        foreach (var part in edits.Values.SelectMany(parts => parts))
        {
            YieldToLaunch(stop);
            if (!verified.Contains(part.SourcePath) && Hash(part.SourcePath) != part.File.Hash)
                throw new InvalidDataException($"「{part.Owner}」的 {part.File.Path} 与应用时不一致。");
        }
        RequireIdle();
        return result;
    }

    private static string ReadItemPatch(ItemPatch part)
    {
        ModImport.CheckParents(part.SourcePath);
        using var file = File.OpenRead(part.SourcePath);
        if (file.Length != part.File.Size || file.Length > 64L * 1024 * 1024)
            throw new InvalidDataException($"「{part.Owner}」的 {part.File.Path} 大小异常。");
        byte[] data = new byte[(int)file.Length];
        file.ReadExactly(data);
        if (Convert.ToHexString(SHA256.HashData(data)) != part.File.Hash)
            throw new InvalidDataException($"「{part.Owner}」的 {part.File.Path} 在应用后被修改。");
        // 与 ArchiveAdapter.Decode 使用相同的编码优先级。
        var bytes = data.AsSpan();
        if (bytes.StartsWith(Encoding.UTF8.Preamble)) return new UTF8Encoding(false, true).GetString(bytes[3..]);
        if (bytes.StartsWith(Encoding.Unicode.Preamble)) return new UnicodeEncoding(false, false, true).GetString(bytes[2..]);
        if (bytes.StartsWith(Encoding.BigEndianUnicode.Preamble)) return new UnicodeEncoding(true, false, true).GetString(bytes[2..]);
        if (bytes.Length >= 4 && bytes[1] == 0 && bytes[3] == 0) return new UnicodeEncoding(false, false, true).GetString(bytes);
        if (bytes.Length >= 4 && bytes[0] == 0 && bytes[2] == 0) return new UnicodeEncoding(true, false, true).GetString(bytes);
        try { return new UTF8Encoding(false, true).GetString(bytes); }
        catch (DecoderFallbackException)
        {
            var gbk = CodePagesEncodingProvider.Instance.GetEncoding(936, EncoderFallback.ExceptionFallback, DecoderFallback.ExceptionFallback);
            return gbk?.GetString(data) ?? throw new InvalidDataException("无法识别作品的 GBK 文本。");
        }
    }

    private static ItemValue ReadItemCaption(IEnumerable<(string Line, string Owner)> lines, string path, bool equipment)
    {
        ItemValue? setName = null;
        string? label = null;
        foreach (var (line, owner) in lines)
        {
            string field = line;
            if (label == null)
            {
                if (line.StartsWith("[name]", StringComparison.Ordinal)) label = "[name]";
                else if (equipment && line.StartsWith("[set name]", StringComparison.Ordinal)) label = "[set name]";
                else continue;
                field = line[label.Length..].TrimStart();
                if (field.Length == 0 || field.StartsWith("//")) continue;
            }
            var match = ItemNameLine.Match(field);
            if (!match.Success || string.IsNullOrWhiteSpace(match.Groups[1].Value))
                throw new InvalidDataException($"「{owner}」的 {path} 无法辨认 {label}。");
            var value = new ItemValue(match.Groups[1].Value.Trim(), owner);
            if (label == "[name]") return value;
            setName ??= value;
            label = null;
        }
        return setName ?? throw new InvalidDataException($"缺少可辨认的物品名称：{path}");
    }
}
