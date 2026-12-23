using System.ComponentModel;
using System.Diagnostics;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

internal readonly record struct GameState(string Phase, int Pid, bool Playing, int Grace)
{
    public bool ReadyAndIdle => Phase=="ready" && !Playing && Grace == 0 && Pid>0;
    public bool CanStart => Phase == "offline" && !Playing && Grace == 0;
    public bool CanStop => ReadyAndIdle;
    public bool CanPlay => ReadyAndIdle;
    public bool CanPrepare => CanStart || ReadyAndIdle;
    public bool CanNpk => !Playing && Grace == 0;
    public bool CanPvf => CanNpk && Phase == "offline";
}

internal sealed partial class GameRuntime
{
    private readonly string serviceDir, service, oldService, client, oldClient, bridgeDir, bridge, state;
    private readonly bool launcherMode;
    public string Logs { get; }
    public string ServiceLogs => Path.Combine(serviceDir, "log");
    public BackupStore Backups { get; }
    public ModManager Mods { get; }
    private bool watchingClient;
    private long? idleSince;
    private readonly object logGate = new();

    public GameRuntime(string workspace, bool launcherMode=false)
    {
        this.launcherMode=launcherMode;
        var paths = new LocalPaths(workspace);
        string run = paths.Run;
        // 共用已修复的本地程序，独立的 --root 决定存档、锁、日志和游戏组件通信目录。
        serviceDir = Path.Combine(run, "独立单机");
        oldService = paths.Core;
        service = Path.Combine(oldService, "FreshRoot.exe");
        state = Path.Combine(serviceDir, "state");
        oldClient = Path.Combine(run, "客户端");
        client = paths.Client;
        bridgeDir = paths.Bridge;
        bridge = Path.Combine(bridgeDir, "DnfBridge.exe");
        Logs = Path.Combine(run, "日志");
        Backups = new BackupStore(workspace, serviceDir);
        Mods = new ModManager(workspace, client, serviceDir, Read, Log);
    }

    public void Log(string message)
    {
        try
        {
            lock (logGate)
            {
                Directory.CreateDirectory(Logs);
                File.AppendAllText(Path.Combine(Logs,"单机启动.log"),
                    $"{DateTime.Now:yyyy-MM-dd HH:mm:ss} [A] {message}{Environment.NewLine}");
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
    }

    private int Marker(string name,bool legacy=false)
    {
        try
        {
            var content = File.ReadAllText(Path.Combine(legacy?Path.Combine(oldService,"state"):state,name)).Trim();
            return int.TryParse(content,out int id) && id > 0 ? id : 0;
        }
        catch (IOException) { return 0; }
    }

    private static bool Matches(string? actual, string expected) =>
        string.Equals(actual, expected, StringComparison.OrdinalIgnoreCase);

    // 只按本区可执行文件的完整路径关联进程。路径不可读时不能据此停掉服务。
    private (string Phase, int Pid) ServiceStatus()
    {
        int pid = Marker("server.pid");
        bool unreadable = false;
        var processes = Process.GetProcessesByName("FreshRoot");
        try
        {
            foreach (var p in processes)
            {
                try
                {
                    if (p.HasExited || !Matches(p.MainModule?.FileName,service)) continue;
                    if (p.Id != pid)
                    {
                        if(Marker("server.pid",true)==p.Id&&Marker("ready",true)==p.Id)
                            return (Marker("stop.request",true)==p.Id?"stopping":"legacy",p.Id);
                        return ("pending",0);
                    }
                    if (Marker("stop.request") == pid) return ("stopping",pid);
                    return (Marker("ready")==pid ? "ready" : "pending",pid);
                }
                catch (InvalidOperationException) { }
                catch (Win32Exception) { if (p.Id==pid || pid==0) unreadable=true; }
            }
        }
        finally { foreach (var p in processes) p.Dispose(); }
        if (unreadable) return ("unknown",0);
        // 非标准方式起服也可能持有锁，不把仍在写盘的服务显示为已关闭。
        string path=Path.Combine(state,"server.lock");
        if (File.Exists(path))
        {
            try { using var guard=File.Open(path,FileMode.Open,FileAccess.Read,FileShare.ReadWrite); }
            catch (FileNotFoundException) { }
            catch (IOException) { return ("unknown",0); }
        }
        return ("offline",0);
    }

    private static bool Active(string relative, string current, string previous)
    {
        string a=Path.Combine(current,relative), b=Path.Combine(previous,relative);
        var processes=Process.GetProcessesByName(Path.GetFileNameWithoutExtension(relative));
        try
        {
            foreach(var p in processes)
            {
                try
                {
                    if(p.HasExited) continue;
                    string? path=p.MainModule?.FileName;
                    if(path==null || Matches(path,a) || Matches(path,b)) return true;
                }
                catch (InvalidOperationException) { }
                catch (Win32Exception) { return true; } // 进程权限不同时先保护运行中的游戏。
            }
            return false;
        }
        finally { foreach(var p in processes) p.Dispose(); }
    }

    // 客户端刚退出时稍等片刻，再停服或改动资源。
    public GameState Read()
    {
        var (phase,pid)=ServiceStatus();
        if(phase!="ready"||pid!=preparedPid)preparedPid=0;
        bool playing=Active("DNF.exe",client,oldClient);
        int grace=0;
        if(playing) {watchingClient=true;idleSince=null;}
        else if(watchingClient)
        {
            idleSince??=Environment.TickCount64;
            var left=3000-(Environment.TickCount64-idleSince.Value);
            if(left>0) grace=(int)((left+999)/1000);
            else watchingClient=false;
        }
        return new GameState(phase,pid,playing,grace);
    }

    private static void Require(params string[] paths)
    {
        foreach (string path in paths)
            if(!File.Exists(path)) throw new FileNotFoundException("缺少运行文件\n"+path);
    }
    private void RequireService()
    {
        string config=Path.Combine(serviceDir,"config.json");
        Require(service, Path.ChangeExtension(service,".dll"),config, Path.Combine(serviceDir,"channel_info.etc"));
        ModImport.CheckParents(Path.Combine(state,SoloProfile.FileName));
        var settings=JsonNode.Parse(File.ReadAllText(config),new JsonNodeOptions {PropertyNameCaseInsensitive=true});
        if(settings?["publicAddress"]?.GetValue<string>()!="127.0.0.1" || settings["channelPort"]?.GetValue<int>()!=7001
            || settings["channelScriptPath"]?.GetValue<string>()!="channel_info.etc")
            throw new InvalidDataException("服务端频道应指向本机 127.0.0.1:7001，请检查服务端配置。");
    }
    private void RequireClient()
    {
        string config=Path.Combine(bridgeDir,"Config","launcher.json");
        ModImport.CheckParents(config);
        Require(bridge,Path.Combine(bridgeDir,"DnfBridge.dll"),Path.Combine(bridgeDir,"DnfBridge.runtimeconfig.json"),
            Path.Combine(bridgeDir,"DnfBridge.deps.json"),config,Path.Combine(client,"DNF.exe"),Path.Combine(client,"Script.pvf"),
            Path.Combine(client,"100Plugins","us100_client.dll"));
        var c=JsonNode.Parse(File.ReadAllText(config));
        if(c?["mode"]?.GetValue<string>()!="online" || c["clientDirectory"]?.GetValue<string>()!=Path.GetRelativePath(bridgeDir,client) ||
            c["serverAddress"]?.GetValue<string>()!="127.0.0.1:7001" ||
            c["server"]?["host"]?.GetValue<string>()!="127.0.0.1" || c["server"]?["port"]?.GetValue<int>()!=7001)
            throw new InvalidDataException("游戏组件没有指向本机 127.0.0.1:7001 或成品客户端。请检查 "+config);
    }

    private string LocalChannelName()
    {
        // 与本工作区 FreshRoot.GmPipeHost.PipeName 保持一致，客户端与 GM 共用。
        var path=Path.GetFullPath(Path.Combine(state,"store.json")).ToUpperInvariant();
        return "DNF100-GM-"+Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(path)))[..24];
    }

