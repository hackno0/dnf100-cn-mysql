using Microsoft.Web.WebView2.Core;

// 开发版与双目录发行版各自有固定边界，缺件时不混用上级目录。
internal sealed class LocalPaths(string root)
{
    private readonly bool release=Directory.Exists(Path.Combine(root,"服务端"));
    public string Run => Path.Combine(root,release ? "服务端" : "01-单机运行");
    public string Core => Path.Combine(Run,release ? "核心" : "服务端");
    public string Client => release ? Path.Combine(root,"客户端") : Path.Combine(root,"06-版本成品","客户端-脱壳");
    public string Bridge => release ? Path.Combine(Run,"单机通信") : Path.Combine(root,"06-版本成品","单机版本","单机通信");
    public string Backup => release ? Path.Combine(Run,"备份") : Path.Combine(root,"05-原版与备份");
}

internal static class PortableCheck
{
    internal sealed record Group(string Name,string Directory,string[] Files);

    // 独立入口和桌面启动检查共用文件表。自检只查固定的程序、配置及资源，不枚举存档。
    internal static Group[] Requirements(string root)
    {
        var paths=new LocalPaths(root);
        return
        [
            new("启动器",AppContext.BaseDirectory,
                ["Microsoft.Web.WebView2.Core.dll","Microsoft.Web.WebView2.WinForms.dll",
                 @"runtimes\win-x64\native\WebView2Loader.dll",@"界面\启动器.html",@"界面\启动器.js",
                 @"界面\GM管理.html",@"界面\冒险工具.js",@"界面\冒险工具.css"]),
            new("服务端",paths.Core,
                ["FreshRoot.exe","FreshRoot.dll","FreshRoot.deps.json","FreshRoot.runtimeconfig.json","config.json","channel_info.etc"]),
            new("本机通信",paths.Bridge,
                ["DnfBridge.exe","DnfBridge.dll","DnfBridge.deps.json","DnfBridge.runtimeconfig.json","coreclr.dll",@"Config\launcher.json"]),
            new("客户端",paths.Client,
                ["DNF.exe","Script.pvf","sk.dat",@"100Plugins\100CN.dll",@"100Plugins\100CNPlugins.dll",
                 @"100Plugins\us100_client.dll",@"100Plugins\us100_shortcuts.dll"])
        ];
    }

    internal static string Verify(string root)
    {
        foreach(var group in Requirements(root))
            foreach(string name in group.Files)
                if(!File.Exists(Path.Combine(group.Directory,name)))
                    throw new FileNotFoundException($"缺少 {name}，请从同版程序恢复到 {group.Directory}。");
        string version;
        try {version=BrowserVersion();}
        catch(Exception) {version="";}
        if(string.IsNullOrWhiteSpace(version))
            throw new InvalidOperationException("未能加载 Microsoft Edge WebView2。请安装或修复 WebView2 Runtime（x64 离线安装程序），再打开「启动单机」。");
        return $"运行目录 {root}\n.NET Desktop {Environment.Version} x64，WebView2 {version}。";
    }

    private static string BrowserVersion()=>CoreWebView2Environment.GetAvailableBrowserVersionString();
}
