#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;

namespace PvfCode;

public static partial class ModArchiveAdapter
{
    private const int TableKeyMax = 40;
    private const int TableRowMax = 10535;

    // 长度按 UTF-16 代码单元计算。原文件可能没有结尾 NUL，也可能有多个。
    private readonly record struct TextLayout(int Bom, int Zeros, string Eol)
    {
        public byte[] Allocate(long count)
        {
            long units = Bom + count + Zeros;
            if (units > Array.MaxLength / 2) throw new InvalidDataException("文字文件过大，无法合并。");
            var result = new byte[(int)units * 2];
            if (Bom != 0) { result[0] = 0xff; result[1] = 0xfe; }
            return result;
        }
    }

    private static int TextRowEnd(ReadOnlySpan<char> text, int start, out int next)
    {
        int offset = text[start..].IndexOfAny('\r', '\n');
        if (offset < 0) return next = text.Length;
        int end = start + offset;
        next = end + 1;
        if (text[end] == '\r' && next < text.Length && text[next] == '\n') next++;
        return end;
    }

    private static void RequireText(ReadOnlySpan<char> body, string source)
    {
        int bad = body.IndexOf('\0');
        string issue = "正文中间含 NUL 字符";
        if (bad < 0)
        {
            try { Wide.GetByteCount(body); return; }
            catch (EncoderFallbackException ex) { bad = ex.Index; issue = "存在不完整的 UTF-16 字符"; }
        }
        int row = 1;
        for (int pos = 0; pos < bad;)
        {
            int end = TextRowEnd(body, pos, out pos);
            if (end >= bad) break;
            row++;
        }
        throw new InvalidDataException($"{source} 第 {row} 行{issue}。");
    }

    private static ReadOnlySpan<char> BaseText(byte[]? baseline, string source, out TextLayout layout)
    {
        if (baseline == null || baseline.Length == 0)
        {
            layout = new TextLayout(0, 1, "\r\n");
            return default;
        }
        if ((baseline.Length & 1) != 0)
            throw new InvalidDataException($"{source} 的 UTF-16LE 字节数为奇数。");

        // 此组件运行在 Windows x64。直接读取小端字符，避免为数十 MB 的表再建整份字符串。
        ReadOnlySpan<char> raw = MemoryMarshal.Cast<byte, char>(baseline.AsSpan());
        int bom = raw[0] == '\uFEFF' ? 1 : 0;
        var body = raw[bom..].TrimEnd('\0');
        RequireText(body, source);
        string eol = body.Contains("\r\n".AsSpan(), StringComparison.Ordinal) ? "\r\n" :
            body.Contains('\n') ? "\n" : body.Contains('\r') ? "\r" : "\r\n";
        layout = new TextLayout(bom, raw.Length - bom - body.Length, eol);
        return body;
    }

    private static byte[] EncodeTextLike(byte[]? baseline, string text)
    {
        var original = BaseText(baseline, "原版文字", out var layout);
        var body = text.AsSpan().TrimStart('\uFEFF').TrimEnd('\0');
        RequireText(body, "输入文字");
        if (baseline != null && original.SequenceEqual(body)) return baseline;

        long count = body.Length;
        for (int pos = 0; pos < body.Length;)
        {
            int end = TextRowEnd(body, pos, out pos);
            if (pos != end) count += layout.Eol.Length - (pos - end);
        }
        var result = layout.Allocate(count);
        var output = MemoryMarshal.Cast<byte, char>(result.AsSpan())[layout.Bom..];
        int written = 0;
        for (int pos = 0; pos < body.Length;)
        {
            int start = pos;
            int end = TextRowEnd(body, start, out pos);
            body[start..end].CopyTo(output[written..]);
            written += end - start;
            if (end == pos) break;
            layout.Eol.AsSpan().CopyTo(output[written..]);
            written += layout.Eol.Length;
        }
        return result;
    }

    private sealed class StringSlot(string key)
    {
        public readonly string Key = key;
        public int Start = -1, ValueStart, End, Ending;
        public int Seen = -1, Line, Writer = -1;
        public ReadOnlyMemory<char> Value;
        public int Length => Key.Length + 1 + Value.Length;
        public bool Unchanged(ReadOnlySpan<char> original) =>
            Start >= 0 && original[ValueStart..End].SequenceEqual(Value.Span);

