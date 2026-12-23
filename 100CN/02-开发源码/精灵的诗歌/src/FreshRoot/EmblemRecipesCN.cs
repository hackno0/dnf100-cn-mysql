#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Security.Cryptography;
using System.Text.Json;

namespace FreshRoot;

// CN100 emblemcompound_chn.etc uses [grade], not [rarity]. Grade 4 is
// platinum and grade 7 is luminous, although both have rarity 6.
internal static partial class EmblemRecipesCN
{
    internal const uint Fragments=490706607;
    private const int PlatinumBooster=490701271;
    private sealed record Pick(int Booster,int Weight);
    private sealed record Booster(int Draws,Pick[] Picks);
    private sealed record Rules(Dictionary<int,int[]> Recipes,Dictionary<uint,int> Grades,
        Dictionary<int,Booster> Weighted,Dictionary<int,uint[]> Pools,uint[][] Platinum,
        Dictionary<int,int> Extra,Dictionary<uint,string> Names);
    private static readonly Lazy<Rules> Source=new(()=>
    {
        using var data=new MemoryStream(Convert.FromBase64String(Data));
        using var input=new GZipStream(data,CompressionMode.Decompress);
        return JsonSerializer.Deserialize<Rules>(input)!;
    });

    internal static string Name(uint id) => id==Fragments ? "劣化的徽章碎片" :
        Source.Value.Names.GetValueOrDefault(id) ?? $"徽章 {id}";

    internal static bool Compound(int job,uint[] materials,Dictionary<uint,int> results)
    {
        var rules=Source.Value;
        if (materials.Length is <2 or >5 ||
            !rules.Grades.TryGetValue(materials[0],out int grade) ||
            !materials.All(i=>rules.Grades.GetValueOrDefault(i)==grade) ||
            !rules.Recipes.TryGetValue(grade,out var formulas) ||
            materials.Length>formulas.Length+1) return false;
        return Roll(job,formulas[materials.Length-2],results);
    }

    // avatardisjointinfo_chn.etc: 10, 20 or 120 base points. Apply each
    // listed result booster once. Individual draw counts live in the stk.
    internal static bool Disjoint(int job,int grade,int socketPoints,Dictionary<uint,int> results)
    {
        int baseline=grade switch {1=>10,2=>20,3=>120,_=>0};
        if (baseline==0 || socketPoints<0) return false;
        int[] tables=(baseline+socketPoints) switch
        {
            <20=>[490701272],
            <50=>[490701272,490701273],
            <70=>[490701272,490701274],
            <120=>[490701275,490701276,490701277],
            _=>[490701275,490706412,490701277]
        };
        foreach(int id in tables)
            if (!Roll(job,id,results)) return false;
        return true;
    }

    // Outer booster chooses a pool. [stackable] and [charactor] rows in
    // these CN tables have equal weights of 100 and give one emblem.
    internal static bool Roll(int job,int booster,Dictionary<uint,int> results,int depth=0)
    {
        var rules=Source.Value;
        if (depth>3 || job<0 || job>=rules.Platinum.Length) return false;
        if (rules.Weighted.TryGetValue(booster,out var group))
        {
            for(int k=0;k<group.Draws;k++)
            {
                int ticket=RandomNumberGenerator.GetInt32(group.Picks.Sum(p=>p.Weight));
                var chosen=group.Picks.First(p=>(ticket-=p.Weight)<0);
                if (!Roll(job,chosen.Booster,results,depth+1)) return false;
            }
            return true;
        }
        uint[]? pool=booster==PlatinumBooster ? rules.Platinum[job] : rules.Pools.GetValueOrDefault(booster);
        if (pool==null || pool.Length==0) return false;
        uint id=pool[RandomNumberGenerator.GetInt32(pool.Length)];
        if (!MedalDaphne.Data.Value.Emblems.ContainsKey(id)) return false;
        results[id]=results.GetValueOrDefault(id)+1;
        // Seven same-grade pools also have a guaranteed [etc] row.
        if (rules.Extra.TryGetValue(booster,out int count))
            results[Fragments]=results.GetValueOrDefault(Fragments)+count;
        return true;
    }
}
