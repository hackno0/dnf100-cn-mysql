#nullable enable
using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;

namespace PvfCode;

public static partial class ModArchiveAdapter
{
    private const int ScriptTokenSize = 5;
    private const int ScriptEditLimit = 3000;

    // Start 和 End 是原版词元的左闭右开区间。新增内容直接引用编译结果，
    // 不反编译字符串，也不改变浮点数、旧类型或字符串池编号的位模式。
    private readonly record struct ScriptHunk(int Start, int End, ReadOnlyMemory<byte> Added, bool Higher)
    {
        public bool Insertion => Start == End;
        public bool SameChange(ScriptHunk other) =>
            Start == other.Start && End == other.End && Added.Span.SequenceEqual(other.Added.Span);
    }

    private static byte[] MergeScriptVersions(string path, byte[] baseline, byte[] current,
        byte[] incoming, string lower, string higher, List<string> report)
    {
        byte[] PreferIncoming(string reason)
        {
            report.Add($"{path}　「{higher}」整份覆盖了「{lower}」的改动（{reason}）。");
            return incoming;
        }

        void RequireTokens(byte[] payload, string owner)
        {
            if (payload.Length % ScriptTokenSize != 0)
                throw new InvalidDataException($"{path}　{owner}的脚本末尾缺少完整的 5 字节词元。");
        }

        RequireTokens(baseline, "原版");
        RequireTokens(current, $"「{lower}」");
        RequireTokens(incoming, $"「{higher}」");
        bool list = path.EndsWith(".lst", StringComparison.OrdinalIgnoreCase);
        if (current.AsSpan().SequenceEqual(incoming))
        {
            if (list && ScriptListConflict(current) is string reason) return PreferIncoming(reason);
            report.Add($"{path}　「{lower}」与「{higher}」提交的脚本相同，只保留一份。");
            return current;
        }

        var edits = new List<ScriptHunk>();
        int left = FindScriptEdits(baseline, current, false, edits);
        if (left < 0) return PreferIncoming($"前面的包相对原版的改动超过 {ScriptEditLimit} 个词元");
        int right = FindScriptEdits(baseline, incoming, true, edits);
        if (right < 0) return PreferIncoming($"「{higher}」相对原版的改动超过 {ScriptEditLimit} 个词元");

        // 同一坐标先插入再替换，两个插入则低优先级在前。每侧自身的区间互不相交。
        edits.Sort(static (a, b) =>
        {
            int order = a.Start.CompareTo(b.Start);
            if (order != 0) return order;
            if (a.Insertion != b.Insertion) return a.Insertion ? -1 : 1;
            return a.Higher.CompareTo(b.Higher);
        });

        long size = baseline.Length;
        int kept = 0, covered = 0;
        for (int i = 0; i < edits.Count; i++)
        {
            var h = edits[i];
            if (kept > 0 && h.SameChange(edits[kept - 1])) continue;
            if (h.Start < covered)
                return PreferIncoming($"两边改动在原版第 {h.Start + 1} 个词元附近重叠");
            if (!h.Insertion) covered = h.End;
            edits[kept++] = h;
            size += h.Added.Length - (h.End - h.Start) * ScriptTokenSize;
        }
        if (size > Array.MaxLength) return PreferIncoming("合并后脚本超过单个数组的容量");

        var result = new byte[(int)size];
        int src = 0, dst = 0;
        for (int i = 0; i < kept; i++)
        {
            var h = edits[i];
            int gap = h.Start * ScriptTokenSize - src;
            baseline.AsSpan(src, gap).CopyTo(result.AsSpan(dst));
            dst += gap;
            h.Added.Span.CopyTo(result.AsSpan(dst));
            dst += h.Added.Length;
            src = h.End * ScriptTokenSize;
        }
        baseline.AsSpan(src).CopyTo(result.AsSpan(dst));
        if (list && ScriptListConflict(result) is string conflict) return PreferIncoming(conflict);

        string shared = kept == edits.Count ? "" : $"，其中 {edits.Count - kept} 处相同改动只写一次";
        report.Add($"{path}　「{lower}」与「{higher}」以原版为底合并，分别改动 {left}、{right} 个词元{shared}。");
        return result;
    }

