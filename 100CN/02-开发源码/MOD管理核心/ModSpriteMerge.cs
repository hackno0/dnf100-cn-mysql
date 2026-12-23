using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

// 只消费已导入的散图。文件选择、优先级、作品变更与运行目录的切换由 ModManager 负责。
internal static partial class ModSpriteMerge
{
    private const int RecordBytes = 264;
    private const int MaxEntries = 262144;
    private static readonly byte[] Mask = NameMask();
    private static readonly Regex ManagedIcon = new(@"\Asprite_item_m[0-9]{2,6}[a-z][a-z0-9]{0,21}\z",
        RegexOptions.CultureInvariant);
    private static ReadOnlySpan<byte> ImgSignature => "Neople Img File\0"u8;
    private static ReadOnlySpan<byte> NpkSignature => "NeoplePack_Bill\0"u8;
    private static int Int(ReadOnlySpan<byte> b, int pos) => BinaryPrimitives.ReadInt32LittleEndian(b[pos..]);
    private static void Put(Span<byte> b, int pos, int value) => BinaryPrimitives.WriteInt32LittleEndian(b[pos..], value);

    private sealed record Source(string Owner, string File, string Key, string? Part);
    private static Source Input(string owner, string path, string file)
    {
        string normalized = path.Replace('\\', '/').ToLowerInvariant();
        string[] parts = normalized.Split('/');
        if (parts.Length < 2 || parts[0] is not ("sprite" or "frames") ||
            normalized.Any(c => c < ' ' || c > '~' || c is ':' or '"' or '*' or '?' or '|' or '<' or '>') ||
            parts.Any(s => s.Length == 0 || s.EndsWith('.') || s.EndsWith(' ')))
            throw new InvalidDataException($"散图路径无效「{path}」，请使用 sprite/ 下的可见英文字符路径。");

        string? part = null;
        if (parts.Length >= 3 && parts[^2].EndsWith(".img", StringComparison.Ordinal))
        {
            part = parts[^1];
            if (part != "frames.json" && !Regex.IsMatch(part, @"\A(?:0|[1-9][0-9]*)\.png\z"))
                throw new InvalidDataException($"「{path}」所在的帧目录只支持 0.png、1.png 等连续帧和 frames.json。");
            normalized = "sprite/" + string.Join('/', parts[1..^1]);
        }
        else if (parts[0] == "frames" || (!normalized.EndsWith(".png", StringComparison.Ordinal)
                                          && !normalized.EndsWith(".img", StringComparison.Ordinal)))
            throw new InvalidDataException($"散图「{path}」应为 sprite/ 下的 IMG、PNG 或 *.img/ 帧目录。");
        else if (normalized.EndsWith(".png", StringComparison.Ordinal))
            normalized = normalized[..^4] + ".img";
        if (normalized.Length > 255 || normalized.EndsWith("/.img", StringComparison.Ordinal))
            throw new InvalidDataException($"散图在图包内的路径过长或缺少文件名「{path}」。");
        return new Source(owner, file, normalized, part);
    }

    internal static string TargetPath(string path) => Input("", path, "").Key;

