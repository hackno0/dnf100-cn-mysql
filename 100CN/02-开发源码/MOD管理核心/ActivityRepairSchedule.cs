using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

internal sealed partial class ModManager
{
    private sealed record RepairEvent03(ushort Id, bool Enabled);
    private sealed record RepairCalendar03(bool MasterEnabled, RepairEvent03[]? Events);
    private static readonly UTF8Encoding ScriptUtf803=new(false,true);

    // 仅处理内置模板副本。GM 开关控制入口，无需每次启动续期。
    partial void ConfigureActivityRepairs(Dictionary<string,byte[]> files,ref bool includeJewel)
    {
        string file=Path.Combine(serviceDir,"state","activities.json");
        if (!File.Exists(file)) return;
        RepairCalendar03? calendar;
        try
        {
            calendar=JsonSerializer.Deserialize<RepairCalendar03>(File.ReadAllBytes(file),
                new JsonSerializerOptions { PropertyNameCaseInsensitive=true });
        }
        catch (FileNotFoundException) { return; }
        catch (DirectoryNotFoundException) { return; }
        if (calendar?.Events is not {} entries) return;
        // 沿用旧配置缺少黄金之沙时的独立开关，原配置不补写。
        bool Enabled(ushort id)=>calendar.MasterEnabled && (entries.Any(e=>e.Id==id && e.Enabled) ||
            id==2403 && entries.Length<256 && !entries.Any(e=>e.Id==2403));

        // 原始资源仍在本版 PVF。仅补停用后从登记表中移走的四组编号。
        if (Enabled(2631))
        {
            foreach (string name in new[]{"town","quest","map","dungeon"})
            {
                string path="2631/merge/list/"+name+".lst";
                if (!files.TryGetValue("_variants/"+path,out var rows))
                    throw new InvalidDataException("魂·异界缺少原版登记表。"+name);
                files.Add(path,rows);
            }
        }

        // 合并同一件物品时只保留一份脚本，各活动独立的文字行仍按各自清单合入。
        foreach (string folder in new[]{"143","2637","2646","427","2520","601","313","2347","2365",
            "joust-lancelot","4171","destiny-guidance","2370","2208","2557","anniv-seal",
            "389","615","2636","danjin-coin","4180","4181","4182","4188","forest-festival","reward-reset","dark-world",
            "neo-supplies"})
        {
            // 魂异界旧时限即使活动关闭也不恢复，避免已取得的物品被旧日期删除。
            // 2631 的入口、四份表、使用与兑换分别由 GM 开关控制。
            if(folder=="dark-world" && !Enabled(2552))continue;
            string prefix="_variants/"+folder+"/";
            foreach (string key in files.Keys.Where(k=>k.StartsWith(prefix,StringComparison.Ordinal)).ToArray())
            {
                var part=key[prefix.Length..];
                if (!part.StartsWith("pvf/",StringComparison.Ordinal) && part!="merge/string/stackable.chn.str")
                    continue;
                string owner=part.StartsWith("pvf/",StringComparison.Ordinal)
                    ? folder switch {"anniv-seal"=>"2208","danjin-coin"=>"389",_=>folder} : folder;
                files.Add(owner+"/"+part,AllDayAsset03(part,files[key]));
            }
        }
        foreach (string key in files.Keys.Where(k=>k.StartsWith("2107/pvf/",StringComparison.Ordinal) ||
            k.StartsWith("320/pvf/",StringComparison.Ordinal)).ToArray())
            if (key.EndsWith(".evt",StringComparison.Ordinal) || key.EndsWith(".stk",StringComparison.Ordinal))
                files[key]=AllDayAsset03(key,files[key]);

        // 2347 只保留已存的果汁机开关。保留既有物品和 322 玩法，泡点由 313 原窗独立处理。
        bool addJuice=Enabled(2347) && !Enabled(322);
        if (addJuice)
        {
            const string root="_variants/juice-2018/pvf/";
            foreach (string part in new[]{"event/juicemakeevent.evt","npc/event_npc_juice.npc",
                "ui/event/20170615_juice/20200528/machine.xui"})
            {
                if (!files.TryGetValue(root+part,out var bytes))
                    throw new InvalidDataException("消暑果汁机缺少配套资料。"+part);
                files.Add("2347/pvf/"+part,AllDayAsset03(part,bytes));
            }
        }

        includeJewel=Enabled(4181);
        // 原版裂缝、终末的基础乱入和追击药水也使用这些位置，不依赖精灵宝戒开关。
        {
            // 位置本身不生成怪物，服务端按该次正式入场决定是否使用。
            foreach(int room in new[]{100003443,100003444,100003445,100003452,100003473,100003503})
            {
                var target=JewelWatcher+"/pvf/contents/2021/thewatcherofcrack/map/"+
                    room.ToString(CultureInfo.InvariantCulture)+".map";
                if(!files.TryGetValue("_variants/"+target,out var layout))
                    throw new InvalidDataException("裂缝或终末缺少乱入位置资料。"+room);
                files.Add(target,layout);
            }
        }
        // 按已保存的活动组合追加 NPC。原地图的角色代码在前，坐标跟在同一条记录中。
        // 不改既有坐标。后面的美罐双开处理仍以这份已补入口的地图为基础。
        const string gate03="320/pvf/map/common/(r)gate_seria.map";
        if (calendar.MasterEnabled && files.TryGetValue(gate03,out var gateBytes03))
        {
            string gateText=ScriptUtf803.GetString(gateBytes03);
            string nl=gateText.Contains("\r\n",StringComparison.Ordinal)?"\r\n":"\n";
            int opening=gateText.IndexOf("[NPC]",StringComparison.Ordinal);
            int closing=gateText.IndexOf("[/NPC]",StringComparison.Ordinal);
            if (opening<0 || closing<=opening) throw new InvalidDataException("赛丽亚旅馆缺少 NPC 段。");
            var additions=new StringBuilder();
            void Merchant(ushort id,int npc,int x,int y,string facing)
            {
                if (!Enabled(id)) return;
                string code=npc.ToString(CultureInfo.InvariantCulture);
                if (gateText[opening..closing].Contains(code+"\t",StringComparison.Ordinal)) return;
                additions.Append(code).Append("\t`[").Append(facing).Append("]`").Append(nl)
                    .Append(x.ToString(CultureInfo.InvariantCulture)).Append('\t')
                    .Append(y.ToString(CultureInfo.InvariantCulture)).Append("\t0\t").Append(nl);
            }
            if (addJuice) Merchant(2347,3121,444,313,"right");
            Merchant(2403,20472,538,340,"left");
            Merchant(601,400001218,330,313,"right");
            Merchant(2365,20325,702,312,"left");
            // 旅馆和船中的鲁特都按本版 [itemshop open condition] 选择当前次元等级对应的 NPC。
            foreach (int captain in new[]{400001346,400001398,400001399,400001400,400001401})
                Merchant(2631,captain,814,246,"left");
            // event_info.evt 的 open npc shop city 按 0、7、8 城替换同一位莎窦麦。
            Merchant(2557,400001263,655,182,"left");
            Merchant(2557,400001262,655,182,"left");
            Merchant(2557,400001249,655,182,"left");
            if (additions.Length>0)
                files[gate03]=ScriptUtf803.GetBytes(gateText.Insert(closing,additions.ToString()));
        }

        if (!Enabled(143) || !Enabled(10003)) return;
        const string map="320/pvf/map/common/(r)gate_seria.map";
        const string both="_variants/143-10003/pvf/map/common/(r)gate_seria.map";
        if (!files.TryGetValue(map,out var baseline) || !files.TryGetValue(both,out var variant))
            throw new InvalidDataException("缺少赛丽亚旅馆双入口内置地图。");
        // 仅更改美罐这一行的横坐标，保留合金战士等其他内置修复。原位和变体不能交叉回写。
        var original=ScriptUtf803.GetString(baseline);
        var alternate=ScriptUtf803.GetString(variant);
        const string separator="\t`[right]`";
        const string tail="\t300\t0\t500000172";
        string pre="100001455"+separator+(original.Contains("\r\n",StringComparison.Ordinal)?"\r\n":"\n");
        string joined=pre+"620"+tail, separated=pre+"500"+tail;
        if (!original.Contains(joined,StringComparison.Ordinal) ||
            !alternate.Replace("\r\n","\n").Contains(separated.Replace("\r\n","\n"),StringComparison.Ordinal))
            throw new InvalidDataException("旅馆入口位置已变更，请重新核对美罐与精灵村的位置。");
        files[map]=ScriptUtf803.GetBytes(original.Replace(joined,separated,StringComparison.Ordinal));
    }