    private string[] DatabaseEnvironmentKeys()
    {
        var keys=new HashSet<string>(StringComparer.OrdinalIgnoreCase) {"CN100_MYSQL_CONNECTION"};
        var config=JsonNode.Parse(File.ReadAllText(Path.Combine(serviceDir,"config.json")),
            new JsonNodeOptions {PropertyNameCaseInsensitive=true});
        string? key=config?["mySql"]?["connectionStringEnvironment"]?.GetValue<string>();
        if(!string.IsNullOrWhiteSpace(key))keys.Add(key);
        return keys.ToArray();
    }

    private void SyncClientChannel()
    {
        var name=LocalChannelName();
        string dest=Path.Combine(client,"100Plugins","us100_pipe.txt");
        if(File.Exists(dest) && File.ReadAllText(dest,Encoding.UTF8)==name && new FileInfo(dest).Length==name.Length) return;
        string temp=dest+"."+Guid.NewGuid().ToString("N")+".tmp";
        try
        {
            File.WriteAllText(temp,name,new UTF8Encoding(false));
            File.Move(temp,dest,true);
            Log("已同步本区客户端通信配置。");
        }
        finally { if(File.Exists(temp))File.Delete(temp); }
    }

    private Process InvokeService(string verb)
    {
        string folder=serviceDir;
        var info=new ProcessStartInfo(service){
            WorkingDirectory=folder, UseShellExecute=launcherMode, CreateNoWindow=!launcherMode,
            WindowStyle=ProcessWindowStyle.Hidden,
            ArgumentList={verb,"--root",folder}
        };
        return Process.Start(info)??throw new IOException("无法执行本地服务端。");
    }