    internal static void Build(string imagePacks, IReadOnlyList<(string Owner,string Path,string File)> ordered,
        string output, Action<string> log)
    {
        // GroupBy 保留组内输入次序。仅对目标路径排序，使输出来回切换时保持一致。
        var groups = ordered.Select(f => Input(f.Owner, f.Path, f.File))
            .GroupBy(x => x.Key).OrderBy(g => g.Key, StringComparer.Ordinal).ToArray();
        if (groups.Length is 0 or > MaxEntries)
            throw new InvalidDataException($"散图包的图集数应在 1 到 {MaxEntries} 之间。");
        var originals = new OriginalImages(imagePacks, groups.Select(g => g.Key).ToHashSet(), log);
        byte[] header = new byte[20 + RecordBytes * groups.Length];
        NpkSignature.CopyTo(header);
        Put(header, 16, groups.Length);
        using var stream = new FileStream(output, FileMode.CreateNew, FileAccess.Write, FileShare.None, 65536);
        stream.Position = header.Length + 32;
        for (int i = 0; i < groups.Length; ++i)
        {
            var group = groups[i];
            // 即使作者显示名相同，不同作品的帧目录仍要分开。
            var variants = group.GroupBy(s => s.Part == null ? s.File : Path.GetDirectoryName(s.File)!,
                StringComparer.OrdinalIgnoreCase).Select(g => g.ToArray()).ToArray();
            long start = stream.Position;
            WriteImage(stream, group.Key, variants, originals, log);
            if (stream.Position > int.MaxValue)
                throw new InvalidDataException($"合并至「{group.Key}」时图包超过 2 GB，请拆分内容。");
            int cursor = 20 + i * RecordBytes;
            Put(header, cursor, (int)start);
            Put(header, cursor + 4, (int)(stream.Position - start));
            var name = header.AsSpan(cursor + 8, 256);
            Mask.AsSpan().CopyTo(name);
            for (int k = 0; k < group.Key.Length; k++) name[k] ^= (byte)group.Key[k];
        }
        stream.Position = 0;
        stream.Write(header);
        stream.Write(DirectoryHash(header));
        log($"散图共打包 {groups.Length} 张图集。");
    }

    private static byte[] NameMask()
    {
        byte[] mask = new byte[256];
        ReadOnlySpan<byte> prefix = "puchikon@neople dungeon and fighter "u8;
        prefix.CopyTo(mask);
        // 本版原包和 NpkIndex 的末字节保留为零。
        for (int i = prefix.Length; i < 255; ++i) mask[i] = "DNF"u8[i % 3];
        return mask;
    }

    private static byte[] DirectoryHash(ReadOnlySpan<byte> header)
        => SHA256.HashData(header[..(header.Length / 17 * 17)]);

    private sealed class OriginalImages(string root, HashSet<string> wanted, Action<string> log)
    {
        private readonly record struct Slice(int Offset, int Size);
        private readonly Dictionary<string, Dictionary<string, Slice>> cache = new();

        // 只从目标目录对应的原版包及其上级包取图，例如 sprite/item/stackable → sprite_item_stackable。
        // 不从启用的 000_100CN_*、!ext* 或独立作者图标包取基准，也不遍历整个 ImagePacks2。
        internal byte[]? Get(string key)
        {
            string folder = key[..key.LastIndexOf('/')];
            while (true)
            {
                string stem = folder.Replace('/', '_');
                if (!ManagedIcon.IsMatch(stem))
                {
                    foreach (string suffix in new[] { ".NPK", "_.NPK" })
                    {
                        string file = Path.Combine(root, stem + suffix);
                        if (!cache.TryGetValue(file, out var index))
                        {
                            index = ReadIndex(file);
                            cache.Add(file, index);
                        }
                        if (!index.TryGetValue(key, out var slice)) continue;
                        using var source = File.OpenRead(file);
                        source.Position = slice.Offset;
                        byte[] bytes = new byte[slice.Size];
                        source.ReadExactly(bytes);
                        return bytes;
                    }
                }
                int split = folder.LastIndexOf('/');
                if (split < 0) return null;
                folder = folder[..split];
            }
        }

