using System.Globalization;
using System.Text;

internal sealed partial class ModManager
{
    // Id 仍是清单、图包和事务的身份。界面标题另作文件夹名，旧清单没有此字段时按原目录读。
    private static string RepairTitle(string key)=>key switch
    {
        "143" => "袖珍罐碎片不要扔",
        "313" => "累积在线得好礼",
        "320" => "合金战士初上阵",
        "389" => "阿拉德流浪之旅",
        "427" => "奇迹缝纫机",
        "601" => "像素勇士大创造",
        "615" => "土罐的特别袖珍罐商店",
        "2107" => "升级加速作战与刃影之歌",
        "2208" => "累计签到",
        "2347" => "消暑果汁机",
        "2365" => "骑士大竞猜",
        "2370" => "赛丽亚的花篮",
        "2403" => "黄金之沙祈愿",
        "2520" => "阿拉德探险记",
        "2557" => "飞空艇传说",
        "2631" => "魂·异界",
        "2636" => "土罐的笔记本",
        "2637" => "萌萌熊猫对对胖",
        "2646" => "圣域降临",
        "4171" => "命运抉择Ⅱ",
        "4180" => "精灵战歌",
        "4181" => "精灵宝戒",
        "4182" => "精灵传说与世界树",
        "4188" => "精灵之森大冒险",
        "143-10003" => "美罐与村庄联合入口",
        "broken-jar-info-v1" => "袖珍罐活动信息按钮",
        "collectbox-item-text-v1" => "收集箱物品文字",
        "create-class-video-v1" => "创角职业演示视频",
        "elf-jewel-enchant-v1" => "精灵宝戒附魔属性",
        "elf-resolve" => "精灵活动道具",
        "elf-town-return-v1" => "精灵村回城",
        "event-item-text-v1" => "活动道具文字",
        "gathering-solo-v1" => "魔界集结地单人入场",
        "inventory-preset-v1" => "装扮预设窗口",
        "jewel-crow-effect-v1" => "黑鸦之境追随者效果",
        "jewel-crow-monster-v1" => "黑鸦之境追随者怪物",
        "quest-text-v1" => "任务文字",
        "ruby-chests-v1" => "红玉的诅咒宝箱",
        "sanctuary-box-490026540-v1" => "圣域礼盒",
        "skill-tp-text-v1" => "职业强化技能说明",
        "skin-reference-v1" => "皮肤资源引用",
        "palace-story-3188-v1" => "城主宫殿剧情入口",
        "special-party-solo-v1" => "特殊地下城单人入场",
        "wide-seria-v1" => "赛丽亚房间宽屏",
        "anniv-seal" => "周年庆印章",
        "danjin-coin" => "土罐硬币",
        "dark-world" => "冥域时空",
        "destiny-guidance" => "命运抉择引导",
        "forest-festival" => "精灵之森庆典",
        "jewel-watcher-room-v1" => "裂缝注视者房间",
        "joust-lancelot" => "骑士大竞猜兰斯洛特",
        "juice-2018" => "果汁机活动道具",
        "neo-supplies" => "三觉补给",
        "reward-reset" => "奖励重置道具",
        _ => "内置修复-"+key
    };

    private static string TitleFor(ModPack pack)
    {
        if(pack.RepairKey is {} key)return RepairTitle(key);
        var text=new StringBuilder();
        foreach(var c in pack.Name.Normalize().EnumerateRunes())
        {
            if(text.Length+c.Utf16SequenceLength>48)break;
            if(Rune.GetUnicodeCategory(c) is UnicodeCategory.Control or UnicodeCategory.Format ||
                (c.IsAscii && "<>:\"/\\|?*~".Contains((char)c.Value)))text.Append('_');
            else text.Append(c.ToString());
        }
        string title=text.ToString().Trim().Trim('.',' ');
        if(title.Length==0)return "未命名作品";
        string device=title.Split('.')[0].TrimEnd().ToUpperInvariant();
        if(device is "CON" or "PRN" or "AUX" or "NUL" or "CONIN$" or "CONOUT$" or "CLOCK$" ||
           (device.Length==4 && (device.StartsWith("LPT") || device.StartsWith("COM")) && "0123456789¹²³".Contains(device[3])) ||
           Guid.TryParseExact(title,"N",out _))title="作品-"+title;
        return title;
    }

    private static string Variant(string title,int number) =>
        number==1?title:title+"（"+number.ToString(CultureInfo.InvariantCulture)+"）";

    private static string CopyName(ModPack pack)=>pack.FolderName??pack.Id;

    // 只接受由作品名派生的单级名称；目录字段不会从作者 pack.json 反序列化。
    private static bool ValidCopyName(ModPack pack)
    {
        if(pack.FolderName is not {} name)return true;
        if(string.IsNullOrWhiteSpace(pack.Name) || pack.Name.Length>255 ||
           (pack.RepairKey!=null && !ValidRepairKey(pack.RepairKey)))return false;
        string title=TitleFor(pack);
        if(name==title)return true;
        return name.Length>title.Length+2 && name.StartsWith(title+"（",StringComparison.Ordinal) && name.EndsWith('）') &&
            int.TryParse(name.AsSpan(title.Length+1,name.Length-title.Length-2),NumberStyles.None,CultureInfo.InvariantCulture,out int n) &&
            n>=2 && name==Variant(title,n);
    }

    private ModPack StoreImport(ModPack pack,string staged,HashSet<string> occupied)
    {
        string title=TitleFor(pack);
        for(int i=1;i<100000;i++)
        {
            string name=Variant(title,i);
            if(occupied.Contains(name))continue;
            string dest=Path.Combine(Folder,name);
            if(Path.Exists(dest))continue;
            ModImport.CheckParents(dest);
            Directory.Move(staged,dest);
            occupied.Add(name);
            return pack with {FolderName=name};
        }
        throw new IOException("作品同名目录过多，请换一个作品名。");
    }

    // 切换活动组合可能产生同一项修复的不同内容。复用有相同内容的副本，保留其它版本。
    private ModPack StoreRepair(ModPack pack,string staged)
    {
        string title=TitleFor(pack);
        for(int i=1;i<100000;i++)
        {
            string name=Variant(title,i);
            string dest=Path.Combine(RepairFolder,name);
            ModImport.CheckParents(dest);
            var named=pack with {FolderName=name};
            if(!Path.Exists(dest)){Directory.Move(staged,dest);return named;}
            if(Directory.Exists(dest) && pack.Files.All(f=>File.Exists(Source(named,f)) && Hash(Source(named,f))==f.Hash))
                return named;
        }
        throw new IOException("内置修复同名目录过多，已保留当前组合。");
    }
}
