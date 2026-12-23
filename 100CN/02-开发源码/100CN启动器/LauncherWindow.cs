using System.Text.Json;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.WinForms;

internal sealed partial class LauncherWindow : Form
{
    private static readonly string DisplayVersion = Application.ProductVersion;
    private const string Host = "cn100.launcher.invalid";
    private readonly GameRuntime game;
    private readonly System.Windows.Forms.Timer timer = new() { Interval = 1000 };
    private bool pageReady;
    private long? launchSince;
    private long? warmupUntil;
    private WebView2? browser;
    private GameState state = new("unknown",0,false,0);
    private bool busy, preparing, exitRequested, initialized, canClose;
    private string working="", lastError="";
    private string? lastJson;

    public LauncherWindow(GameRuntime runtime)
    {
        game=runtime;
        Text=$"100CN 典藏端 {DisplayVersion}  ·  本地单机";
        Icon=Icon.ExtractAssociatedIcon(Application.ExecutablePath);
        BackColor=Color.FromArgb(12,16,29);
        ForeColor=Color.AntiqueWhite;
        Font=new Font("Microsoft YaHei UI",10);
        StartPosition=FormStartPosition.Manual;
        MaximizeBox=true;
        CreateShell();
        FitWindow(Screen.FromPoint(launchAt),true,true);
        DpiChanged+=(_,_)=>QueueFit();
        timer.Tick+=async (_,_)=>await Poll();
        FormClosing+=OnClosingRequest;
        Shown+=async (_,_)=>{
            _=GuardLoadAsync(++loadSequence);
            _=game.Mods.WarmCatalogAsync();
            await Poll();
            timer.Start();
            await LoadView();
        };
    }

    private void FitPage()
    {
        if(browser?.CoreWebView2==null||browser.Width<100||browser.Height<100)return;
        // 首页的窄版能在 920 × 530 排下操作区，管理页沿用原来的账簿宽度。
        string url=browser.CoreWebView2.Source;
        bool home=Local(url,true)&&new Uri(url).Fragment is "" or "#home";
        double fit=(home ? Math.Min(browser.Width/920.0,browser.Height/530.0)
                         : Math.Min(browser.Width/1240.0,browser.Height/745.0))*96/DeviceDpi;
        double zoom=Math.Clamp(fit,0.25,1);
        if(Math.Abs(browser.ZoomFactor-zoom)>.001)browser.ZoomFactor=zoom;
    }

