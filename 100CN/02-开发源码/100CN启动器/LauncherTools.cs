using System.Text.Json;
using System.Text;

internal sealed partial class GameRuntime
{
    internal string ShortcutFile=>Path.Combine(client,"100Plugins","us100_hotkeys.ini");
    internal string WorkspaceRoot=>Path.GetDirectoryName(Path.GetDirectoryName(oldService)!)!;
}

internal sealed partial class LauncherWindow
{
    private sealed record Finding(string name,string status,string text);
    private sealed record LocalReport(string stamp,string version,string time,bool deep,Finding[] rows);
    private LocalReport? lastReport;
    private bool inspecting;

    private LocalReport InspectLaunch(bool deep,string web,GameState current)
    {
        var rows=new List<Finding>();
        void Row(string name,string text,string status="通过")=>rows.Add(new(name,status,text));
        Row("运行环境",$".NET Desktop {Environment.Version} · WebView2 {web}");
        foreach(var group in PortableCheck.Requirements(game.WorkspaceRoot))
        {
            var missing=new List<string>();
            foreach(var name in group.Files)
            {
                // 只记录内置清单中的相对名称。异常和绝对路径不进入导出的诊断。
                try
                {
                    string path=Path.Combine(group.Directory,name);
                    ModImport.CheckParents(path);
                    if(new FileInfo(path).Length>0)continue;
                }
                catch(Exception e) when (e is IOException or UnauthorizedAccessException or InvalidDataException or InvalidOperationException) {}
                missing.Add(name);
            }
            if(missing.Count==0) Row(group.Name,$"{group.Files.Length} 个关键文件齐全");
            else Row(group.Name,"缺失、为空或不可读，需核对同版文件 "+string.Join("、",missing),"异常");
        }
        string phase=current.Phase switch {
            "offline"=>"本机服务未启动","ready"=>"本机服务已就绪","stopping"=>"本机服务正在退出",
            "pending"=>"本机服务启动中","legacy"=>"旧服务正在运行",_=>"无法确认服务状态"
        };
        Row("运行状态",phase+(current.Playing?" · 游戏运行中":current.Grace>0?" · 正在退出游戏":" · 游戏未运行"),
            current.Phase is "unknown" or "legacy"?"注意":"状态");
        try
        {
            var wide=WideScreenPreference.Read(game.WideScreenFile);
            var keys=ShortcutPreferences.Load(game.ShortcutFile);
            Row("游戏设置",(wide.Valid?(wide.Enabled?"真宽屏开启":"真宽屏关闭"):"真宽屏配置异常")+
                (keys.Revision=="default"?" · 快捷助手使用默认键位":" · 快捷助手配置可读"),wide.Valid?"通过":"注意");
        }
        catch(Exception){Row("游戏设置","请核对真宽屏、快捷助手和按键配置，已保留原文件。","注意");}
        if(game.Mods.HasPending)
            Row("MOD 资源","上次应用中断，请到 MOD 管理恢复。","异常");
        else
        {
            try
            {
                var summary=game.Mods.InspectDeployment(deep);
                Row("MOD 清单",$"{summary.Repairs} 组内置修复 · {summary.Active} 件已启用 · {summary.Changes} 项待应用");
                if(deep)Row("已装资源","合包、已登记的外观资源和作品规则与记录一致");
            }
            catch(Exception)
            {
                Row("MOD 资源",deep?"资源或清单核对失败。请检查合包和已应用的作品。":"清单读取失败，请到 MOD 管理检查。","异常");
            }
        }
        return new(Guid.NewGuid().ToString("N"),DisplayVersion,
            DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss"),deep,rows.OrderBy(r=>r.status switch{"异常"=>0,"注意"=>1,_=>2}).ToArray());
    }

    private string SaveReport(LocalReport report)
    {
        // 固定目录和白名单字段，不接受页面发送的文件名、日志文本或路径。
        string folder=Path.Combine(game.Logs,"启动诊断");
        ModImport.CheckParents(folder);
        Directory.CreateDirectory(folder);
        string path=Path.Combine(folder,$"诊断-{DateTime.Now:yyyyMMdd-HHmmss-fff}-{report.stamp[..6]}.txt");
        ModImport.CheckParents(path);
        using var stream=new FileStream(path,FileMode.CreateNew,FileAccess.Write,FileShare.None);
        using var writer=new StreamWriter(stream,new UTF8Encoding(true));
        writer.WriteLine($"100CN 典藏端 {report.version} · {report.time} · "+(report.deep?"资源核验":"启动检查"));
        foreach(var line in report.rows)writer.WriteLine($"[{line.status}] {line.name}　{line.text}");
        return path;
    }

    private async Task RunTools(string action,int sequence)
    {
        if(action.Length>60)return;
        bool export=action.StartsWith("tools:export:",StringComparison.Ordinal);
        bool deep=action=="tools:verify";
        if(!export&&!deep&&action!="tools:check")return;
        void Reply(object data){if(!IsDisposed&&sequence==loadSequence)Send(JsonSerializer.Serialize(data));}
        void Error(string text)=>Reply(new{type="toolError",error=text});
        if(busy||inspecting||exitRequested){Error("启动器正忙，请稍后重试。");return;}
        if(export)
        {
            if(lastReport==null||action!="tools:export:"+lastReport.stamp){Error("结果已更新，请重新检查。");return;}
            try{Reply(new{type="toolExport",file=SaveReport(lastReport)});}
            catch(Exception){Error("无法保存诊断，请检查日志目录的权限或剩余空间。");}
            return;
        }
        if(!RefreshState()||deep&&!state.CanPvf)
        {
            Error(deep?"请在游戏和本机服务都退出后再核验资源。":"运行状态不明，请稍后重试。");
            return;
        }
        inspecting=busy=true;
        lastReport=null;
        try
        {
            ProgressText(deep?"正在核验已装资源":"正在检查启动环境");
            var current=state;
            string web=browser!.CoreWebView2.Environment.BrowserVersionString;
            var report=await Task.Run(()=>InspectLaunch(deep,web,current));
            if(sequence!=loadSequence||exitRequested||IsDisposed)return;
            if(deep&&(!RefreshState()||!state.CanPvf)){Error("运行状态变化，请空闲后重新核验。");return;}
            lastReport=report;
            Reply(new{type="toolReport",report});
        }
        catch(Exception){Error("暂时无法完成检查，请稍后重试。");}
        finally
        {
            inspecting=busy=false;
            working="";
            if(!IsDisposed&&!exitRequested){RefreshState();PushState(true);await FlushModList();}
        }
    }
}
