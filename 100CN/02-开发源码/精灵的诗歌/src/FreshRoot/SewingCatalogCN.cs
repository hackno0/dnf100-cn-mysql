#nullable enable
using System;
using System.Collections.Generic;
using System.IO.Compression;
using System.Text.Json;

namespace FreshRoot;

// Original PRC scripts 490710946..490711011. This index supplies missing options and
// receipt labels only. It never changes the contents or odds of the four prize groups.
internal static class SewingCatalogCN
{
    private sealed record Data(Dictionary<long,AvatarOptionRules.Rule> Options, Dictionary<long,string> Names);
    private static readonly Lazy<Data> Catalog=new(()=>
    {
        using var stream=typeof(SewingCatalogCN).Assembly.GetManifestResourceStream("FreshRoot.sewing-cn.json.gz")!;
        using var raw=new GZipStream(stream,CompressionMode.Decompress);
        return JsonSerializer.Deserialize<Data>(raw)!;
    });
    internal static bool Box(long item)=>item is >=490710948 and <=490711008 or 490711011;
    internal static string Label(long item)=>Catalog.Value.Names.TryGetValue(item,out var name)
        && !string.IsNullOrWhiteSpace(name) ? name : $"物品 {item}";
    internal static bool ExtraOption(long item,out AvatarOptionRules.Rule rule)
        =>Catalog.Value.Options.TryGetValue(item,out rule!);
}
