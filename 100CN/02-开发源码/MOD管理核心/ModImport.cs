using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

internal sealed record ModFile(string Path, string Kind, long Size, string Hash,
    [property: System.Text.Json.Serialization.JsonIgnore(Condition=System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    string? ItemSpriteFolder=null);
internal sealed record ModPack(string Id, string Name, string Author, string Version, string Description,
    ModFile[] Files, bool Enabled, bool? RequestedEnabled=null, bool RemoveOnPlay=false, int Priority=100,
    [property: System.Text.Json.Serialization.JsonIgnore(Condition=System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    string? RepairKey=null,
    [property: System.Text.Json.Serialization.JsonIgnore(Condition=System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    string? FolderName=null);

// 仅在外层为本次导入分配的空目录中创建资源文件。失败时由调用方回收整个暂存目录。
internal static class ModImport
{
    private const int MaxEntries = 12000;
    // 典藏装扮与多职业图包合为一个 ZIP。保留每个图包和文本的原有上限。
    private const long MaxTotal = 4L * 1024 * 1024 * 1024;
    private const int MaxText = 64 * 1024 * 1024;
    private const int MaxManifest = 256 * 1024;
    private static readonly HashSet<string> Roots = new(StringComparer.OrdinalIgnoreCase)
        { "npk", "pvf", "merge", "sprite", "frames", "audio", "dstr", "video" };
    private static readonly StringComparer Names = StringComparer.OrdinalIgnoreCase;
    private static readonly UTF8Encoding Utf8 = new(false, true);
    private static readonly UnicodeEncoding Utf16LE = new(false, true, true);
    private static readonly UnicodeEncoding Utf16BE = new(true, true, true);
    private static readonly Encoding? Gbk = CodePagesEncodingProvider.Instance.GetEncoding(
        936, EncoderFallback.ExceptionFallback, DecoderFallback.ExceptionFallback);
    private static readonly HashSet<string> Plain = new(Names)
        { ".str", ".lua", ".xui", ".cos", ".txt", ".xml", ".json", ".atlas", ".csv" };
    private static readonly HashSet<string> Blocked = new(Names)
    {
        ".exe", ".dll", ".com", ".scr", ".sys", ".msi", ".msp", ".bat", ".cmd", ".ps1", ".psm1",
        ".psd1", ".vbs", ".vbe", ".js", ".jse", ".wsf", ".wsh", ".hta", ".lnk", ".url", ".pif",
        ".cpl", ".ocx", ".reg", ".inf", ".chm", ".jar", ".py", ".sh", ".html", ".htm", ".zip",
        ".rar", ".7z", ".npk", ".img", ".bin", ".pvf", ".png", ".bmp", ".ogg", ".wav", ".mp3"
    };
    private sealed record SourceItem(string Relative, long Length, Func<Stream> Open);

    // 内置来源只由宿主提供。用户的 pack.json 不能设置 RepairKey。
    internal static ModPack StageRepair(string key, string target, string id, Dictionary<string,byte[]> files)
    {
        var items=files.Select(x=>new SourceItem(x.Key,x.Value.LongLength,()=>new MemoryStream(x.Value,false)));
        var pack=Import(items,target,id,"内置修复 "+key);
        return pack with { Enabled=true, Priority=int.MinValue, RepairKey=key, Author="100CN 典藏端" };
    }

    internal static ModPack Stage(string source, string target, string id)
    {
        source = Path.TrimEndingDirectorySeparator(Path.GetFullPath(source));
        target = Path.TrimEndingDirectorySeparator(Path.GetFullPath(target));
        bool folder = Directory.Exists(source);
        if (!folder && !File.Exists(source)) throw new FileNotFoundException("未找到选择的 MOD 文件。", source);
        if (folder && (Names.Equals(source, target) ||
            target.StartsWith(Path.TrimEndingDirectorySeparator(source) + Path.DirectorySeparatorChar,
                StringComparison.OrdinalIgnoreCase) || Path.GetPathRoot(source) == source))
            throw new InvalidDataException("请单独选择作者作品目录，不要包含启动器的管理目录。");
        CheckParents(source);
        CheckParents(target);
        Directory.CreateDirectory(target);
        if (Directory.EnumerateFileSystemEntries(target).Any())
            throw new InvalidDataException("导入暂存目录不为空，请重新导入。");

        string name = folder ? Path.GetFileName(source) : Path.GetFileNameWithoutExtension(source);
        if (folder)
        {
            string prefix = Roots.Contains(name) ? name.ToLowerInvariant() + "/" : "";
            return Import(DirectoryItems(source, prefix), target, id, name);
        }
        using var input=File.OpenRead(source);
        if(input.Length is <4 or >MaxTotal)throw new InvalidDataException("作品为空、不完整或超过 4 GiB。");
        Span<byte> magic=stackalloc byte[4];
        input.ReadExactly(magic);
        input.Position=0;
        if(magic.SequenceEqual("PK\x03\x04"u8))
        {
            using var archive=new ZipArchive(input,ZipArchiveMode.Read);
            return Import(ZipItems(archive),target,id,name);
        }
        if(magic.SequenceEqual("Neop"u8))
            return Import([LocalItem(source,name+".npk")],target,id,name);
        if(Names.Equals(Path.GetExtension(source),".pvf"))
            throw new InvalidDataException("已识别为独立 PVF 文件。整套游戏资料无法作为作品覆盖，请添加带 pvf/ 或 merge/ 的作品目录或压缩包。");
        throw new InvalidDataException("未读到有效的 NPK 索引或作品压缩包。");
    }

    internal static void CheckParents(string path)
    {
        for (string? node = path; node != null; node = Path.GetDirectoryName(node))
        {
            if (!File.Exists(node) && !Directory.Exists(node)) continue;
            if ((File.GetAttributes(node) & FileAttributes.ReparsePoint) != 0)
                throw new InvalidDataException($"导入路径不能经过链接或目录联接「{node}」。");
        }
    }

    private static SourceItem LocalItem(string full, string relative) =>
        new(relative, new FileInfo(full).Length, () =>
        {
            CheckParents(full);
            return File.OpenRead(full);
        });

    private static IEnumerable<SourceItem> DirectoryItems(string root, string prefix)
    {
        int count = 0;
        var dirs = new Stack<string>();
        dirs.Push(root);
        while (dirs.TryPop(out string? directory))
        {
            CheckParents(directory);
            foreach (string file in Directory.EnumerateFileSystemEntries(directory))
            {
                if (++count > MaxEntries) throw new InvalidDataException($"作品条目数超过 {MaxEntries}。");
                string relative = prefix + Path.GetRelativePath(root, file).Replace('\\', '/');
                VerifyRelative(relative);
                var flags = File.GetAttributes(file);
                if ((flags & FileAttributes.ReparsePoint) != 0)
                    throw new InvalidDataException($"作品包含链接「{relative}」，请用普通文件。");
                if ((flags & FileAttributes.Directory) != 0) dirs.Push(file);
                else yield return LocalItem(file, relative);
            }
        }
    }

    private static IEnumerable<SourceItem> ZipItems(ZipArchive archive)
    {
        if (archive.Entries.Count > MaxEntries) throw new InvalidDataException($"ZIP 条目数超过 {MaxEntries}。");
        var all = new HashSet<string>(Names);
        var directories = new HashSet<string>(Names);
        var files = new HashSet<string>(Names);
        foreach (var entry in archive.Entries)
        {
            int flags = entry.ExternalAttributes, unixType = (flags >> 16) & 0xf000;
            if ((flags & (int)FileAttributes.ReparsePoint) != 0 || unixType is not (0 or 0x4000 or 0x8000))
                throw new InvalidDataException("ZIP 中不允许有符号链接或特殊文件。");
            string relative = entry.FullName.Replace('\\', '/').Normalize(NormalizationForm.FormC);
            bool dir = relative.EndsWith('/') || unixType == 0x4000 || (flags & (int)FileAttributes.Directory) != 0;
            if (relative.EndsWith('/')) relative = relative[..^1];
            VerifyRelative(relative);
            if (!all.Add(relative)) throw new InvalidDataException($"ZIP 内路径重复「{relative}」。");
            int slash = relative.IndexOf('/');
            while (slash >= 0)
            {
                string parent = relative[..slash];
                if (files.Contains(parent)) throw new InvalidDataException($"ZIP 的文件和目录重名「{parent}」。");
                directories.Add(parent);
                slash = relative.IndexOf('/', slash + 1);
            }
            if (dir)
            {
                if (entry.Length != 0) throw new InvalidDataException($"ZIP 目录项夹带文件数据「{relative}」。");
                directories.Add(relative);
                continue;
            }
            if (directories.Contains(relative)) throw new InvalidDataException($"ZIP 的文件和目录重名「{relative}」。");
            files.Add(relative);
            yield return new SourceItem(relative, entry.Length, entry.Open);
        }
    }

    private static void VerifyRelative(string path)
    {
        if (string.IsNullOrWhiteSpace(path) || path.Length > 480 || path.Contains('\\') ||
            path.Split('/').Length > 32 || path.Any(c => char.IsControl(c) || c is '<' or '>' or ':' or '"' or '|' or '?' or '*' or '\uFFFD'))
            throw new InvalidDataException("作品包含非法或过长的文件路径。");
        foreach (string part in path.Split('/'))
        {
            if (part.Length is 0 or > 255 || part is "." or ".." || part.EndsWith('.') || part.EndsWith(' '))
                throw new InvalidDataException($"作品路径无效「{path}」。");
            string stem = part.Split('.')[0].TrimEnd().ToUpperInvariant();
            if (stem is "CON" or "NUL" or "PRN" or "AUX" or "CONIN$" or "CONOUT$" ||
                (stem.Length == 4 && (stem.StartsWith("COM") || stem.StartsWith("LPT")) &&
                 "0123456789¹²³".Contains(stem[3])))
                throw new InvalidDataException($"作品路径包含系统保留名称「{part}」。");
        }
    }

    private static bool IsSpritePath(string path)
    {
        // 与实际打包共用文件名、编码、前缀和 NPK 路径长度规则，不读取图像内容。
        string key = ModSpriteMerge.TargetPath(path);
        if (key.Contains(".img/", StringComparison.Ordinal)) return false;
        return !path.Contains(".img/", StringComparison.Ordinal) ||
            path.EndsWith("/frames.json", StringComparison.Ordinal) ||
            int.TryParse(Path.GetFileNameWithoutExtension(path), out _);
    }

    private static void ValidateFrameGroups(IEnumerable<ModFile> files)
    {
        var groups = files.Where(f => f.Kind == "sprite" && f.Path.Contains(".img/", StringComparison.Ordinal))
            .GroupBy(f => f.Path[..f.Path.LastIndexOf('/')], Names);
        foreach (var group in groups)
        {
            int expected = 0;
            foreach (int index in group.Where(f => f.Path.EndsWith(".png", StringComparison.Ordinal))
                .Select(f => int.Parse(Path.GetFileNameWithoutExtension(f.Path))).OrderBy(i => i))
            {
                if (index != expected)
                    throw new InvalidDataException($"「{group.Key}」的帧号应从 0 连续排列，缺少或重复了第 {Math.Min(index,expected)} 帧。");
                expected++;
            }
            if (expected == 0) throw new InvalidDataException($"「{group.Key}」缺少从 0.png 开始的图片帧。");
        }
    }

    internal static void ValidatePath(string path, string kind)
    {
        VerifyRelative(path);
        string extension = Path.GetExtension(path).ToLowerInvariant();
        bool valid = kind switch
        {
            "image" or "sound" => path.StartsWith($"npk/{kind}/", StringComparison.Ordinal) && extension == ".npk",
            "pvf" => path.StartsWith("pvf/", StringComparison.Ordinal) && extension.Length > 1 && !Blocked.Contains(extension),
            "merge" => path=="merge/etc/(r)cerashop.etc" ||
                       path.StartsWith("merge/", StringComparison.Ordinal) && extension is ".lst" or ".str",
            "sprite" => IsSpritePath(path),
            "audio" => path.StartsWith("audio/", StringComparison.Ordinal) && extension == ".xml",
            "video" => path.StartsWith("video/", StringComparison.Ordinal) && extension == ".avi",
            "dstr" when path.StartsWith("dstr/", StringComparison.Ordinal) && extension == ".txt" =>
                throw new InvalidDataException($"暂不支持提示文字「{path}」。为避免漏装，整件作品未导入。请选用不含 dstr/ 的版本。"),
            _ => false
        };
        if (!valid) throw new InvalidDataException($"资源「{path}」格式或目录不正确。请检查 npk/image、npk/sound、sprite、frames、pvf、merge、audio、video 目录。");
    }

    private static ModPack Import(IEnumerable<SourceItem> source, string target, string id, string name)
    {
        var items = new List<SourceItem>();
        long total = 0;
        foreach (var item in source)
        {
            if (item.Length < 0 || item.Length > MaxTotal - total)
                throw new InvalidDataException("作品展开后超过 4 GiB，请核对包内资源。");
            total += item.Length;
            items.Add(item);
        }
        if (items.Count == 0) throw new InvalidDataException("所选作品没有文件。");
        // 支持 ZIP 中的一层作品目录及额外的一层打包目录，绝不将多个作品合并成一个。
        for (int depth = 0; depth < 2; depth++)
        {
            string first = items[0].Relative.Split('/')[0];
            if (Roots.Contains(first) ||
                !items.All(x => x.Relative.StartsWith(first + "/", StringComparison.OrdinalIgnoreCase))) break;
            name = first;
            items = items.Select(x => x with { Relative = x.Relative[(first.Length + 1)..] }).ToList();
        }

        string author = "未署名", version = "未标注", description = "";
        int priority = 100;
        var resources = new List<ModFile>();
        var seen = new HashSet<string>(Names);
        foreach (var item in items)
        {
            string part = item.Relative.Normalize(NormalizationForm.FormC);
            VerifyRelative(part);
            if (!seen.Add(part)) throw new InvalidDataException($"作品内路径重复「{part}」。");
            if (Names.Equals(part,"README.md") || Names.Equals(part,"README.txt")) continue;
            if (Names.Equals(part, "pack.json"))
            {
                if (item.Length > MaxManifest) throw new InvalidDataException("pack.json 超过 256 KB。");
                using var buffer = new MemoryStream();
                CopyBounded(item, buffer);
                try
                {
                    using var doc = JsonDocument.Parse(DecodeText(buffer.ToArray(), part));
                    var root = doc.RootElement;
                    if (root.ValueKind != JsonValueKind.Object) throw new InvalidDataException("pack.json 顶层应为对象。");
                    string Meta(string key, string fallback, int limit)
                    {
                        if (!root.TryGetProperty(key, out var field) || field.ValueKind != JsonValueKind.String) return fallback;
                        string s = field.GetString()!.Trim();
                        if (s.Length > limit || s.Contains('\0')) throw new InvalidDataException($"pack.json 中 {key} 不合法或过长。");
                        return s.Length == 0 ? fallback : s;
                    }
                    name = Meta("name", name, 128);
                    author = Meta("author", author, 128);
                    version = Meta("version", version, 64);
                    description = Meta("description", description, 4096);
                    if (root.TryGetProperty("priority", out var value) &&
                        (value.ValueKind != JsonValueKind.Number || !value.TryGetInt32(out priority)))
                        throw new InvalidDataException("pack.json 中的 priority 应为 32 位整数，省略时默认为 100。");
                }
                catch (JsonException ex) { throw new InvalidDataException("pack.json 格式错误，请检查作品清单。", ex); }
                continue;
            }
            // 目录和 ZIP 中也允许作者把散装 NPK 与 pvf/ 并排放置。
            if(part.EndsWith(".npk",StringComparison.OrdinalIgnoreCase)&&!part.StartsWith("npk/",StringComparison.OrdinalIgnoreCase))
            {
                using var pack=item.Open();
                var group=NpkIndex.Read(pack,item.Length).Kind;
                part=$"npk/{group}/"+Path.GetFileName(part);
                if(!seen.Add(part))throw new InvalidDataException($"重复的资源「{part}」。");
            }
            string lower = part.ToLowerInvariant();
            if (lower.EndsWith(".pvf", StringComparison.Ordinal))
                throw new InvalidDataException("作品内不能包含整包 Script.pvf，请改用 pvf/ 或 merge/ 文本。");
            string kind = lower switch
            {
                _ when lower.StartsWith("npk/image/", StringComparison.Ordinal) => "image",
                _ when lower.StartsWith("npk/sound/", StringComparison.Ordinal) => "sound",
                _ when lower.StartsWith("pvf/", StringComparison.Ordinal) => "pvf",
                _ when lower.StartsWith("merge/", StringComparison.Ordinal) => "merge",
                _ when lower.StartsWith("sprite/", StringComparison.Ordinal) || lower.StartsWith("frames/", StringComparison.Ordinal) => "sprite",
                _ when lower.StartsWith("audio/", StringComparison.Ordinal) => "audio",
                _ when lower.StartsWith("video/", StringComparison.Ordinal) => "video",
                _ when lower.StartsWith("dstr/", StringComparison.Ordinal) => "dstr",
                _ => throw new InvalidDataException($"无法识别「{part}」。请整理到 npk/image、npk/sound、sprite、frames、pvf、merge、audio 或 video 目录。")
            };
            bool npk = kind is "image" or "sound";
            string relative = npk ? $"npk/{kind}/" + part[10..] : lower;
            ValidatePath(relative, kind);
            bool frameInfo = kind == "sprite" && relative.EndsWith("/frames.json", StringComparison.Ordinal);
            bool textResource = kind is "pvf" or "merge" or "audio" || frameInfo;
            int limit = kind == "audio" ? 16 * 1024 * 1024 : frameInfo ? 1024 * 1024 : textResource ? MaxText : int.MaxValue;
            if (item.Length <= 0 || item.Length > limit)
                throw new InvalidDataException($"资源「{part}」为空或超过单文件上限 {limit / 1024 / 1024} MB。");
            string dest = Path.GetFullPath(Path.Combine(target, relative));
            if (!dest.StartsWith(target + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("作品路径超出导入目录。");
            CheckParents(dest);
            Directory.CreateDirectory(Path.GetDirectoryName(dest)!);
            CheckParents(dest);
            using (var output = new FileStream(dest, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                CopyBounded(item, output);
            if (npk)
            {
                string actual = NpkIndex.Read(dest).Kind;
                if (actual != kind) throw new InvalidDataException($"「{part}」应放入 npk/{actual}/。");
            }
            else if (textResource)
            {
                string text = DecodeText(File.ReadAllBytes(dest), part);
                if (kind=="pvf" && !Plain.Contains(Path.GetExtension(relative)) && text.Split(['\r', '\n'], 2)[0].Trim() != "#PVF_File")
                    throw new InvalidDataException($"「{part}」首行应为 #PVF_File，请提供导出的文本脚本。");
            }
            using var input = File.OpenRead(dest);
            resources.Add(new ModFile(relative, kind, input.Length, Convert.ToHexString(SHA256.HashData(input))));
        }
        if (resources.Count == 0) throw new InvalidDataException("作品中没有可导入的资源。");
        ValidateFrameGroups(resources);
        // 是否启用由玩家决定，作者清单只能声明合并优先级。
        return new ModPack(id, name, author, version, description, resources.ToArray(), false, Priority: priority);
    }

    private static void CopyBounded(SourceItem item, Stream output)
    {
        using var input = item.Open();
        byte[] buffer = new byte[65536];
        long left = item.Length;
        while (left > 0)
        {
            int read = input.Read(buffer, 0, (int)Math.Min(left, buffer.Length));
            if (read == 0) throw new InvalidDataException($"资源「{item.Relative}」内容不完整。");
            output.Write(buffer, 0, read);
            left -= read;
        }
        if (input.ReadByte() != -1) throw new InvalidDataException($"资源「{item.Relative}」实际大小与声明不一致。");
    }

    private static string DecodeText(byte[] bytes, string name)
    {
        try
        {
            string value;
            if (bytes.AsSpan().StartsWith(Utf16LE.Preamble)) value = Utf16LE.GetString(bytes, 2, bytes.Length - 2);
            else if (bytes.AsSpan().StartsWith(Utf16BE.Preamble)) value = Utf16BE.GetString(bytes, 2, bytes.Length - 2);
            else if (bytes.Length >= 4 && bytes[1] == 0 && bytes[3] == 0) value = Utf16LE.GetString(bytes);
            else if (bytes.Length >= 4 && bytes[0] == 0 && bytes[2] == 0) value = Utf16BE.GetString(bytes);
            else
            {
                try { value = Utf8.GetString(bytes); }
                catch (DecoderFallbackException) when (Gbk != null) { value = Gbk.GetString(bytes); }
            }
            value = value.TrimStart('\uFEFF');
            if (string.IsNullOrWhiteSpace(value) || value.Any(c => char.IsControl(c) && c is not ('\n' or '\r' or '\t')))
                throw new InvalidDataException($"「{name}」为空或包含二进制内容。");
            return value;
        }
        catch (DecoderFallbackException ex)
        {
            throw new InvalidDataException($"「{name}」编码无效，请使用 UTF-8、GBK 或 UTF-16。", ex);
        }
    }
}
