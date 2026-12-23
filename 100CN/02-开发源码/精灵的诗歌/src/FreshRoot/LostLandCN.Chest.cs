#nullable enable
using System;
using System.Collections.Generic;
using System.Linq;

namespace FreshRoot;

internal static partial class LostLandCN
{
    internal sealed record Chest(string Receipt,int[] Items)
    {
        internal string Describe() => string.Join("、",Items.GroupBy(i=>i)
            .Select(g=>$"{ChestNames[g.Key]}×{g.Count()}"));
    }

    internal static bool ChestCode(uint code) => code is 37224 or 37271 or 37279;

    internal sealed partial class Run
    {
        private readonly Dictionary<(uint Map,uint Code,ushort Stamp),Chest> opened=new();
        internal List<Chest> Due { get; }=new();

        // [ignore change map] keeps the original chest state throughout the
        // visit. The random ushort in C39 is only used for replay filtering.
        internal bool OpenChest(GameSession s,byte[] body)
        {
            if(!Playing(s) || !QuestObjects.IsObjectReport(body)) return false;
            uint code=BitConverter.ToUInt32(body,0);
            var key=(Here.Id,code,BitConverter.ToUInt16(body,39));
            if(!ChestCounts.TryGetValue((Here.Id,code),out int max)) return false;
            if(opened.TryGetValue(key,out var existing)) return Due.Contains(existing);
            int ordinal=opened.Keys.Count(k=>k.Map==Here.Id && k.Code==code);
            if(ordinal>=max) return false;
            // The original action deducts the key(s) and emits the destruction
            // report. Neither a boss kill nor the appearance of a chest pays.
            if(code is 37271 or 37279)
            {
                uint guard=Here.Id switch
                {
                    11251=>59812,11219=>69646,11232=>69619,38000=>69625,
                    38020=>69634,38045=>69584,38047=>69591,38062=>69660,_=>0
                };
                if(guard==0 || !s.KilledByMap.TryGetValue(Here.Id,out var dead) ||
                    !Here.Actors.Select((m,i)=>(m.Code,Id:(uint)(Here.First+i)))
                        .Any(m=>m.Code==guard && dead.Contains(m.Id))) return false;
            }
            // One [item] reference per pool. Less than 10000 leaves an empty
            // interval in that pool. Never normalize it or reroll on a retry.
            var picked=new List<int>();
            int start=code==37279?3:0, end=code==37279?9:3;
            for(int p=start;p<end;p++)
            {
                int roll=Random.Shared.Next(10000);
                foreach(var entry in ChestPools[p])
                {
                    roll-=entry.Weight;
                    if(roll>=0) continue;
                    picked.Add(entry.Item);
                    break;
                }
            }
            var chest=new Chest($"{Here.Id}-{code}-{ordinal}",picked.ToArray());
            opened.Add(key,chest);
            Due.Add(chest);
            return true;
        }
    }
}