    private static bool Local(string source, bool mainOnly=false)
    {
        if(!Uri.TryCreate(source,UriKind.Absolute,out var uri) || uri.Scheme!="https" ||
           uri.Host!=Host || !uri.IsDefaultPort || uri.UserInfo.Length!=0)return false;
        var path=Uri.UnescapeDataString(uri.AbsolutePath);
        return path=="/启动器.html" || (!mainOnly && path=="/GM管理.html");
    }
    private async Task LoadView()
    {
        try
        {
            string ui=Path.Combine(AppContext.BaseDirectory,"界面");
            foreach(string file in new[]{"启动器.html","启动器.js","冒险工具.js","冒险工具.css","内置窗口.js","日志阅读.js","作品选择.js","MOD管理.js","GM管理.html","GM管理.js","GM操作.js"})
                if(!File.Exists(Path.Combine(ui,file)))throw new FileNotFoundException("缺少界面文件 "+file);
            string profile=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "100CN典藏端","启动器","本地界面");
            browser=new WebView2 {Dock=DockStyle.Fill,DefaultBackgroundColor=BackColor,Visible=false};
            surface.Controls.Add(browser);
            // 隐藏控件不会随窗体自动创建句柄，先创建宿主再异步装入本地页面。
            _=browser.Handle;
            browser.BringToFront();
            var env=await CoreWebView2Environment.CreateAsync(null,profile);
            if(IsDisposed)return;
            await browser.EnsureCoreWebView2Async(env);
            if(IsDisposed)return;
            var core=browser.CoreWebView2;
            core.SetVirtualHostNameToFolderMapping(Host,ui,CoreWebView2HostResourceAccessKind.Deny);
            core.Settings.AreDefaultContextMenusEnabled=false;
            core.Settings.IsStatusBarEnabled=false;
            core.Settings.IsZoomControlEnabled=false;
            browser.SizeChanged+=(_,_)=>FitPage();
            core.SourceChanged+=(_,_)=>{if(!IsDisposed&&browser?.CoreWebView2==core)FitPage();};
            FitPage();
            core.Settings.AreDevToolsEnabled=false;
            core.Settings.AreHostObjectsAllowed=false;
            core.Settings.IsWebMessageEnabled=true;
            core.NavigationStarting+=(_,e)=>{
                if(!Local(e.Uri)||exitRequested||modPicker!=null||gmWriting){e.Cancel=true;return;}
                if(e.Uri.Contains('#')&&pageReady&&core.Source.Split('#')[0]==e.Uri.Split('#')[0])return;
                CancelPendingUi();
                _=GuardLoadAsync(++loadSequence);
            };
            core.NewWindowRequested+=(_,e)=>e.Handled=true;
            core.PermissionRequested+=(_,e)=>e.State=CoreWebView2PermissionState.Deny;
            core.WebMessageReceived+=(_,e)=>{
                if(!Local(e.Source)||IsDisposed||browser?.CoreWebView2!=core)return;
                string action;
                try {action=e.TryGetWebMessageAsString();}catch(ArgumentException){return;}
                if(string.IsNullOrEmpty(action)||action.Length>320000)return;
                bool main=Local(e.Source,true);
                int sequence=loadSequence;
                BeginInvoke(new Action(async ()=>{
                    if(IsDisposed||browser?.CoreWebView2!=core||sequence!=loadSequence||
                       !Local(core.Source)||Local(core.Source,true)!=main)return;
                    try
                    {
                        if(action=="shellReady"&&!main){RevealPage();return;}
                        if(!main && !exitRequested && action.StartsWith("gm:",StringComparison.Ordinal))
                        {
                            if(!pageReady)RevealPage();
                            await ExecuteGmAsync(action[3..],sequence);
                            return;
                        }
                        if(!main||!Local(core.Source,true))return;
                        if(action=="ready"){initialized=true;RevealPage();PushState(true);WideScreen("wide:read");await FlushModList();return;}
                        if(!initialized||exitRequested)return;
                        if(action=="tools:center"){CenterLauncher(Screen.FromControl(this));return;}
                        if(action.StartsWith("shortcuts:",StringComparison.Ordinal)){await HandleShortcutsAsync(action);return;}
                        if(action.StartsWith("tools:",StringComparison.Ordinal)){await RunTools(action,sequence);return;}
                        if(action.StartsWith("wide:",StringComparison.Ordinal)){WideScreen(action);return;}
                        if(action.StartsWith("perks:",StringComparison.Ordinal)){
                            Send(game.PerkSettings(action,state,!busy&&!preparing));
                            return;
                        }
                        if(action is "logs" or "serviceLogs"){await SendLogsAsync(action);return;}
                        if(action.StartsWith("picker:",StringComparison.Ordinal)){await HandlePickerAsync(action);return;}
                        if(action=="list"){await SendBackups();return;}
                        if(action.StartsWith("mods:",StringComparison.Ordinal)){await ExecuteMods(action[5..]);return;}
                        if(action is "play" or "backup" or "openBackups")await Execute(action);
                    }
                    catch(Exception ex){Notify("本次操作未完成。"+ex.Message,true);}
                }));
            };
            core.NavigationCompleted+=(_,e)=>{
                if(IsDisposed||browser?.CoreWebView2!=core)return;
                if(!e.IsSuccess)
                {
                    if(e.WebErrorStatus!=CoreWebView2WebErrorStatus.OperationCanceled)FailPage("页面加载未完成。"+e.WebErrorStatus);
                    return;
                }
                if(Local(core.Source,true))PushState(true);
            };
            core.ProcessFailed+=(_,e)=>{
                if(!IsDisposed&&browser?.CoreWebView2==core)FailPage("本地界面进程异常。"+e.ProcessFailedKind);
            };
            core.Navigate($"https://{Host}/启动器.html?v={DisplayVersion}");
        }
        catch(Exception ex)
        {
            if(!IsDisposed)FailPage(ex.Message);
        }
    }

    private void CancelPendingUi()
    {
        initialized=pageReady=false;
        lastReport=null;
        gmSnapshot=null;
        CancelModPicker();
    }

    private void PostToPage(string json,bool mainOnly)
    {
        if(!pageReady||IsDisposed||browser?.CoreWebView2==null||(mainOnly&&!initialized))return;
        try
        {
            var core=browser.CoreWebView2;
            if(Local(core.Source,mainOnly))core.PostWebMessageAsJson(json);
        }
        catch(Exception ex) when(ex is InvalidOperationException or System.Runtime.InteropServices.COMException)
        {
            game.Log("界面消息暂不可用。"+ex.Message);
        }
    }

    private void Send(string json)=>PostToPage(json,true);

    private void PushState(bool force=false)
    {
        if(IsDisposed)return;
        bool blocked=busy||exitRequested;
        string label=exitRequested?"正在退出":preparing?"正在启动":state.Playing?"游戏运行中":state.Phase switch {
            "ready"=>"本机服务已就绪","offline"=>"独立单机","stopping"=>"正在保存存档",
            "legacy"=>"旧服务端运行中","pending"=>"本机服务准备中",_=>"服务状态未知"
        };
        string tip=working.Length!=0?working:modPending?"请先到 MOD 管理恢复上次操作":
            state.Playing?"退出游戏后可调整 MOD 和备份存档":
            state.Grace>0?$"游戏正在退出 · {state.Grace} 秒":
            queuedMods>0&&state.CanPrepare?$"{queuedMods} 项 MOD 改动将在开始游戏时应用":state.Phase switch{
                "legacy"=>"请先退出旧服务端","offline"=>"","ready"=>"",
                "unknown"=>"请查看服务日志，确认服务状态",_=>label
            };
        bool idle=!blocked&&lastError.Length==0;
        const int totalMs=GameRuntime.WarmupSeconds*1000;
        var warmup=preparing&&!exitRequested&&warmupUntil is long until
            ?new {totalMs,remainingMs=Math.Clamp(until-Environment.TickCount64,0L,totalMs)}
            :null;
        var json=JsonSerializer.Serialize(new {type="state",phase=state.Phase,label,tip,
            busy=blocked,modPending,canNpk=idle&&state.CanNpk,canPvf=idle&&state.CanPrepare,
            canApply=idle&&!modPending&&state.CanPvf,version=DisplayVersion,
            canPlay=idle&&!modPending&&state.CanPrepare,canBackup=idle&&state.CanPrepare,
            playing=state.Playing,launching=preparing,warmup});
        if(force||lastJson!=json){lastJson=json;Send(json);}
    }

    private void Notify(string message,bool error=false)
    {
        if(IsDisposed||message.Length==0)return;
        game.Log(message);
        PostToPage(JsonSerializer.Serialize(new {type=error?"failure":"notice",message}),false);
    }

    private async Task SendBackups()
    {
        try
        {
            var entries=await Task.Run(game.Backups.List);
            Send(JsonSerializer.Serialize(new {type="backups",entries}));
        }
        catch(Exception e){Notify("无法读取备份目录。"+e.Message,true);}
    }

    private bool RefreshState()
    {
        RefreshModPending();
        try {state=game.Read();lastError="";return true;}
        catch(Exception e)
        {
            state=new GameState("unknown",0,false,0);
            if(lastError!=e.Message){game.Log(e.Message);lastError=e.Message;}
            return false;
        }
    }

    private async Task Poll()
    {
        if(IsDisposed)return;
        WakeIfRequested();
        if(exitRequested)return;
        if(busy&&launchSince.HasValue)
        {
            long seconds=(Environment.TickCount64-launchSince.Value)/1000;
            working=$"正在等待游戏窗口 · {seconds} 秒";
            PushState();
        }
        if(busy)return;
        var prev=state;
        RefreshState();
        PushState();
        if(prev.Phase=="ready"&&state.Phase=="offline")
            Notify("服务端已退出，请查看服务日志。",true);
        else if(prev.Playing&&!state.Playing&&state.Phase=="ready")
            Notify("游戏已退出。需要备份时请打开存档管理。");
        await FlushModList();
    }

    private void ShowFolder(string directory)
    {
        bool backups=directory==game.Backups.Folder;
        if(!backups&&directory!=game.Mods.Folder)return;
        ModImport.CheckParents(directory);
        var options=new EnumerationOptions {AttributesToSkip=FileAttributes.ReparsePoint|FileAttributes.System|FileAttributes.Hidden};
        string[] entries=Directory.Exists(directory)
            ? new DirectoryInfo(directory).EnumerateFileSystemInfos("*",options)
              .Where(f=>!backups||f.Extension.Equals(".zip",StringComparison.OrdinalIgnoreCase))
              .Take(501).Select(f=>f.Name).OrderByDescending(n=>n,StringComparer.CurrentCultureIgnoreCase).ToArray()
            : [];
        Send(JsonSerializer.Serialize(new {type="directory",title=backups?"独立单机备份目录":"已添加的作品目录",
            folder=directory,items=entries.Take(500),clipped=entries.Length>500}));
    }

    private void ProgressText(string message,long? deadline=null)
    {
        working=message;
        warmupUntil=deadline;
        PushState();
    }

    private async Task Execute(string action)
    {
        if(busy||exitRequested||IsDisposed)return;
        busy=true;
        try
        {
            if(action=="openBackups"){ShowFolder(game.Backups.Folder);return;}
            int displayedPid=state.Pid;
            if(!RefreshState())throw new InvalidOperationException("无法读取本机服务状态。"+lastError);
            if(action=="play")
            {
                if(modPending)throw new InvalidOperationException("上次 MOD 切换尚未完成，请先到 MOD 管理恢复。");
                if(!state.CanPrepare||state.Pid!=displayedPid)
                    throw new InvalidOperationException("游戏或服务状态已变化，请稍候再试。");
                preparing=true;
                var prepared=await PrepareModsForPlayAsync(displayedPid);
                if(exitRequested)return;
                int pid=await game.PreparePlayAsync(prepared.ServicePid,ProgressText,()=>exitRequested||IsDisposed);
                if(exitRequested||pid==0)return;
                launchSince=Environment.TickCount64;
                ProgressText("正在启动单机游戏");
                var result=await game.PlayAsync(pid,prepared.Revision,()=>exitRequested||IsDisposed,waiting=>{
                    launchSince=waiting?null:Environment.TickCount64;
                    ProgressText(waiting?"游戏提前退出，3 秒后重试一次":"正在重新启动游戏");
                });
                if(!exitRequested)Notify(result);
            }
            else if(action=="backup")
            {
                if(state.Pid!=displayedPid||!state.CanPrepare)
                    throw new InvalidOperationException("请先退出游戏，等待存档写入完成。");
                ProgressText("正在备份存档");
                string result=state.CanStop ? await game.StopAsync(state.Pid,true) : await game.SaveBackupAsync();
                Notify(result);
                await SendBackups();
            }
        }
        catch(Exception ex){Notify(ex.Message,true);}
        finally
        {
            busy=preparing=false;working="";launchSince=warmupUntil=null;
            if(!IsDisposed&&!exitRequested)
            {
                RefreshState();PushState(true);
                await FlushModList();
            }
        }
    }

    private async void OnClosingRequest(object? sender,FormClosingEventArgs e)
    {
        if(canClose||e.CloseReason is CloseReason.WindowsShutDown or CloseReason.TaskManagerClosing)return;
        e.Cancel=true;
        if(exitRequested)return;
        exitRequested=true;
        try
        {
            // 离开 FormClosing 回调后才允许再次 Close，避免同步重入。
            await Task.Yield();
            if(IsDisposed)return;
            if(modPicker!=null)
            {
                Send(JsonSerializer.Serialize(new {type="modPickerDone",view=modPicker.View}));
                CancelModPicker();
            }
            if(busy)Notify("当前操作结束后会自动退出。");
            while(busy&&!IsDisposed)await Task.Delay(150);
            if(IsDisposed)return;
            await FinishSessionAsync();
            if(!IsDisposed){canClose=true;Close();}
        }
        catch(Exception ex)
        {
            if(IsDisposed)return;
            exitRequested=false;working="";
            if(WindowState==FormWindowState.Minimized)WindowState=FormWindowState.Normal;
            RefreshState();PushState(true);
            Notify(ex.Message,true);
            if(!pageReady)FailPage(ex.Message);
        }
    }

    private Task FinishSessionAsync() => game.EndSessionAsync(text=>{ProgressText(text);Notify(text);});

    protected override void Dispose(bool disposing)
    {
        if(disposing){timer.Dispose();wake.Dispose();CancelPendingUi();}
        base.Dispose(disposing);
    }
}
