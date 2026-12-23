#nullable enable
using System;
using System.Collections.Generic;
using System.Linq;
using System.Security.Cryptography;

namespace FreshRoot;

internal static partial class AmalgamationCN
{
    internal static int Texture(long item)
    {
        int left=0,right=Armor.Length-1;
        while (left<=right)
        {
            int mid=left+(right-left)/2;
            var a=Armor[mid];
            if (item<a.First) right=mid-1;
            else if (item>a.Last) left=mid+1;
            else return a.Type;
        }
        return 0;
    }

    internal static bool NeedsBinding(long item) =>
        item>0 && EquipmentMetadata.Rarity(item) is 4 or 6 &&
        AccountCargoPolicy.Allows(item,false) && !AccountCargoPolicy.Allows(item,true);

    internal static bool Match(long target,long source)
    {
        int group=Group(source),part=EquipmentMetadata.WornSlot(target);
        if (group==0 || Group(target)!=0 || EquipmentMetadata.Level(target) is <1 or >100) return false;
        if (group is 1 or 3) return part==11 && Weapon(target)>0 &&
            EquipmentMetadata.Level(target)==100 && EquipmentMetadata.Rarity(target)==4;
        if (EquipmentMetadata.Rarity(target) is not (4 or 6) ||
            EquipmentMetadata.WornSlot(source)!=part || part is not (12 or 14 or 15 or 16 or 18 or 19 or 21 or 23)) return false;
        return part>=18 || Texture(source)>0 && Texture(source)==Texture(target);
    }

    private static int Tier(int group,int index) => group==3 ? (index-1)/6 : (index-1)%3;

    // The two native lists are independent; repeated categories are allowed.
    // Read IDs in LST order. The synergy lists order their tiers differently.
    internal static string Roll(int group)
    {
        if (group is not (1 or 3)) throw new ArgumentOutOfRangeException(nameof(group));
        var fields=new byte[5];
        for (int i=0;i<2;i++)
        {
            int r=RandomNumberGenerator.GetInt32(6000);
            for (int id=1;id<=18;id++)
            {
                r-=Tier(group,id)==2 ? 200 : 400;
                if (r<0) { fields[i]=(byte)id;break; }
            }
        }
        return Convert.ToHexString(fields);
    }

    internal static bool Valid(CharStore.FusionPart link)
    {
        if (link.Options is not {Length:10} || !link.Options.All(Uri.IsHexDigit) ||
            link.Source is { } source && (source.Item!=link.Item || source.Fusion!=null)) return false;
        var fields=Convert.FromHexString(link.Options);
        return Group(link.Item) switch
        {
            1 or 3 => link.Source==null && fields[0] is >=1 and <=18 && fields[1] is >=1 and <=18 &&
                fields[2]==0 && fields[3]==0 && fields[4]==0,
            2 => link.Options=="0000000000",
            4 => fields[0] is >=1 and <=3 && fields.Skip(1).All(n=>n==0),
            _ => false
        };
    }

    internal static int Fame(IEnumerable<(int EquipSlot,uint ItemId)> worn,
        Dictionary<int,CharStore.CraftState> states)
    {
        var pieces=new List<CharStore.FusionPart>(9);
        foreach (var (pos,gear) in worn)
        {
            if (states.TryGetValue(65536+pos,out var craft) && craft.Item==gear &&
                craft.Fusion is {} linked && Valid(linked) && Match(gear,linked.Item)) pieces.Add(linked);
        }
        int points=0;
        foreach (var p in pieces)
        {
            int group=Group(p.Item);
            if (group==4) points+=116; // famevalueinfo.etc [target amalgam group] 4
            else if (group==2) points+=pieces.Any(q=>Partner(p.Item,q.Item)) ? 116 : 58;
            else
            {
                var fields=Convert.FromHexString(p.Options);
                points+=Tier(group,fields[0]) switch {0=>46,1=>61,_=>77};
                // The second property requires three real pieces, regardless of set name.
                if (pieces.Count(x=>Group(x.Item)==2)==3)
                    points+=Tier(group,fields[1]) switch {0=>23,1=>31,_=>39};
            }
        }
        return points;
    }

    internal static void Write(byte[] row,int custom,int origin,int flag,int link,CharStore.FusionPart fusion)
    {
        if (!Valid(fusion)) return;
        // CN100 item row: custom ability (5), fusion marker bit 2 and material ID (u32).
        Convert.FromHexString(fusion.Options).CopyTo(row,custom);
        // The original item's quest marker is bit 0 here. A quest material
        // mounted on a different item uses bit 7 of the same byte.
        if (fusion.Source?.PurifiedSoul==true) row[origin]|=0x80;
        row[flag]|=4;
        BitConverter.GetBytes(fusion.Item).CopyTo(row,link);
    }
}
