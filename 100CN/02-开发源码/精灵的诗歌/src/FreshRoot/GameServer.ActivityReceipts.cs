#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;

namespace FreshRoot;

public sealed partial class GameServer
{
    // N488 (38.9.12.0, 030762E0). Case 2 writes the system line, case 3
    // queues the short message. Both read U32 byte length and national text.
    // Use the recipient's own stream, never broadcast an individual receipt.
    private Task ActivityTextAsync(Stream stream,GameSession s,string text,bool shortNotice=false)
    {
        var body=new List<byte>{shortNotice ? (byte)3 : (byte)2};
        PutDStr(body,text,1000);
        return SendAsync(stream,s,0,488,body.ToArray(),shortNotice?"activity-summary488":"activity-detail488");
    }

    private async Task ActivityFeedbackAsync(Stream stream,GameSession s,string text)
    {
        await ActivityTextAsync(stream,s,text);
        await ActivityTextAsync(stream,s,text,shortNotice:true);
    }

    // 容器和格子按实际落位显示。叠加到快捷栏时，不能告诉玩家只去消耗品栏查找。
    private static string RewardTab(int slot) => slot switch
    {
        1 => "复活币",
        >=3 and <=8 => "快捷栏",
        >=9 and <=64 => "装备栏",
        >=65 and <=120 => "消耗品栏",
        >=121 and <=176 => "材料栏",
        >=177 and <=232 => "任务栏",
        >=233 and <=288 => "副职业栏",
        >=289 and <=344 => "徽章栏",
        >=363 and <=368 => "小晶块仓库",
        _ => "背包"
    };

    private async Task PublishBagReceiptAsync(Stream stream,GameSession s,string source,CharRow before,
        CharRow saved,Func<int,string> itemName)
    {
        var old=CharStore.GetInventory(before).ToDictionary(i=>i.Slot);
        var lines=CharStore.GetInventory(saved)
            .Select(i=>(i.Slot,i.ItemId,Added:i.Count-(old.TryGetValue(i.Slot,out var prev) &&
                prev.ItemId==i.ItemId ? prev.Count : 0)))
            .Where(i=>i.Added>0)
            .GroupBy(i=>(Tab:RewardTab(i.Slot),i.ItemId))
            .Select(g=>(g.Key.Tab,Name:itemName((int)g.Key.ItemId),Amount:g.Sum(i=>i.Added))).ToArray();
        if (lines.Length==0) return;
        if (lines.Length==1)
        {
            var entry=lines[0];
            await ActivityFeedbackAsync(stream,s,$"{source} · {entry.Name} ×{entry.Amount} 已放入{entry.Tab}");
            return;
        }
        foreach (var group in lines.GroupBy(i=>i.Tab))
        {
            string prefix=$"{source} · 已放入{group.Key}  ";
            string line=prefix;
            foreach (var entry in group)
            {
                string item=$"{entry.Name} ×{entry.Amount}";
                if (line.Length>prefix.Length && line.Length+item.Length>52)
                {
                    await ActivityTextAsync(stream,s,line);
                    line=prefix;
                }
                line+=(line.Length==prefix.Length ? "" : "、")+item;
            }
            if (line.Length>prefix.Length) await ActivityTextAsync(stream,s,line);
        }
        string places=string.Join("、",lines.Select(i=>i.Tab).Distinct());
        await ActivityTextAsync(stream,s,$"{source} · 共 {lines.Sum(i=>i.Amount)} 件已放入{places}，明细见消息栏",true);
    }