        internal void ReadOverrides(string file,Dictionary<string,byte[]> hits)
        {
            foreach(var pair in ReadIndex(file))
            {
                if(hits.ContainsKey(pair.Key)||pair.Value.Size>32*1024*1024)continue;
                using var stream=File.OpenRead(file);stream.Position=pair.Value.Offset;
                var bytes=new byte[pair.Value.Size];stream.ReadExactly(bytes);hits.Add(pair.Key,bytes);
            }
        }
        private Dictionary<string, Slice> ReadIndex(string file)
        {
            var entries = new Dictionary<string, Slice>();
            if (!File.Exists(file)) return entries;
            ModImport.CheckParents(file);
            using var stream = File.OpenRead(file);
            Span<byte> prefix = stackalloc byte[20];
            if (stream.Length < 52) return entries;
            stream.ReadExactly(prefix);
            int count = Int(prefix, 16);
            if (!prefix[..16].SequenceEqual(NpkSignature) || count is < 1 or > MaxEntries ||
                52L + count * RecordBytes > stream.Length) return entries;
            byte[] header = new byte[20 + count * RecordBytes];
            prefix.CopyTo(header);
            stream.ReadExactly(header.AsSpan(20));
            Span<byte> digest = stackalloc byte[32];
            stream.ReadExactly(digest);
            if (!digest.SequenceEqual(DirectoryHash(header)))
            {
                log($"原图包「{Path.GetFileName(file)}」目录摘要不一致，已跳过。");
                return entries;
            }
            for (int i = 20; i < header.Length; i += RecordBytes)
            {
                int offset = Int(header, i), size = Int(header, i + 4);
                if (offset < header.Length + 32 || size < 1 || (long)offset + size > stream.Length) continue;
                var block = header.AsSpan(i + 8, 256);
                int n = 0;
                while (n < block.Length && (block[n] ^= Mask[n]) != 0) n++;
                if (n is 0 or 256) continue;
                string path = Encoding.ASCII.GetString(block[..n]).Replace('\\', '/').ToLowerInvariant();
                if (wanted.Contains(path)) entries.TryAdd(path, new Slice(offset, size));
            }
            return entries;
        }
    }

    private readonly record struct Frame(ReadOnlyMemory<byte> Entry, ReadOnlyMemory<byte> Data)
    {
        internal bool IsLink => Entry.Length == 8;
        internal int Target => Int(Entry.Span, 4);
        internal bool Filler => !IsLink && (long)Int(Entry.Span, 8) * Int(Entry.Span, 12) <= 1;
        internal bool Same(Frame other) =>
            Entry.Span.SequenceEqual(other.Entry.Span) && Data.Span.SequenceEqual(other.Data.Span);
    }

    private static Frame[]? Parse(byte[] image)
    {
        if (image.Length < 32 || !image.AsSpan(0, 16).SequenceEqual(ImgSignature) || Int(image, 24) != 2)
            return null;
        int table = Int(image, 16), count = Int(image, 28);
        if (count < 1 || table < 8L * count || table > 36L * count || table > image.Length - 32) return null;
        int end = 32 + table, entry = 32, payload = end;
        var frames = new Frame[count];
        for (int i = 0; i < count; i++)
        {
            if (end - entry < 8) return null;
            bool link = Int(image, entry) == 17;
            int length = link ? 8 : 36;
            if (end - entry < length || (link && (uint)Int(image, entry + 4) >= (uint)count)) return null;
            int size = link ? 0 : Int(image, entry + 16);
            if (size < 0 || size > image.Length - payload) return null;
            frames[i] = new Frame(image.AsMemory(entry, length), image.AsMemory(payload, size));
            entry += length;
            payload += size;
        }
        return entry == end && payload == image.Length ? frames : null;
    }

    private static void WriteV2(Stream output, Frame[] frames)
    {
        long tableSize = frames.Sum(f => (long)f.Entry.Length);
        long size = 32 + tableSize + frames.Sum(f => (long)f.Data.Length);
        if (frames.Length == 0 || size > int.MaxValue - output.Position)
            throw new InvalidDataException("合成的图集为空或会导致图包超过 2 GB。");
        Span<byte> h = stackalloc byte[32];
        ImgSignature.CopyTo(h);
        Put(h, 16, (int)tableSize);
        Put(h, 20, 0);
        Put(h, 24, 2);
        Put(h, 28, frames.Length);
        output.Write(h);
        foreach (var f in frames) output.Write(f.Entry.Span);
        foreach (var f in frames) output.Write(f.Data.Span);
    }

