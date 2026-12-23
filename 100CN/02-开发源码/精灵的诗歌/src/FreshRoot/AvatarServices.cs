#nullable enable
namespace FreshRoot;

// 分解只核材料本身。合成器的可选成品、稀有轮换、升级券和克隆表各自保留。
internal static partial class AvatarServices
{
    private const int Width=6;
    private static int Find(int job,long id,out int part,out bool dye)
    {
        part=-1;
        dye=false;
        if (job is <0 or >=16 || id is <=0 or >int.MaxValue) return 0;
        var values=Ranges;
        int left=0,right=values.Length/Width-1;
        while (left<=right)
        {
            int mid=(left+right)/2, pos=mid*Width;
            if (id<values[pos]) right=mid-1;
            else if (id>values[pos+1]) left=mid+1;
            else
            {
                part=values[pos+3];
                if ((values[pos+2]&(1<<job))==0 || GiftCatalog.AvatarSlot(id)!=part) return 0;
                dye=values[pos+5]==1;
                return values[pos+4];
            }
        }
        return 0;
    }

    internal static int DisjointGrade(CharRow row,long id,int ability)
    {
        int grade=Find(row.Job,id,out _,out _);
        if (grade!=0) return grade;
        // 已启用的典藏礼盒中，八部位稀有款按实装品级取分。停用、独立部位和神器不沿用。
        if (GiftCatalog.CollectionGrade(id)==3 && GiftCatalog.AvatarSlot(id) is >=0 and <=7 &&
            ModCatalog.Data.Avatars.TryGetValue(id,out var entry) &&
            AvatarOptionRules.MatchesJob(row.Job,entry.Jobs) && AvatarOptionRules.CanWear(row,id,ability))
            return 3;
        return 0;
    }

    internal static AvatarCraftCatalog.Entry? Material(int job,long id)
    {
        int grade=Find(job,id,out int part,out _);
        if (grade is not (1 or 2)) return null;
        return new AvatarCraftCatalog.Entry(AvatarCraftCatalog.Names[part],grade,1<<job,part,true,0);
    }

    internal static bool CanDye(int job,long id,bool rare)
    {
        int grade=Find(job,id,out _,out bool dye);
        return dye && (rare ? grade==3 : grade is 1 or 2);
    }

    internal static int Adjustment(int job,long id,int option,out bool allowed)
    {
        allowed=false;
        int grade=Find(job,id,out _,out _);
        if (grade==0) return 0;
        var ranges=AdjustmentRanges;
        int left=0,right=ranges.Length/3-1;
        while (left<=right)
        {
            int mid=(left+right)/2,pos=mid*3;
            if (id<ranges[pos]) right=mid-1;
            else if (id>ranges[pos+1]) left=mid+1;
            else
            {
                var data=AdjustmentValues;
                int offset=ranges[pos+2],limit=offset+data[offset];
                for (int i=offset+1;i<=limit;i++)
                {
                    int value=data[i];
                    if ((value&255)!=option) continue;
                    allowed=((value>>8)&(1<<job))!=0;
                    break;
                }
                return grade;
            }
        }
        return 0;
    }
}
