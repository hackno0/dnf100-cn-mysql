#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text.Json;

namespace FreshRoot;

// FIX-0008. Only native boosters whose entire product list occurs in
// runebook.etc. These are separate from [action type] rune random boxes.
internal static class RuneGifts
{
    internal sealed record Rule(int Mask,int Delay,bool Own,int Count,Dictionary<int,int> Groups,int[] Pools)
    {
        internal bool Allowed(CharRow row) => row.Job is >=0 and <16 && (Mask&(1<<row.Job))!=0;
        internal void Draw(CharRow row,List<GiftCatalog.Reward> rewards)
        {
            if(Groups.Count!=0)
            {
                // Branch 0 has its own pool in the source, never fall back to
                // that pool when a newer branch has no corresponding entry.
                if(!Groups.TryGetValue(row.Job*16+RuneBook.Branch(row),out int number))
                    throw new InvalidDataException("此礼盒没有对应转职的奖池。");
                rewards.Add(Pick(number));
                return;
            }
            foreach(int number in Pools)rewards.Add(Pick(number));
        }
    }
    private sealed record Catalog(Dictionary<long,Rule> Boxes,int[][] Pools);
    private static readonly Lazy<Catalog> Data=new(()=>
    {
        using var file=typeof(RuneGifts).Assembly.GetManifestResourceStream("FreshRoot.rune-gifts.json.gz")
            ?? throw new InvalidDataException("缺少护石与符文礼包表。");
        using var input=new GZipStream(file,CompressionMode.Decompress);
        return JsonSerializer.Deserialize<Catalog>(input) ?? throw new InvalidDataException("护石与符文礼包表为空。");
    });
    internal static Rule? Box(long item) => Data.Value.Boxes.GetValueOrDefault(item);
    internal static bool Daily(long item) => item is >=490705571 and <=490705575 or >=490708186 and <=490708191;
    private static GiftCatalog.Reward Pick(int number)
    {
        // The index stores pairs of (item, cumulative weight). A three-pack
        // has three independent pools, even if their contents are identical.
        int[] pool=Data.Value.Pools[number];
        int ticket=RandomNumberGenerator.GetInt32(pool[^1]);
        int lo=0,hi=pool.Length/2-1;
        while(lo<hi)
        {
            int mid=lo+(hi-lo)/2;
            if(ticket<pool[2*mid+1])hi=mid;
            else lo=mid+1;
        }
        return new(pool[2*lo],1,"growth-stone");
    }
}
