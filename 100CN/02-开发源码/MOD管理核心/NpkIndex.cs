using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Text;

// 只读普通 NPK 索引。字段和名称表与本区 D173Ex.Npk.cs 对齐，不提取或执行包内文件。
internal static class NpkIndex
{
    private const int HeaderSize = 20;
    private const int NameSize = 256;
    private const int EntrySize = 8 + NameSize;
    private const int DigestSize = 32;
    private const int MaxEntries = 262144;
    private static readonly byte[] NameMask = CreateNameMask();
    private static readonly UTF8Encoding Utf8 = new(false, true);
    private static readonly Encoding? Gbk = CodePagesEncodingProvider.Instance.GetEncoding(
        936, EncoderFallback.ExceptionFallback, DecoderFallback.ExceptionFallback);

    internal static (string Kind, string[] Paths) Read(string path)
    {
        using var input = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read,
            65536, FileOptions.SequentialScan);
        return Read(input,input.Length);
    }
    internal static (string Kind,string[] Paths) Read(Stream input,long length)
    {
        if (length < HeaderSize) throw new InvalidDataException("NPK 文件头不完整。");
        Span<byte> header = stackalloc byte[HeaderSize];
        input.ReadExactly(header);
        if (!header[..16].SequenceEqual("NeoplePack_Bill\0"u8))
            throw new InvalidDataException("文件头不符合本版 NPK 格式。");

        int count = BinaryPrimitives.ReadInt32LittleEndian(header[16..]);
        long firstData = HeaderSize + (long)count * EntrySize + DigestSize;
        if (count <= 0 || firstData > length)
            throw new InvalidDataException("NPK 为空或索引不完整。");
        if (count > MaxEntries)
            throw new InvalidDataException($"单包超过 {MaxEntries} 项，请拆分后添加。");

        var paths = new string[count];
        var unique = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var ranges = new (int Offset, int Size)[count];
        Span<byte> record = stackalloc byte[EntrySize];
        string? kind = null;
        for (int i = 0; i < count; i++)
        {
            input.ReadExactly(record);
            int offset = BinaryPrimitives.ReadInt32LittleEndian(record);
            int size = BinaryPrimitives.ReadInt32LittleEndian(record[4..]);
            if (offset < firstData || size <= 0 || (long)offset + size > length)
                throw new InvalidDataException($"NPK 第 {i + 1} 项为空或数据范围无效。");
            ranges[i] = (offset, size);

            string key = DecodePath(record[8..], i + 1);
            if (!unique.Add(key))
                throw new InvalidDataException($"NPK 内有重复路径「{key}」。");
            paths[i] = key;
            string entryKind = Classify(key);
            if (kind != null && kind != entryKind)
                throw new InvalidDataException("同一 NPK 内混有图片和声音，请分别打包。");
            kind = entryKind;
        }

        // D173Ex 允许多条资源共用完全相同的数据块，但不应只有部分字节重叠。
        Array.Sort(ranges);
        for (int i = 1; i < ranges.Length; i++)
        {
            var previous = ranges[i - 1];
            if (ranges[i] != previous && ranges[i].Offset < (long)previous.Offset + previous.Size)
                throw new InvalidDataException("NPK 内部的数据块存在异常重叠。");
        }
        return (kind!, paths);
    }

    private static string DecodePath(Span<byte> field, int number)
    {
        for (int i = 0; i < field.Length; i++) field[i] ^= NameMask[i];
        int end = field.IndexOf((byte)0);
        if (end <= 0)
            throw new InvalidDataException($"NPK 第 {number} 项路径为空或过长。");
        string value;
        try { value = Utf8.GetString(field[..end]); }
        catch (DecoderFallbackException)
        {
            if (Gbk == null) throw new InvalidDataException($"无法识别 NPK 第 {number} 项的名称编码。");
            try { value = Gbk.GetString(field[..end]); }
            catch (DecoderFallbackException)
            {
                throw new InvalidDataException($"NPK 第 {number} 项的路径编码无效。");
            }
        }

        string key = value.Replace('\\', '/').Normalize(NormalizationForm.FormC).ToLowerInvariant();
        foreach (char c in key)
            if (char.IsControl(c) || c is ':' or '*' or '?' or '"' or '<' or '>' or '|')
                throw new InvalidDataException($"NPK 第 {number} 项包含非法路径字符。");
        foreach (string part in key.Split('/'))
            if (part.Length == 0 || part is "." or ".." || part.EndsWith('.') || part.EndsWith(' '))
                throw new InvalidDataException($"NPK 第 {number} 项必须使用有效的相对路径。");
        return key;
    }

    private static string Classify(string key)
    {
        string extension = Path.GetExtension(key);
        bool soundFolder = key.StartsWith("sounds/", StringComparison.Ordinal)
            || key.StartsWith("sound/", StringComparison.Ordinal);
        bool imageFolder = key.StartsWith("sprite/", StringComparison.Ordinal);
        if (extension == ".img" && !soundFolder) return "image";
        if (!imageFolder && extension is ".ogg" or ".wav" or ".mp3" or ".flac") return "sound";
        throw new InvalidDataException($"NPK 资源类型未知或目录不匹配「{key}」。");
    }

    private static byte[] CreateNameMask()
    {
        var mask = new byte[NameSize];
        ReadOnlySpan<byte> prefix = "puchikon@neople dungeon and fighter "u8;
        prefix.CopyTo(mask);
        for (int i = prefix.Length; i < mask.Length - 1; i++) mask[i] = "DNF"u8[i % 3];
        return mask;
    }
}
