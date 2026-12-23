#nullable enable
using System;
using System.Collections.Generic;
using System.Linq;
using static FreshRoot.SirocoQuestChain;
using Spawn = (ushort Actor,uint Code,byte Level,byte Type,byte Object,byte Rank);

namespace FreshRoot;

internal static partial class RubyFloor03
{
    internal const int TombCost=3;
    internal static bool Managed(uint dungeon) => Regular(dungeon) || Hidden(dungeon);

    // [hidden dungeon info] 五组普通 / 强化精英，最后一组只有领主。
    private static int Group(uint dungeon) => dungeon switch
    {
        >=100000640 and <=100000644 => 0,
        >=100000645 and <=100000649 => 1,
        100000650 => 2,
        _ => -1
    };
    private static TombPrize? Rewards(uint dungeon,int floor) => Hidden(dungeon)
        ? TombRewards[Group(dungeon)].FirstOrDefault(p=>p.From<=floor && floor<=p.Until) : null;

    internal static bool ValidPrize(CharStore.RubyPrize03 prize)
    {
        if (prize.Spent || prize.Item<=0) return false;
        if (prize.Source==0) return prize.Tomb==0 && ValidBox(prize.Floor,prize.Item);
        if (Rewards(prize.Tomb,prize.Floor) is not {} range) return false;
        if (prize.Source==3)
        {
            int tier=Array.FindIndex(MixTiers,r=>r.Item==prize.Item);
            return Group(prize.Tomb)==0 ? tier is >=0 and <=2 : tier is >=1 and <=3;
        }
        if (prize.Source is not (1 or 2)) return false;
        int column=Array.IndexOf(Boxes,prize.Item);
        int cell=(prize.Source-1)*5+column;
        return column>=0 && cell<range.Weights.Length && range.Weights[cell]>0;
    }

    // 单机适配。按原表万分率，未出现时积累第二列，出现后重置并间隔两层。
    // 只在普通层实际通关时决定，下发、选图及重试使用同一次决定。
    internal static (uint Portal,int Kind,int Value) OfferTomb(int floor,int previous,int kind,int value)
    {
        if (floor is <6 or >60 || previous>0 && floor-previous<=2) return (0,kind,value);
        var rule=TombChances[floor];
        int roll=Random.Shared.Next(10000);
        if (roll>=rule.Chance+Math.Clamp(value,0,10000))
            return (0,kind,Math.Clamp(value,0,10000-rule.Step)+rule.Step);
        int next=floor>=11 && Random.Shared.Next(10000)<75 ? 5 : Random.Shared.Next(5);
        int upgraded=next<5 && Random.Shared.Next(10000)<5000 ? 1 : 0;
        return ((uint)TombRoutes[2*next+upgraded],next,0);
    }

    internal static Run? PlanTomb(Run from,uint id)
    {
        if (from.Portal!=id || from.IsTomb || Rewards(id,from.Floor) is not {} rules) return null;
        var maps=TombMaps[(int)(id-100000640)];
        var rooms=maps.Select((m,i)=>new Room(m.Id,(byte)(maps.Length-1-i),0,false)).ToArray();
        var layout=new Layout(0,id,rooms[0].Id,rooms[^1].Id,0,rooms,0);
        // 第二组相加可能不足 100，余量就是没有第二箱，不要归一化成必出。
        var prizes=new List<int>(2);
        for (int i=0;i<rules.Weights.Length;i+=5)
        {
            int roll=Random.Shared.Next(100);
            for (int j=0;j<5;j++)
                if ((roll-=rules.Weights[i+j])<0) { prizes.Add(Boxes[j]); break; }
        }
        if (prizes.Count is <1 or >2) return null;
        var run=new Run(from.Character,from.Account,from.Week,from.Floor,layout,0) { TombBoxes=prizes.ToArray() };
        for(int i=0;i<maps.Length;i++)
        {
            var map=maps[i];
            bool boss=i==maps.Length-1;
            var actors=new Spawn[map.Monsters.Length];
            for (int j=0;j<actors.Length;j++)
                actors[j]=(checked((ushort)(402+i*32+j)),map.Monsters[j],135,(byte)(boss ? 3 : 0),0,255);
            run.Actors.Add(map.Id,actors);
            run.Doors.Add(map.Id,(i==0 ? 0 : 1) | (boss ? 0 : 4));
        }
        Bound.Add(layout,run);
        return run;
    }

    internal static bool CanMix(uint id,int[] items)
    {
        if (!Hidden(id)) return false;
        var rule=MixRules[Group(id)];
        if (items.Length<rule.Min || items.Length>rule.Max) return false;
        foreach (int item in items)
        {
            int tier=Array.FindIndex(MixTiers,t=>t.Item==item);
            if (tier<0 || tier>rule.Top) return false;
        }
        return true;
    }

    // 本版合成窗口从最高档开始，显示总材料分 / 目标档分 × 100，达到 100 后停止。
    // 同一次抽数依次比较各档，避免低档另抽一次改变界面对应的累计概率。
    internal static int Mix(uint id,int[] items)
    {
        if (!CanMix(id,items)) return 0;
        int sum=items.Sum(item=>MixTiers.First(t=>t.Item==item).Points);
        int top=Group(id)==0 ? 2 : 3;
        int roll=Random.Shared.Next(100);
        for (int i=top;i>=top-2;i--)
            if (roll<(int)((float)sum/MixTiers[i].Target*100f)) return MixTiers[i].Item;
        return 0;
    }
}
