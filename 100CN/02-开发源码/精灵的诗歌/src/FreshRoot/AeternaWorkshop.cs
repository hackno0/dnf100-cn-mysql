#nullable enable
using System;
using System.Collections.Generic;
using System.Linq;

namespace FreshRoot;

internal static partial class AeternaCN
{
    internal sealed record Product(int Line,int Item,int Count,int Weight,int Great);
    internal sealed record Recipe(int Id,int Level,int Limit,int Seconds,
        (int Item,int Count)[] Ingredients,Product[] Products)
    {
        internal Product? Roll()
        {
            int pick=Random.Shared.Next(1000000);
            foreach(var result in Products)
            {
                if(pick<result.Weight) return result;
                pick-=result.Weight;
            }
            return null;
        }
    }
}

// The result is fixed when the ingredients are saved. Empty space in the bag
// affects delivery, never the roll or the life of a paid job.
internal sealed record AeternaJob(int Recipe,int Finish,int Line);
internal sealed record AeternaWorkshop(string Week,AeternaJob?[] Slots,Dictionary<int,int> Counts)
{
    internal const int Catalyst=490019299;
    internal const int SecondsPerUnit=600;
    internal static int Level(int slot) => slot switch
    {
        0 or 1 => 1, 2 => 30, 3 => 50, _ => int.MaxValue
    };

    internal static AeternaWorkshop? Current(AeternaProgress profile,DateTimeOffset now)
    {
        var week=CharStore.DungeonCountsWeek(now);
        if(profile.Workshop is not {} old) return new(week,new AeternaJob?[4],new());
        if(old.Slots is not {Length:4} || old.Counts==null || old.Counts.Count>10 ||
            old.Week is not {Length:8} || string.CompareOrdinal(old.Week,week)>0 ||
            old.Slots.Any(job=>job!=null && (job.Finish<=0 ||
                !AeternaCN.Recipes.TryGetValue(job.Recipe,out var recipe) ||
                !recipe.Products.Any(x=>x.Line==job.Line))) ||
            old.Counts.Any(x=>!AeternaCN.Recipes.TryGetValue(x.Key,out var r) ||
                r.Limit<=0 || x.Value<0 || x.Value>r.Limit)) return null;
        return new(week,(AeternaJob?[])old.Slots.Clone(),old.Week==week ? new(old.Counts) : new());
    }

    internal byte[] Packet()
    {
        var bytes=new byte[56];
        for(int i=0;i<4;i++)
        {
            if(Slots[i] is not {} job) continue;
            bytes[i*9]=checked((byte)job.Recipe);
            // +1 is reserved. +5 is compared with the synchronized current second.
            BitConverter.GetBytes(job.Finish).CopyTo(bytes,i*9+5);
        }
        int tail=36;
        foreach(var (id,count) in Counts.OrderBy(p=>p.Key))
        {
            bytes[tail++]=checked((byte)id);
            bytes[tail++]=checked((byte)count);
        }
        return bytes;
    }
}
