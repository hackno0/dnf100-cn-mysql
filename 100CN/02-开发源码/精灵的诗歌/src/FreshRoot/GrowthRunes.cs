using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text.Json;

namespace FreshRoot;

// FIX-0009：runebook.etc 的职业、转职和技能行，按本版 evildom-boss-runes、
// equipment-meta 的稀有度和等级筛选。只保留稀有符文和 100 级圣痕两档。
internal static class GrowthRunes
{
    private sealed record Role(string Job,int Grow,uint[] Rune,uint[] Rare,uint[] Artifact);
    private static readonly Lazy<Role[]> Roles = new(() =>
    {
        using var input=typeof(GrowthRunes).Assembly.GetManifestResourceStream("FreshRoot.growth-rune-pools.json")
            ?? throw new InvalidDataException("缺少本版成长活动护石与符文表。");
        return JsonSerializer.Deserialize<Role[]>(input) ?? throw new InvalidDataException("成长活动符文表为空。");
    });
    private static readonly Lazy<HashSet<uint>> Stones = new(() =>
        Roles.Value.SelectMany(r=>r.Rare.Concat(r.Artifact)).ToHashSet());
    private static readonly Lazy<HashSet<uint>> Runes = new(() => Roles.Value.SelectMany(r=>r.Rune).ToHashSet());
    internal static bool Contains(long id,bool rune) =>
        id is >0 and <=uint.MaxValue && (rune ? Runes : Stones).Value.Contains((uint)id);


}

public sealed partial class CharStore
{
    private static TalismanItem GrowthStone(List<TalismanItem> bag,uint id,bool rune)
    {
        if(!GrowthRunes.Contains(id,rune))return null;
        return NewStone(bag,id,rune);
    }

    // Dedicated list 46. Mail, native drops, and boxes share the same slot boundaries.
    private static TalismanItem NewStone(List<TalismanItem> bag,uint id,bool rune)
    {
        if(rune?!IsRune(id):!IsTalisman(id))return null;
        int slot=FirstFreeSlot(bag.Select(item=>item.Slot).ToHashSet(),rune?80:0,rune?319:79);
        if(slot<0)return null;
        if(rune)return new TalismanItem(slot,id,new byte[3]);
        byte[] camps=[1,2,3,4,5];
        for(int i=0;i<3;i++)
        {
            int other=RandomNumberGenerator.GetInt32(i,camps.Length);
            (camps[i],camps[other])=(camps[other],camps[i]);
        }
        return new TalismanItem(slot,id,camps[..3]);
    }
}
