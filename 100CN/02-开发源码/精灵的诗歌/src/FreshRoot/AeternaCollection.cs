#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace FreshRoot;

internal sealed partial record AeternaCollection(int[]? Gear=null,Dictionary<int,int>? Groups=null,
    int MonsterClaims=0,int GearClaims=0)
{
    internal static readonly AeternaCollection Empty=new();
    private static int Need(AeternaCN.MonsterGroup group) => group.Target==0 ? 10 : 50;
    private int Count(AeternaCN.MonsterGroup group) => Groups?.GetValueOrDefault(group.Id) ?? 0;
    internal bool Valid =>
        MonsterClaims is 0 or 1 or 3 or 7 or 15 or 31 && GearClaims is >=0 and <=3 &&
        (Groups==null || Groups.All(pair=>AeternaCN.Groups.TryGetValue(pair.Key,out var g) &&
            pair.Value>=0 && pair.Value<=Need(g))) &&
        (Gear==null || (Gear.Length<=286 && Gear.Distinct().Count()==Gear.Length && Gear.All(id=>AeternaCN.Page(id)>0)));

    internal byte[] MonsterPacket()
    {
        using var ms=new MemoryStream();
        using var w=new BinaryWriter(ms);
        w.Write(MonsterClaims);
        w.Write(AeternaCN.Groups.Count);
        foreach(var group in AeternaCN.Groups.Values.OrderBy(g=>g.Id))
        {
            int n=Count(group);
            w.Write(group.Id);
            w.Write(n);
            w.Write((byte)(n>=Need(group) ? 1 : 0));
        }
        return ms.ToArray();
    }

    internal byte[] GearPacket()
    {
        using var ms=new MemoryStream();
        using var w=new BinaryWriter(ms);
        w.Write((byte)(GearClaims&1));
        w.Write((byte)((GearClaims>>1)&1));
        w.Write(Gear?.Length ?? 0);
        if(Gear!=null) foreach(var id in Gear) w.Write(id);
        return ms.ToArray();
    }

    internal AeternaCollection? Take(int page,int index,out int item,out string reason)
    {
        item=0;
        reason="图鉴请求不完整，请重新打开";
        if(!Valid) { reason="账号图鉴记录异常，已保留原记录"; return null; }
        if(page==3 && index is >=0 and <5)
        {
            int bit=1<<index;
            if(MonsterClaims!=bit-1)
            {
                reason=(MonsterClaims&bit)!=0 ? "本账号已领过这一档怪物图鉴奖励" : "请按顺序领取怪物图鉴奖励";
                return null;
            }
            int count=AeternaCN.Groups.Values.Count(g=>Count(g)>=Need(g));
            int required=(index+1)*10;
            if(count<required) { reason=$"怪物图鉴已解锁 {count}/{required} 组"; return null; }
            item=index==4 ? 490020251 : 490020245+index;
            return this with {MonsterClaims=MonsterClaims|bit};
        }
        if(page is 4 or 5 && index==0)
        {
            int bit=page==4 ? 1 : 2;
            if((GearClaims&bit)!=0) { reason="本账号已领过这一类装备图鉴奖励"; return null; }
            int Collected(int p) => Gear?.Count(id=>AeternaCN.Page(id)==p) ?? 0;
            // Both functional tabs send (5,0) and share one flag. The client counts one tab at a time.
            int count=page==4 ? Collected(1) : Math.Max(Collected(2),Collected(3));
            if(count<60)
            {
                reason=page==4 ? $"专属装备图鉴已收集 {count}/60 件" : $"功能型装备图鉴单页最多已收集 {count}/60 件";
                return null;
            }
            item=page==4 ? 490020249 : 490020250;
            return this with {GearClaims=GearClaims|bit};
        }
        return null;
    }

    internal AeternaCollection Register(IEnumerable<int> actual)
    {
        var gear=(Gear ?? []).ToHashSet();
        bool changed=false;
        foreach(var id in actual)
        {
            int entry=AeternaCN.Standard(id);
            if(AeternaCN.Page(entry)>0 && gear.Add(entry)) changed=true;
        }
        return changed ? this with {Gear=gear.Order().ToArray()} : this;
    }

    // One entry per completed world encounter, not per copy of a monster in the room.
    internal AeternaCollection Encounter(AeternaCN.MonsterGroup group)
    {
        int target=Need(group);
        int count=Count(group);
        if(count<0 || count>=target) return this;
        var values=Groups==null ? new Dictionary<int,int>() : new Dictionary<int,int>(Groups);
        values[group.Id]=count+1;
        return this with {Groups=values};
    }
}