        public void Write(Span<char> target)
        {
            Key.AsSpan().CopyTo(target);
            target[Key.Length] = '>';
            Value.Span.CopyTo(target[(Key.Length + 1)..]);
        }
    }

    private static ReadOnlySpan<char> TableKey(ReadOnlySpan<char> row, out int valueAt)
    {
        var visible = row.TrimStart().TrimStart('\uFEFF').TrimStart();
        if (visible.IsEmpty || visible.StartsWith("//", StringComparison.Ordinal) ||
            visible.TrimEnd().Equals("#PVF_File", StringComparison.OrdinalIgnoreCase))
        {
            valueAt = -1;
            return default;
        }
        valueAt = row.IndexOf('>') + 1;
        return valueAt == 0 ? default : row[..(valueAt - 1)].Trim().Trim('\uFEFF').Trim();
    }

    private static bool HasKeyControl(ReadOnlySpan<char> key)
    {
        foreach (char c in key) if (char.IsControl(c)) return true;
        return false;
    }

    private static byte[] MergeRegisteredText(string path, byte[] baseline, List<Edit> inputs, List<string> report)
    {
        var original = BaseText(baseline, path + " 原版", out var layout);
        var slots = new Dictionary<string, StringSlot>(StringComparer.Ordinal);
        var index = slots.GetAlternateLookup<ReadOnlySpan<char>>();
        bool hasFullTable = false;

        // 只索引作品提到的键。正文用原输入的切片，既不 Split 大表也不复制未改动的值。
        foreach (var item in inputs)
        {
            hasFullTable |= !item.Part.Merge;
            var text = item.Content.AsSpan().TrimEnd('\0');
            RequireText(text, $"「{item.Part.Owner}」{path}");
            for (int pos = 0; pos < text.Length;)
            {
                int start = pos;
                int end = TextRowEnd(text, start, out pos);
                var key = TableKey(text[start..end], out _);
                if (key.IsEmpty || key.Length > TableKeyMax || index.ContainsKey(key)) continue;
                string name = key.ToString();
                slots.Add(name, new StringSlot(name));
            }
        }

        // 原表的注释、空行、异常和重复都不重排。整表输入照抄的旧异常也不作为新改动。
        var inherited = new HashSet<string>(StringComparer.Ordinal);
        var exceptions = inherited.GetAlternateLookup<ReadOnlySpan<char>>();
        for (int pos = 0; pos < original.Length;)
        {
            int start = pos;
            int end = TextRowEnd(original, start, out pos);
            var row = original[start..end];
            var key = TableKey(row, out int at);
            if (at < 0) continue;
            bool match = index.TryGetValue(key, out var slot);
            if (hasFullTable && (key.IsEmpty || key.Length > TableKeyMax || HasKeyControl(key) ||
                row.Length + (pos - end == 2 ? 1 : 0) > TableRowMax || slot is { Start: >= 0 }))
                inherited.Add(row.ToString());
            if (!match || slot == null || slot.Start >= 0) continue;
            slot.Start = start;
            slot.ValueStart = start + at;
            slot.End = end;
            slot.Ending = pos - end;
        }

        var changed = new List<StringSlot>();
        var added = new List<StringSlot>();
        for (int i = 0; i < inputs.Count; i++)
        {
            var input = inputs[i];
            string owner = $"「{input.Part.Owner}」{path}";
            var text = input.Content.AsSpan().TrimEnd('\0');
            int warnings = 0, replaced = 0, appended = 0, line = 0;
            var conflicts = new Dictionary<int, (int Count, string Key, int Before, int After)>();
            void Warn(string message)
            {
                if (++warnings <= 5) report.Add($"{owner} 第 {line} 行{message}。");
            }

            for (int pos = 0; pos < text.Length;)
            {
                line++;
                int start = pos;
                int end = TextRowEnd(text, start, out pos);
                var row = text[start..end];
                var key = TableKey(row, out int at);
                if (at < 0 || (!input.Part.Merge && exceptions.Contains(row))) continue;
                if (key.IsEmpty)
                {
                    Warn(at == 0 ? "没有 >，已忽略" : "文字键为空，已忽略");
                    continue;
                }
                if (key.Length > TableKeyMax)
                    throw new InvalidDataException($"{owner} 第 {line} 行文字键超过 {TableKeyMax} 个字符。");
                if (HasKeyControl(key))
                    throw new InvalidDataException($"{owner} 第 {line} 行文字键含控制字符。");

                var slot = index[key];
                var value = input.Content.AsMemory(start + at, row.Length - at);
                int eol = slot.Ending == 0 ? layout.Eol.Length : slot.Ending;
                if ((long)key.Length + 1 + value.Length + eol - 1 > TableRowMax)
                    throw new InvalidDataException($"{owner} 第 {line} 行「{slot.Key}」超过 {TableRowMax} 个字符。");
                if (slot.Seen == i) Warn($"与第 {slot.Line} 行的键「{slot.Key}」重复，以后一行为准");

                if (slot.Writer >= 0 && slot.Writer != i &&
                    inputs[slot.Writer].Part.Owner != input.Part.Owner && !value.Span.SequenceEqual(slot.Value.Span))
                {
                    conflicts[slot.Writer] = conflicts.TryGetValue(slot.Writer, out var prior)
                        ? (prior.Count + 1, prior.Key, prior.Before, prior.After)
                        : (1, slot.Key, slot.Line, line);
                }
                slot.Seen = i;
                slot.Line = line;
                if (slot.Writer < 0)
                {
                    if (slot.Start >= 0 && original[slot.ValueStart..slot.End].SequenceEqual(value.Span)) continue;
                    if (slot.Start < 0) { added.Add(slot); appended++; }
                    else { changed.Add(slot); replaced++; }
                }
                else if (slot.Writer != i && !value.Span.SequenceEqual(slot.Value.Span)) replaced++;
                slot.Writer = i;
                slot.Value = value;
            }
            if (warnings > 5) report.Add($"{owner} 另有 {warnings - 5} 条重复键或忽略行提示。");
            foreach (var (previous, info) in conflicts)
                report.Add($"{owner} 改写了「{inputs[previous].Part.Owner}」写的 {info.Count} 个键，" +
                    $"以「{input.Part.Owner}」为准。首个键「{info.Key}」在前包第 {info.Before} 行、本包第 {info.After} 行。");
            report.Add($"{owner} 按键合并，改写 {replaced} 个，新增 {appended} 个。");
        }

        if (changed.Count == 0 && added.Count == 0) return baseline;
        // 仅改原行正文，原行尾直接从基线复制。新增键按首次出现顺序写在表尾。
        changed.Sort(static (a, b) => a.Start.CompareTo(b.Start));
        string newline = layout.Eol;
        bool separate = added.Count != 0 && !original.IsEmpty && original[^1] is not ('\r' or '\n');
        long size = original.Length + (separate ? newline.Length : 0);
        foreach (var slot in changed)
            if (!slot.Unchanged(original)) size += slot.Length - (slot.End - slot.Start);
        foreach (var slot in added) size += slot.Length + newline.Length;

        var result = layout.Allocate(size);
        var target = MemoryMarshal.Cast<byte, char>(result.AsSpan())[layout.Bom..];
        int src = 0, dst = 0;
        foreach (var slot in changed)
        {
            if (slot.Unchanged(original)) continue;
            original[src..slot.Start].CopyTo(target[dst..]);
            dst += slot.Start - src;
            slot.Write(target[dst..]);
            dst += slot.Length;
            src = slot.End;
        }
        original[src..].CopyTo(target[dst..]);
        dst += original.Length - src;
        if (separate) { newline.AsSpan().CopyTo(target[dst..]); dst += newline.Length; }
        foreach (var slot in added)
        {
            slot.Write(target[dst..]);
            dst += slot.Length;
            newline.AsSpan().CopyTo(target[dst..]);
            dst += newline.Length;
        }
        return result;
    }
}