    private static void WriteImage(Stream output, string key, Source[][] variants, OriginalImages originals, Action<string> log)
    {
        var first = Read(variants[0]);
        string winner = variants[0][0].Owner;
        void Whole(string? reason)
        {
            if (reason != null) log($"「{key}」{reason}，改用优先级最高的「{winner}」整张图。");
            if (first.Raw != null) output.Write(first.Raw);
            else WriteV2(output, first.Png!);
        }
        if (variants.Length == 1) { Whole(null); return; }
        var original = originals.Get(key);
        if (original == null) { Whole("未在客户端原版图包中找到基准图"); return; }
        var basis = Parse(original);
        if (basis == null) { Whole("原图不符合 IMG v2 帧结构"); return; }

        // 记录每个胜出帧来自哪个版本。链接只保留来源的目标帧，避免一直持有整组未胜出的图。
        var result = (Frame[])basis.Clone();
        var owners = new string?[basis.Length];
        var linked = new Dictionary<int, Frame>();
        var notes = new List<string>();
        int conflicts = 0;
        void Conflict(string note)
        {
            if (++conflicts <= 40) notes.Add(note);
        }
        for (int v = 0; v < variants.Length; v++)
        {
            var file = v == 0 ? first : Read(variants[v]);
            var frames = file.Png ?? Parse(file.Raw!);
            string owner = variants[v][0].Owner;
            if (frames == null) { Whole($"「{owner}」不符合 IMG v2 帧结构"); return; }
            if (frames.Length > result.Length)
            {
                Array.Resize(ref result, frames.Length);
                Array.Resize(ref owners, frames.Length);
            }
            int replaced = 0, appended = 0, yielded = 0;
            for (int i = 0; i < frames.Length; i++)
            {
                Frame input = frames[i];
                bool extra = i >= basis.Length;
                if (!extra && input.Same(basis[i])) continue;
                bool filler = extra && input.Filler;
                if (owners[i] is string prior)
                {
                    if (filler) continue;
                    if (!extra || !result[i].Filler)
                    {
                        if (!input.Same(result[i]))
                            Conflict($"第 {i} 帧「{prior}」与「{owner}」都有改动，保留「{prior}」。");
                        continue;
                    }
                    yielded++;
                }
                result[i] = input;
                owners[i] = owner;
                if (input.IsLink) linked[i] = frames[input.Target];
                if (!extra) replaced++;
                else if (!filler) appended++;
            }
            notes.Add($"「{owner}」替换 {replaced} 帧，追加 {appended} 帧，其中替换占位 {yielded} 帧。");
        }
        for (int i = 0; i < result.Length; ++i)
        {
            Frame f = result[i];
            if (f.Entry.IsEmpty) throw new InvalidDataException($"「{key}」第 {i} 帧缺少数据。");
            if (!f.IsLink) continue;
            int t = f.Target;
            if (result[t].IsLink) { Whole($"第 {i} 帧指向另一链接帧 {t}"); return; }
            if (linked.TryGetValue(i, out var expected) && !expected.Same(result[t]))
                Conflict($"「{owners[i]}」第 {i} 帧链接到第 {t} 帧，该帧按优先级取自「{owners[t] ?? "原版"}」。");
        }
        WriteV2(output, result);
        log($"「{key}」已合并 {result.Length} 帧，冲突 {conflicts} 处。");
        foreach (string note in notes) log($"「{key}」{note}");
        if (conflicts > 40) log($"「{key}」另有 {conflicts-40} 处冲突，已按相同优先级处理。");
    }

    private static (byte[]? Raw, Frame[]? Png) Read(Source[] files)
    {
        foreach (var item in files) ModImport.CheckParents(item.File);
        var first = files[0];
        if (first.Part == null && first.File.EndsWith(".img", StringComparison.OrdinalIgnoreCase))
        {
            var bytes = File.ReadAllBytes(first.File);
            if (bytes.Length == 0) throw new InvalidDataException($"「{first.Owner}」的「{first.Key}」为空。");
            return (bytes, null);
        }
        if (first.Part == null) return (null, [Png(first.File, default)]);
        var pngs = files.Where(f => f.Part != "frames.json").ToDictionary(f => f.Part!);
        if (pngs.Count == 0) throw new InvalidDataException($"「{first.Key}」帧目录缺少 0.png。");
        var json = files.SingleOrDefault(f => f.Part == "frames.json");
        if (json != null && new FileInfo(json.File).Length > 1024 * 1024)
            throw new InvalidDataException($"「{first.Key}」的 frames.json 超过 1 MB。");
        using var metadata = json == null ? null : JsonDocument.Parse(File.ReadAllText(json.File));
        if (metadata != null && metadata.RootElement.ValueKind != JsonValueKind.Object)
            throw new InvalidDataException($"「{first.Key}」的 frames.json 应为按帧号登记的对象。");
        var frames = new Frame[pngs.Count];
        for (int i = 0; i < frames.Length; ++i)
        {
            string number = i.ToString(System.Globalization.CultureInfo.InvariantCulture);
            if (!pngs.TryGetValue(number + ".png", out var file))
                throw new InvalidDataException($"「{first.Key}」缺少 {number}.png，帧号必须从 0 开始连续。");
            JsonElement info = default;
            metadata?.RootElement.TryGetProperty(number, out info);
            frames[i] = Png(file.File, info);
        }
        return (null, frames);
    }

