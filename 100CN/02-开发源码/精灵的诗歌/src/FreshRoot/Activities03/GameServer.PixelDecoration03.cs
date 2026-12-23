#nullable enable
using System.IO;
using System.Linq;
using System.Threading.Tasks;

namespace FreshRoot;

public sealed partial class GameServer
{
    // 20015～20031 为建造菜单编号。objectScript.lst 给每种摆件分配不同的实例号。
    // 20016 是平整土路的工具，不能把它的数据当作 22800～23099 的圆木墩。
    private sealed record Decoration03(int Menu,int Width,int Height,int First,int Last,
        int Gold,int Material,int Count,int Hall);
    private static readonly Decoration03[] Decorations03=
    [
        new(20015,1,1,23100,23399,500,0,0,1),
        new(20017,1,1,21600,21899,500,0,0,5),
        new(20018,1,1,22800,23099,3000,0,1,7),
        new(20019,1,1,22500,22799,10000,2,1,12),
        new(20020,1,1,23400,23699,5000,1,1,10),
        new(20021,3,3,21900,22199,20000,3,1,14),
        new(20022,4,2,23700,23999,30000,3,2,15),
        new(20023,1,1,21300,21599,3000,0,1,7),
        new(20024,2,2,22200,22499,5000,1,1,10),
        new(20025,2,2,21000,21299,5000,1,1,10),
        new(20026,1,1,24000,24299,750,0,0,5),
        new(20027,1,1,24300,24599,750,0,0,5),
        new(20028,1,1,24600,24899,3000,0,1,7),
        new(20029,1,1,24900,25199,3000,0,1,7),
        new(20030,1,1,25200,25499,10000,2,1,12),
        new(20031,1,1,25500,25799,10000,2,1,12)
    ];

    private static Decoration03? PixelDecoration03(int id) =>
        id is >=21000 and <=25799 ? Decorations03.FirstOrDefault(d=>id>=d.First && id<=d.Last) : null;

    // Homes、角色开放条件和原窗用 objectScript.lst 左列。数值表按 .evt
    // 文件名前缀登记。只在查数值时转换，不改玩家建造号和坐标。
    private static int PixelBuildingScript03(int id) => id switch
    {
        20004=>20013, // 卡妮娜
        20005=>20008, // 林纳斯
        20006=>20004, // 公会事务所
        20007=>20006, // 吉娜
        20008=>20007, // 达芙妮
        20011=>20012, // 莎兰
        20012=>20011, // 炼金术商店
        20013=>20005, // 土罐
        _=>id
    };

    private static FestivalRules.PixelHouse? PixelStructure03(int id) =>
        PixelDecoration03(id) is {} d ? new(id,1,d.Width,d.Height,0,0,0) :
            FestivalRules.Houses.SingleOrDefault(h=>h.Id==PixelBuildingScript03(id));

    // map_main.evt 的 52×40 地图中，只有 object/tile 的 sub type 0 可建造。
    // 前三行避开十字街北段，后八行避开原有两条通路。锁区另按实际建筑判定。
    private static bool PixelGround03(int x,int y,int w,int h)
    {
        if (w<=0 || h<=0 || x<7 || y<9 || x>32-w || y>21-h) return false;
        bool Contains(int column) => x<=column && column<x+w;
        if (y<12) return y+h<=12 && !Contains(19);
        return y>=13 && !Contains(13) && !Contains(24);
    }

    private Task<bool> RemoveDecoration03Async(Stream stream,GameSession s,long revision,
        int id,int tool,int x,int y) =>
        InPixelTownAsync(stream,s,revision,(town,log,day)=>
        {
            var spec=PixelDecoration03(id);
            var target=town.Homes.FirstOrDefault(h=>h.Id==id);
            if (spec==null || target==null) return null;
            if (spec.Menu==20015)
            {
                if (tool!=20016 || target.X!=x || target.Y!=y) return null;
            }
            else if (tool!=0 || x!=0 || y!=0) return null;
            // 只移除命中的实例。不影响其他同款摆件、主建筑、角色解锁或已寄奖励。
            return new(town with {Homes=town.Homes.Where(h=>h.Id!=id).ToArray()},log,[]);
        });
}
