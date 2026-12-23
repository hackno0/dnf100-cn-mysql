#nullable enable
using System;

namespace FreshRoot;

// Profile shared by the local account. Byte L-1 is the claim flag for level L.
// An older save with no expedition has the initial unlocked level, never a paid reward.
internal sealed record AeternaProgress(int Level=1, int Experience=0, byte[]? Claimed=null,
    AeternaDaily? Daily=null,AeternaWorkshop? Workshop=null,AeternaCollection? Book=null)
{
    internal bool Valid => Level is >=1 and <= AeternaCN.MaxLevel &&
        Experience>=0 && (Level==AeternaCN.MaxLevel ? Experience==0 : Experience<AeternaCN.Required[Level+1]) &&
        (Claimed==null || Claimed.Length==100);

    internal bool Taken(int level) => Claimed!=null && Claimed[level-1]!=0;

    internal AeternaProgress WithClaim(int level)
    {
        var flags=Claimed==null ? new byte[100] : (byte[])Claimed.Clone();
        flags[level-1]=1;
        return this with {Claimed=flags};
    }

    internal AeternaProgress Gain(int amount)
    {
        if(amount<=0 || !Valid || Level>=AeternaCN.MaxLevel) return this;
        int level=Level;
        long remainder=(long)Experience+amount;
        while(level<AeternaCN.MaxLevel && remainder>=AeternaCN.Required[level+1])
            remainder-=AeternaCN.Required[++level];
        return this with {Level=level, Experience=level==AeternaCN.MaxLevel?0:(int)remainder};
    }

    internal byte[] Profile()
    {
        var result=new byte[105];
        result[0]=(byte)Level;
        BitConverter.GetBytes(Experience).CopyTo(result,1);
        Claimed?.CopyTo(result,5);
        return result;
    }
}

internal static partial class AeternaCN
{
    internal const int MaxLevel=99;
    internal const byte Channel=75;
    internal const int GuardianGold=490019298;
    // ilrustrea_world.etc. 54 is a low-level Golden Plains area.
    internal static int AreaLevel(uint area) => area switch
    {
        <=14 or 54 => 1,
        <=25 => 15,
        <=38 => 25,
        <=53 => 35,
        _ => int.MaxValue
    };
    internal static bool Supply(long id) => id is >=490019558 and <=490019568 or
        490019636 or 490019637 or 490708176 or 490019641 or >=490019759 and <=490019762 or 490019767 or 490019768 or
        >=490019783 and <=490019786 or >=490019630 and <=490019634 or 490019967 or 490019980 or
        >=490020111 and <=490020117 or >=490020245 and <=490020251 ||
        OutfitBox(id) || TalinMedicine(id);

    internal static int Capsule(long id) => id switch
    {
        490019636 => 25000,
        490019637 => 65000,
        490708176 => 5000000,
        490019759 => 4000,
        490019760 => 10000,
        _ => 0
    };

    internal static string ItemName(int item) => item switch
    {
        490019283 => "库尔克拉的珠子",
        490019284 => "阿格纳特的盔甲",
        490019285 => "萨克沙的矛",
        490019286 => "兰杜斯的角",
        490019287 => "阿莫西斯塔斯的心脏",
        490019288 => "奎因碧的法杖",
        490019289 => "凯德拉赫的吐息",
        490019637 => "探险等级经验胶囊 (65,000)",
        490708176 => "探险等级经验胶囊 (5,000,000)",
        490020245 => "库尔克拉表情",
        490020246 => "阿格纳特-C表情",
        490020247 => "萨克沙表情",
        490020248 => "兰杜斯表情",
        490020249 => "阿莫西斯塔斯表情",
        490020250 => "奎因碧表情",
        490020251 => "凯德拉赫表情",
        490019639 => "凯德拉赫装扮套装礼盒",
        490019649 => "奎因碧装扮套装礼盒",
        490019650 => "阿莫西斯塔斯装扮套装礼盒",
        490019651 => "兰杜斯装扮套装礼盒",
        490019652 => "萨克沙装扮套装礼盒",
        490019653 => "阿格纳特装扮套装礼盒",
        490019654 => "库尔克拉装扮套装礼盒",
        490019763 => "回避率增加药水",
        490019764 => "命中率增加药水",
        490019765 => "物理防御力增加药水",
        490019766 => "魔法防御力增加药水",
        490019769 => "速度药水",
        490019772 => "施勒格尔的闪耀之手",
        _ => Name(item)
    };
}