    private static Frame Png(string file, JsonElement info)
    {
        int Value(string key, int defaultValue)
        {
            if (info.ValueKind == JsonValueKind.Undefined) return defaultValue;
            if (info.ValueKind != JsonValueKind.Object)
                throw new InvalidDataException($"「{file}」帧坐标应为 X、Y、W、H 对象。");
            if (!info.TryGetProperty(key, out var value)) return defaultValue;
            if (value.ValueKind != JsonValueKind.Number || !value.TryGetInt32(out int n))
                throw new InvalidDataException($"「{file}」的 {key} 应为整数。");
            return n;
        }
        using var source = File.OpenRead(file);
        Span<byte> head = stackalloc byte[29];
        ReadOnlySpan<byte> magic = [137, 80, 78, 71, 13, 10, 26, 10];
        if (source.Length < head.Length) throw new InvalidDataException($"「{file}」PNG 文件头不完整。");
        source.ReadExactly(head);
        int width = BinaryPrimitives.ReadInt32BigEndian(head[16..]);
        int height = BinaryPrimitives.ReadInt32BigEndian(head[20..]);
        if (!head[..8].SequenceEqual(magic) || !head[12..16].SequenceEqual("IHDR"u8) ||
            width is < 1 or > 4096 || height is < 1 or > 4096 || head[28] != 0 ||
            head[25] is not (0 or 2 or 3 or 4 or 6) ||
            !(head[24] == 8 || head[25] is 0 or 3 && head[24] is 1 or 2 or 4))
            throw new InvalidDataException($"「{file}」仅支持非隔行 PNG，宽高各 1 至 4096，常规 8 位或低位深的灰度、索引色。");
        int w = Value("W", width), h = Value("H", height);
        if (w is < 1 or > 4096 || h is < 1 or > 4096)
            throw new InvalidDataException($"「{file}」画布宽高应为 1 至 4096。");
        source.Position = 0;
        using var pixels = new MemoryStream();
        try
        {
            using var bitmap = new Bitmap(source);
            var data = bitmap.LockBits(new Rectangle(0, 0, width, height), ImageLockMode.ReadOnly,
                PixelFormat.Format32bppArgb);
            try
            {
                using var compressor = new ZLibStream(pixels, CompressionLevel.Optimal, true);
                byte[] row = new byte[width * 4]; // Windows 的非预乘 ARGB8888 在内存中按 BGRA 排列。
                for (int y = 0; y < height; y++)
                {
                    Marshal.Copy(data.Scan0 + y * data.Stride, row, 0, row.Length);
                    compressor.Write(row);
                }
            }
            finally { bitmap.UnlockBits(data); }
        }
        catch (Exception e) when (e is ArgumentException or ExternalException)
        {
            throw new InvalidDataException($"无法解码 PNG「{file}」。", e);
        }
        byte[] entry = new byte[36];
        Put(entry, 0, 16);
        Put(entry, 4, 6);
        Put(entry, 8, width);
        Put(entry, 12, height);
        Put(entry, 16, checked((int)pixels.Length));
        Put(entry, 20, Value("X", 0));
        Put(entry, 24, Value("Y", 0));
        Put(entry, 28, w);
        Put(entry, 32, h);
        return new Frame(entry, pixels.ToArray());
    }
}
