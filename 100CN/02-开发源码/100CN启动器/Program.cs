internal static class Program
{
    [STAThread]
    private static int Main(string[] args)
    {
        // 发行版子进程（服务端、合并器）共用随包桌面运行时。环境仅在本进程及子进程中生效。
        var server=new DirectoryInfo(AppContext.BaseDirectory).Parent;
        if(server?.Name=="服务端")
        {
            string runtime=Path.Combine(server.FullName,"运行库");
            if(Directory.Exists(Path.Combine(runtime,"host","fxr")))
                Environment.SetEnvironmentVariable("DOTNET_ROOT_X64",runtime);
        }
        if(args is ["--launcher-stdio"])
            return LauncherHost.RunAsync(Workspace).GetAwaiter().GetResult();
        if(args is ["--remote-session-stdio"])
            return RemoteSessionHost.RunAsync(Workspace).GetAwaiter().GetResult();
        if(args.Length == 2 && args[0] == "--remote-forwarder-broker")
        {
            var paths=new LocalPaths(Workspace());
            if(!string.Equals(Path.GetFullPath(args[1]),Path.GetFullPath(paths.Client),StringComparison.OrdinalIgnoreCase))return 1;
            return RemoteMultiplexBroker.RunAsync(paths.Client,Path.Combine(paths.Bridge,"DnfBridge.exe")).GetAwaiter().GetResult();
        }
        // 独立入口先验证桌面运行库和本地文件，不创建窗口、不建档或启动服务。
        if(args is ["--check-runtime"])
        {
            using var output=new StreamWriter(Console.OpenStandardOutput(),new System.Text.UTF8Encoding(false));
            try
            {
                string root=Workspace();
                output.WriteLine(PortableCheck.Verify(root));
                return 0;
            }
            catch(Exception e)
            {
                output.WriteLine(e.GetBaseException().Message);
                return 20;
            }
        }
        if(args.Length>0&&args[0]=="--open-solo")
        {
            if(args.Length!=3||!int.TryParse(args[1],out var pid)||pid<=0||!Guid.TryParseExact(args[2],"N",out _))
                return 10;
            // 只有启动本机游戏的短时进程需要提升权限，不给整个桌面界面提升权限。
            try { return new GameRuntime(Workspace()).OpenSoloAsync(pid,args[2]).GetAwaiter().GetResult(); }
            catch { return 19; }
        }
        ApplicationConfiguration.Initialize();
        using var single = new Mutex(true, @"Local\CN100DesktopLauncherA", out bool first);
        if (!first)
        {
            try {using var wake=EventWaitHandle.OpenExisting(@"Local\CN100DesktopLauncherWake");wake.Set();}
            catch(WaitHandleCannotBeOpenedException){ /* 正在创建主窗口 */ }
            return 0;
        }
        try
        {
            var runtime = new GameRuntime(Workspace());
            using var window = new LauncherWindow(runtime);
            Application.Run(window);
        }
        catch (Exception ex)
        {
            LauncherWindow.ReportStartupError(ex.Message);
        }
        finally { single.ReleaseMutex(); }
        return 0;
    }

    private static string Workspace()
    {
        var dir=new DirectoryInfo(AppContext.BaseDirectory);
        for(; dir!=null; dir=dir.Parent)
        {
            // 找到一套目录的边界就停止。隔离副本缺件时，绝不越过它取上层的运行区。
            if(dir.Name=="服务端" || dir.Name.Equals("06-版本成品",StringComparison.OrdinalIgnoreCase))
                return dir.Parent?.FullName??throw new DirectoryNotFoundException("缺少单机版根目录。");
            if(Directory.Exists(Path.Combine(dir.FullName,"01-单机运行","服务端")) &&
               Directory.Exists(Path.Combine(dir.FullName,"06-版本成品","客户端-脱壳")))return dir.FullName;
        }
        throw new DirectoryNotFoundException("请完整解压，保留同级的「服务端」和「客户端」，再从「服务端」打开启动单机。");
    }
}