    private async Task<int> StartAsync()
    {
        var before=Read();
        if(!before.CanStart) throw new InvalidOperationException("服务端状态已变化，请等待状态刷新。");
        PrepareSoloDirectory();
        RequireService();
        SoloProfile.Prepare(state);
        using var child=InvokeService("run");
        managedService=SessionProcess.Of(child);
        Log($"启动本机服务端，进程号 {child.Id}。");
        var timer=Stopwatch.StartNew();
        while(timer.Elapsed < TimeSpan.FromSeconds(30))
        {
            if(child.HasExited) throw new IOException($"服务端启动失败（退出码 {child.ExitCode}）。请查看服务端日志。");
            if(Marker("server.pid")==child.Id && Marker("ready")==child.Id && !child.HasExited)
            {
                Log("服务端已就绪。");
                return child.Id;
            }
            await Task.Delay(180);
        }
        throw new TimeoutException("等待就绪超过 30 秒。启动器将继续显示实际状态，不会重复启动。请查看服务端日志。");
    }

    internal const int WarmupSeconds=10;
    private int preparedPid;

    public async Task<int> PreparePlayAsync(int displayedPid,Action<string,long?> progress,Func<bool> closing)
    {
        RequireClient();
        var before=Read();
        if(!before.CanPrepare || before.Pid!=displayedPid || Mods.HasPending)
            throw new InvalidOperationException("游戏或服务状态已变化，请稍候再试。");
        if(closing())return 0;
        int pid=before.Pid;
        if(before.CanStart)
        {
            preparedPid=0;
            progress("正在启动本机服务",null);
            pid=await StartAsync();
        }
        if(closing())return 0;
        RequireService();
        SyncClientChannel();
        if(preparedPid!=pid)
        {
            Log($"等待本机服务连续就绪 {WarmupSeconds} 秒，进程号 {pid}。");
            long until=Environment.TickCount64+WarmupSeconds*1000;
            int shown=0;
            while(true)
            {
                if(closing())return 0;
                var current=Read();
                if(!current.CanPlay || current.Pid!=pid)
                    throw new IOException("准备期间服务或游戏状态发生变化，已取消本次启动。请查看服务日志。");
                long remaining=until-Environment.TickCount64;
                if(remaining<=0)break;
                int seconds=(int)((remaining+999)/1000);
                if(seconds!=shown)
                {
                    shown=seconds;
                    progress($"正在准备游戏 · 还需 {seconds} 秒",until);
                }
                // 既要持续核对服务进程，也要在下一秒边界及时刷新倒计时。
                long nextSecond=remaining-(seconds-1)*1000;
                await Task.Delay((int)Math.Min(250,nextSecond));
            }
            preparedPid=pid;
        }
        return pid;
    }

    public async Task<string> PlayAsync(int expectedPid,string revision,Func<bool> closing,Action<bool> retryProgress)
    {
        var before=Read();
        if(!before.CanPlay||before.Pid!=expectedPid||expectedPid<=0||preparedPid!=expectedPid||Mods.HasPending)
            throw new InvalidOperationException("游戏启动条件已变化，请稍后再试。");
        RequireClient();
        RequireService();
        Mods.RequireApplied(revision);
        var now=Read();
        if(!now.CanPlay||now.Pid!=expectedPid)
            throw new IOException("服务端或游戏状态已变化，请稍后重试。");
        try
        {
            Log($"开始游戏，服务进程 {expectedPid}，MOD 清单 {revision}，正在连接本机启动组件。");
            await StartLocalGameAsync(expectedPid,revision,closing,retryProgress);
            return "游戏窗口已打开。";
        }
        catch(Win32Exception ex) when(ex.NativeErrorCode==1223)
        {
            throw new InvalidOperationException("已取消 Windows 管理员授权，游戏没有启动。",ex);
        }
    }


    public async Task<string> StopAsync(int expectedPid, bool manualBackup=false)
    {
        var now=Read();
        if(!now.CanStop || now.Pid!=expectedPid || expectedPid<=0)
            throw new InvalidOperationException("游戏或服务端状态已变化，本次没有停服。");
        using var parent=Process.GetProcessById(expectedPid);
        if(parent.HasExited || !Matches(parent.MainModule?.FileName,service) ||
           Marker("server.pid")!=expectedPid || Marker("ready")!=expectedPid)
            throw new InvalidOperationException("无法确认服务端归属，本次没有停服。");
        Log($"申请正常停服，进程号 {expectedPid}。");
        using var stop=InvokeService("stop");
        using var timeout=new CancellationTokenSource(TimeSpan.FromSeconds(32));
        try
        {
            await Task.WhenAll(stop.WaitForExitAsync(timeout.Token),parent.WaitForExitAsync(timeout.Token));
        }
        catch(OperationCanceledException)
        {
            throw new TimeoutException("服务端仍在退出。未强制结束，请稍后查看服务端日志。");
        }
        if(stop.ExitCode!=0 || parent.ExitCode!=0)
            throw new IOException("未能确认服务端正常退出。请查看服务端日志。");
        Log("服务端已正常关闭。");
        preparedPid=0;
        managedService=null;
        return manualBackup ? await SaveBackupAsync() : "已正常保存并停服。";
    }

    public async Task<string> SaveBackupAsync()
    {
        try
        {
            string? file=await Task.Run(Backups.CreateManual);
            if(file==null)return "还没有可备份的角色存档。";
            Log("存档备份完成。"+file);
            return "已备份 "+file;
        }
        catch(Exception ex){throw new IOException("存档备份未完成，请在存档管理中重试。"+ex.Message,ex);}
    }
}