    // 有界 Myers。每次插入或删除计 1，替换一个词元计 2。超过单侧上限返回 -1。
    private static int FindScriptEdits(byte[] original, byte[] changed, bool higher, List<ScriptHunk> output)
    {
        bool EqualAt(int a, int b) =>
            original.AsSpan(a * ScriptTokenSize, ScriptTokenSize)
                .SequenceEqual(changed.AsSpan(b * ScriptTokenSize, ScriptTokenSize));

        int n = original.Length / ScriptTokenSize, m = changed.Length / ScriptTokenSize;
        if (Math.Abs(n - m) > ScriptEditLimit) return -1;
        int prefix = 0;
        while (prefix < n && prefix < m && EqualAt(prefix, prefix)) prefix++;
        while (n > prefix && m > prefix && EqualAt(n - 1, m - 1)) { n--; m--; }
        n -= prefix;
        m -= prefix;
        if (n == 0 || m == 0)
        {
            if (n + m > ScriptEditLimit) return -1;
            if (n + m != 0)
                output.Add(new ScriptHunk(prefix, prefix + n,
                    changed.AsMemory(prefix * ScriptTokenSize, m * ScriptTokenSize), higher));
            return n + m;
        }

        // 第 d 行只存 d+1 个可能的前沿。下标 k 是删除次数，插入次数是 d-k，
        // 所在对角线 x-y=2k-d。即使达到 3000，单次回溯表也只占约 17.2 MiB。
        int limit = Math.Min(ScriptEditLimit, n + m);
        var trace = new int[limit + 1][];
        trace[0] = [0]; // 已去掉公共前缀，起点无需继续匹配。
        for (int d = 1; d <= limit; d++)
        {
            int[] row = trace[d] = new int[d + 1];
            for (int k = 0; k <= d; k++)
            {
                int x = ScriptStep(trace[d - 1], k, n, m, out _);
                if (x < 0) { row[k] = -1; continue; }
                int y = x + d - 2 * k;
                while (x < n && y < m && EqualAt(prefix + x, prefix + y)) { x++; y++; }
                row[k] = x;
                if (x != n || y != m) continue;

                // 逆推每一笔编辑的位置，连续的增删合成一段。无需为未改动的词元分配记录。
                int first = output.Count;
                for (int depth = d; depth > 0; depth--)
                {
                    int afterX = ScriptStep(trace[depth - 1], k, n, m, out bool insert);
                    int afterY = afterX + depth - 2 * k;
                    int start = prefix + afterX - (insert ? 0 : 1);
                    int end = prefix + afterX;
                    int offset = (prefix + afterY - (insert ? 1 : 0)) * ScriptTokenSize;
                    int length = insert ? ScriptTokenSize : 0;
                    if (output.Count > first && output[^1].Start == end)
                    {
                        var next = output[^1];
                        output[^1] = new ScriptHunk(start, next.End,
                            changed.AsMemory(offset, length + next.Added.Length), higher);
                    }
                    else output.Add(new ScriptHunk(start, end, changed.AsMemory(offset, length), higher));
                    if (!insert) k--;
                }
                return d;
            }
        }
        return -1;
    }

    // 返回这一步增删后的 x（尚未向前跳过相等词元），-1 表示没有可用前驱。
    private static int ScriptStep(int[] previous, int k, int n, int m, out bool insert)
    {
        int down = k < previous.Length ? previous[k] : -1;
        int right = k > 0 ? previous[k - 1] : -1;
        if (down >= 0 && down + previous.Length - 1 - 2 * k >= m) down = -1;
        if (right >= n) right = -1;
        insert = down > right;
        return insert ? down : right < 0 ? -1 : right + 1;
    }

    private static string? ScriptListConflict(ReadOnlySpan<byte> data)
    {
        const int pair = 2 * ScriptTokenSize;
        if (data.Length == 0) return null;
        if (data.Length % pair != 0) return "合并后的列表含不成对的编号和路径";
        int idOffset = data[0] == 0 ? 0 : ScriptTokenSize;
        int pathOffset = ScriptTokenSize - idOffset;
        var paths = new Dictionary<int, int>();
        for (int pos = 0; pos < data.Length; pos += pair)
        {
            if (data[pos + idOffset] != 0 || data[pos + pathOffset] is 0 or 3)
                return $"合并后的列表第 {pos / pair + 1} 行编号和路径类型或顺序不一致";
            int id = BinaryPrimitives.ReadInt32LittleEndian(data[(pos + idOffset + 1)..]);
            int path = BinaryPrimitives.ReadInt32LittleEndian(data[(pos + pathOffset + 1)..]);
            if (!paths.TryAdd(id, path) && paths[id] != path)
                return $"合并后列表编号 {id} 指向两个不同路径";
        }
        return null;
    }
}