    // 本版 chn_battlepass.etc 等级表和满级礼盒。名称来自原表及原版物品索引。
    private static string PassItemName(int item) => item switch
    {
        15 => "装备品级调整箱",
        21 => "装扮合成器",
        899 => "黄金装扮合成器",
        2660452 => "装扮属性调整箱 (稀有)",
        2660671 => "闪亮的雷米援助",
        2660834 => "装扮属性调整箱 (高级)",
        490700411 => "光环幻化栏扩展券",
        490703887 => "宠物幻化栏扩展券",
        490703929 => "雷米的祝福",
        490703931 => "魔界潜力释放秘药",
        490704046 => "巨匠装扮合成器",
        490704427 => "林纳斯的秘传模具",
        490704493 => "装扮预设橱窗扩展券",
        490706388 => "次元玄晶",
        490706389 => "次元玄晶碎片",
        490706390 => "完美装扮合成器 (星海鸿宇天绫)",
        490706394 => "玲珑徽章升级券",
        490710279 => "复活币（打开后到账）",
        490710280 => "宠物饲料礼袋 (20个)",
        490710281 => "裂缝注视者通行证",
        490710283 => "王者契约礼包 (1天)",
        490710284 => "王者契约礼包 (7天)",
        490710285 => "物品栏扩展券 (1阶段)",
        490710286 => "银质金库扩展券",
        490710287 => "黄金金库扩展券",
        490710290 => "高级材料礼盒",
        490710291 => "稀有守护珠神秘礼盒",
        490710293 => "神器守护珠神秘礼盒",
        490710294 => "神器守护珠自选礼盒",
        490710295 => "便携式锻造炉",
        490710296 => "一次性材质转换器",
        490710297 => "一次性继承装置",
        490710298 => "凯丽的强化器",
        490710299 => "一次性增幅器",
        490710300 => "异界气息净化书",
        490710301 => "异界气息清除卷轴",
        490710302 => "变异的扭转书",
        490710303 => "+7 装备增幅券",
        490710304 => "+10 装备增幅券",
        490710305 => "+10 装备强化券",
        490710306 => "远古的黄金增幅书",
        490710307 => "劣化的徽章碎片礼盒 (10个)",
        490710308 => "闪耀的徽章自选礼盒",
        490710309 => "华丽的徽章神秘礼盒",
        490710310 => "灿烂的徽章神秘礼盒",
        490710311 => "玲珑徽章神秘礼盒",
        490710312 => "华丽的徽章自选礼盒",
        490710313 => "灿烂的徽章自选礼盒",
        490710314 => "玲珑徽章自选礼盒",
        490710315 => "装备强化保护券",
        490710316 => "装备增幅保护券",
        490710317 => "传说勋章自选礼盒",
        490710318 => "耀银品级调整箱",
        490710319 => "绝望矿石礼盒 (200个)",
        490710320 => "[本职业]神秘的符文原石",
        490710321 => "[本职业]稀有符文原石",
        490710322 => "[本职业]光芒圣痕护石神秘礼盒 (稀有~神器)",
        490710323 => "[本职业]光芒圣痕神器护石神秘礼盒",
        490710324 => "魔界大战神器护石自选礼盒",
        490710325 => "黑夜残息礼盒 (20个)",
        490710326 => "绝版装扮礼盒神秘袖珍罐",
        490710327 => "绝版装扮套装自选礼盒",
        490710334 => "绝版稀有装扮礼盒神秘袖珍罐",
        490710335 => "稀有装扮1部位自选礼盒",
        490710349 => "光翼天使神器装扮1部位自选礼盒",
        490710350 => "稀有克隆装扮升级券",
        490710351 => "[探险记]惊喜礼盒",
        490710353 => "阿拉德探险记第8季宠物礼盒",
        490710354 => "阿拉德探险记第8季装扮套装礼盒",
        490710355 => "阿拉德探险记第8季称号礼盒",
        490710356 => "普利昂追击药水 (5次)",
        490710357 => "阿拉德探险记第8季武器装扮礼盒",
        490710358 => "2019新春宠物自选礼盒",
        490710359 => "2019新春宠物装备自选礼盒",
        490710360 => "2019金秋光环自选礼盒",
        490710361 => "纯净的黄金增幅书",
        490710362 => "纯净的增幅书",
        _ => $"物品 {item}"
    };
}
