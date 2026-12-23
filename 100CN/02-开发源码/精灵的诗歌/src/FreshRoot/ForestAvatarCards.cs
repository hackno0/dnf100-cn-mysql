#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Text.Json;

namespace FreshRoot;

// Each [change avatar] script has its own input whitelist and products.
// No card accepts the output item from the client.
internal static partial class ForestAvatarCards
{
    private sealed record Tables(Dictionary<long,Dictionary<long,long>> Cards,Dictionary<long,int[]> BeastInputs);
    private static readonly Lazy<Tables> Data=new(()=>
    {
        using var raw=new MemoryStream(Convert.FromBase64String(Rules));
        using var decoded=new GZipStream(raw,CompressionMode.Decompress);
        return JsonSerializer.Deserialize<Tables>(decoded)!;
    });

    internal static bool Supported(long card)=>card is 490710886 or 490710906 or 490710884 or 490021464 or 490026190 or 490026300;

    internal static AvatarCraftCatalog.Entry? Source(long card,int job,long item)
    {
        var known=AvatarCraftCatalog.Find(job,item);
        if (known!=null || card!=490710906 || !Data.Value.BeastInputs.TryGetValue(item,out var rule) ||
            job!=rule[0] || GiftCatalog.AvatarSlot(item)!=rule[1]) return known;
        return new("神兽升级券原表稀有装扮",3,1<<job,rule[1],false,0);
    }

    // 190、300、884 的 [change avatar] 四元组和 [stackable action limit indexes] 均为同一批 3158 项。
    internal static long Product(long card,long input)=>Data.Value.Cards[card is 490026190 or 490026300 ? 490710884 : card].GetValueOrDefault(input);
}