    // 只去掉活动绝对日期。保留拆封后的相对天数、周重置、兑换次数和单局时长。
    private static byte[] AllDayAsset03(string part,byte[] original)
    {
        const string timestamp=@"20\d{2}-\d{2}-\d{2} \d{2}:\d{2}:\d{2}";
        const string until="2038-01-19 11:14:07";
        string script;
        if (part.EndsWith(".stk",StringComparison.Ordinal))
        {
            script=Regex.Replace(ScriptUtf803.GetString(original),
                @"(?m)^[ \t]*\[(?:expiration date|usable datetime|usable period)\][ \t]*\r?\n[ \t]*\u0060"+
                timestamp+@"\u0060[ \t]*(?:\r?\n|$)","");
            // 选角背景有独立动作字段，需与 N 包的 int.MaxValue 一致。
            if (part.EndsWith("/chn_490023515.stk",StringComparison.Ordinal))
                script=script.Replace("2022-03-17 06:00:00",until,StringComparison.Ordinal);
        }
        else if (part.EndsWith(".evt",StringComparison.Ordinal))
        {
            // UI 要求活动起止成对存在。这里填可表示的显示范围，服务端不据此开关。
            script=Regex.Replace(ScriptUtf803.GetString(original),
                @"(?m)^([ \t]*\u0060)"+timestamp+@"(\u0060[ \t]*\r?\n[ \t]*\u0060)"+timestamp+@"(\u0060[ \t]*\r?$)",
                m=>m.Groups[1].Value+"2000-01-01 06:00:00"+m.Groups[2].Value+until+m.Groups[3].Value);
        }
        else if (part=="merge/string/stackable.chn.str")
        {
            const string date=@"20\d{2}年\d{1,2}月\d{1,2}日(?:凌晨6点)?";
            script=Regex.Replace(ScriptUtf803.GetString(original),@"将于"+date+"删除","不随活动结束删除");
            script=Regex.Replace(script,@"可以使用至"+date,"可在活动开启时使用");
        }
        else return original;
        return ScriptUtf803.GetBytes(script);
    }
}
