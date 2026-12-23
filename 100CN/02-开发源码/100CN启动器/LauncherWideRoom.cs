using System.Text;

internal sealed partial class ModManager
{
    // MOD-0009 只添加原画两边的图层。地图仍沿用当次活动生成的完整内容。
    partial void ConfigureWideRoom(Dictionary<string, byte[]> files)
    {
        WideScreenPreference mode;
        try
        {
            mode = WideScreenPreference.Read(Path.Combine(client, "100Plugins", "us100_widescreen.ini"));
        }
        catch (Exception e) when (e is IOException or InvalidDataException or UnauthorizedAccessException)
        {
            return; // 与启动器和组件的读取失败策略相同。
        }
        if (!mode.Valid || !mode.Enabled) return;

        const string main = "wide_side.ani";
        const string extra = "wide_side_40.ani";
        foreach (string file in new[] { main, extra })
        {
            using var source = typeof(ModManager).Assembly.GetManifestResourceStream("CN100.WideRoom." + file)
                ?? throw new InvalidDataException("缺少真宽屏房间侧图。" + file);
            using var data = new MemoryStream();
            source.CopyTo(data);
            files.Add("wide-seria-v1/pvf/map/common/seria_room/" + file, data.ToArray());
        }

        // 两张底图均宽 954，在地图横坐标 [-29,925)。负倍率让图片由锚点向左绘制。
        // 左侧覆盖 [-983,-29)，右侧覆盖 [925,1879)，只显示进入视野的部分。
        const string edges = """
            `Seria_Room/wide_side.ani`
            `[distantback]`
            -29 -200 0
            `Seria_Room/wide_side.ani`
            `[distantback]`
            1879 -200 0
            `Seria_Room/wide_side_40.ani`
            `[bottom]`
            -29 360 0
            `Seria_Room/wide_side_40.ani`
            `[bottom]`
            1879 360 0
            """;
        var utf8 = new UTF8Encoding(false, true);
        foreach (string variant in new[] { "(r)", "(f)" })
        {
            string key = "320/pvf/map/common/" + variant + "gate_seria.map";
            if (!files.TryGetValue(key, out var original)) throw new InvalidDataException("缺少赛丽亚房间。" + variant);
            string map = utf8.GetString(original);
            int end = map.IndexOf("[/animation]", StringComparison.Ordinal);
            if (end < 0 || end != map.LastIndexOf("[/animation]", StringComparison.Ordinal) ||
                !map[..end].Contains("[animation]", StringComparison.Ordinal) ||
                !map[..end].Contains("`Seria_Room/backgruond.ani`", StringComparison.OrdinalIgnoreCase) ||
                !map[..end].Contains("`Seria_Room/backgruond_40px.ani`", StringComparison.OrdinalIgnoreCase) ||
                map.Contains("Seria_Room/wide_side", StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("赛丽亚房间的动画段已变化，未添加宽屏侧图。" + variant);
            string nl = map.Contains("\r\n", StringComparison.Ordinal) ? "\r\n" : "\n";
            files[key] = utf8.GetBytes(map.Insert(end, edges.ReplaceLineEndings(nl) + nl));
        }
    }
}
