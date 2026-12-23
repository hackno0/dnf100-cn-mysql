#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Security.Cryptography;
using System.Text.Json;

namespace FreshRoot;

// CN100. Source: FIX-0014/装扮合成与克隆. The current compoundavatar_*.etc
// files contain material_master and the same stars as absolute bind row
// 13. The older chn_compound subfolder lists an earlier rare rotation.
internal static partial class AvatarCraftCatalog
{
    internal sealed record Product(string Name,string Kind,int Need);
    internal sealed record Entry(string Name,int Grade,int Jobs,int Part,bool Combinable,
        [property:System.Text.Json.Serialization.JsonPropertyName("Clone")] long CloneItem);
    internal sealed record Pick(long Item,int Weight);
    internal sealed record Formula(int Base,int Upper,long Fixed,Pick[] Advanced,Pick[] Rare,
        int[] Standard,int[] Abilities,string[] Labels);
    private sealed record Catalog(int Gold,int Master,Dictionary<long,Entry> Entries,Formula[] Recipes);

    private static readonly Lazy<Catalog> Data=new(() =>
    {
        using var raw=new MemoryStream(Convert.FromBase64String(RecipeData));
        using var archive=new GZipStream(raw,CompressionMode.Decompress);
        return JsonSerializer.Deserialize<Catalog>(archive)!;
    });

    internal static readonly string[] Names={"帽子","头部","脸部","上衣","下装","鞋","胸部","腰部"};
    internal static Product? Tool(long item) => item switch
    {
        21 => new("装扮合成器","normal",2),
        899 => new("黄金装扮合成器","gold",2),
        490704046 => new("巨匠装扮合成器","master",2),
        490706390 => new("完美装扮合成器（星海鸿宇天绫）","perfect",4),
        490710163 => new("梦想装扮合成器（星海鸿宇天绫）","dream",8),
        490710134 => new("稀有克隆装扮升级券","rareClone",1),
        490021464 => new("稀有克隆装扮升级券（累积在线得好礼）","rareClone",1),
        490025683 => new("稀有克隆装扮升级券（世界树）","rareClone",1),
        490026190 => new("稀有克隆装扮变更券（阿拉德流浪之旅）","rareClone",1),
        490026300 => new("稀有克隆装扮变更券（美罐）","rareClone",1),
        490710884 => new("稀有克隆装扮升级券（精灵咏叹调）","rareClone",1),
        490710886 => new("神器克隆装扮升级券（精灵咏叹调）","uniqueClone",1),
        490710906 => new("神兽神器装扮升级券","beastUpgrade",1),
        490706392 => new("神器克隆装扮升级券","uniqueClone",1),
        _ => null
    };

    internal static Entry? Find(int job,long item)
    {
        if (job is <0 or >=16 || !Data.Value.Entries.TryGetValue(item,out var value) ||
            (value.Jobs & (1 << job)) == 0 || GiftCatalog.AvatarSlot(item) != value.Part) return null;
        return value;
    }

    internal static Formula? For(int job,int part) => job is >=0 and <16 && part is >=0 and <8 ?
        Data.Value.Recipes[job*8+part] : null;

    internal static int RareChance(Formula recipe,long tool,int upperCount)
    {
        // Units are parts per ten thousand. Each of the two advanced
        // materials contributes [upper rare rate] once.
        int bonus = tool switch {899 => Data.Value.Gold,490704046 => Data.Value.Master,_ => 0};
        return recipe.Base + recipe.Upper * upperCount + bonus;
    }

    internal static long? Draw(Pick[] choices)
    {
        int total=choices.Sum(entry=>entry.Weight);
        if (total<=0) return null;
        int roll=RandomNumberGenerator.GetInt32(total);
        foreach (var pick in choices)
            if ((roll-=pick.Weight)<0) return pick.Item;
        return null;
    }
}
