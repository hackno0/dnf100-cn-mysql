using System.Diagnostics;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Security.Principal;
using System.Text.Json;

internal sealed partial class GameRuntime
{
    // 只传本次独立服务进程号与已核对的 MOD 清单版本。路径和服务地址由工作区固定。
    private async Task<int> LaunchOnceAsync(int servicePid,string revision)
    {
        using var identity=WindowsIdentity.GetCurrent();
        if(new WindowsPrincipal(identity).IsInRole(WindowsBuiltInRole.Administrator))
            return await OpenSoloAsync(servicePid,revision);
        var info=new ProcessStartInfo(Application.ExecutablePath) {
            WorkingDirectory=AppContext.BaseDirectory,UseShellExecute=true,
            Verb="runas",WindowStyle=ProcessWindowStyle.Hidden,
            ArgumentList={"--open-solo",servicePid.ToString(),revision}
        };
        using var helper=Process.Start(info)??throw new IOException("无法开始单机游戏。");
        await helper.WaitForExitAsync();
        return helper.ExitCode;
    }

    private async Task StartLocalGameAsync(int servicePid,string revision,Func<bool> closing,Action<bool> retryProgress)
    {
        // 外层按点击计数，重试不再开服、合并，也不重复首次就绪等待。
        for(int attempt=1;attempt<=2;attempt++)
        {
            if(closing())return;
            var report=LaunchReport.Mark(bridgeDir);
            DateTime started=DateTime.UtcNow;
            int result=await LaunchOnceAsync(servicePid,revision);
            TrackLaunch(report,started);
            if(result==0)return;
            if(result is 17 or 18 or EarlyAccessViolation)
            {
                // 忙时界面不轮询，极早退出也要给客户端原有的三秒退出时间。
                watchingClient=true;
                idleSince=Environment.TickCount64;
                var exited=report?.RecentExit();
                if(result==EarlyAccessViolation&&attempt==1&&!closing())
                {
                    Log($"窗口出现前发生 {AccessViolation}，等待游戏退出后仅重试一次。");
                    retryProgress(true);
                    while(!closing())
                    {
                        var now=Read();
                        if(now.Playing||now.Phase!="ready"||now.Pid!=servicePid||preparedPid!=servicePid||Mods.HasPending)
                            throw new IOException("游戏或服务状态已变化，已取消自动重试。");
                        if(now.Grace==0)break;
                        await Task.Delay(150);
                    }
                    if(closing())return;
                    Mods.RequireApplied(revision);
                    retryProgress(false);
                    Log($"正在重试一次，沿用服务进程 {servicePid} 与 MOD 清单 {revision}。");
                    continue;
                }
                string? code=result==EarlyAccessViolation?AccessViolation:exited?.Code;
                if(code!=null)
                    throw new IOException($"游戏在窗口就绪前退出，退出码 {code}。"+
                        (attempt==2?"已重试一次，停止重试。":"")+"\n请查看「启动日志」中的进程号和时间。");
            }
            throw new IOException(LaunchFailure(result));
        }
    }

    private static string LaunchFailure(int result) => result switch
        {
            10=>"游戏或服务端状态已改变。请确认游戏已经退出，等服务端就绪后再试。",
            11=>"请使用创建本机存档的 Windows 用户，并确认独立单机存档和身份文件配套。",
            12=>"本机通信组件没有就绪。请检查「单机版本」下的「单机通信」目录是否完整。",
            13=>"首次建立单机档失败，已保留原有文件。请检查本机服务端是否就绪。",
            14=>"本机存档未能通过验证。请保留独立单机目录及配套备份。",
            15=>"本机档案已就绪，但游戏未能启动。请检查客户端文件及 Windows 授权。",
            16=>"本机启动组件应答超时。请先确认游戏是否已打开，避免重复启动。",
            17=>"已通过本机验证，但未检测到游戏进程。请查看「启动日志」，稍后可重新开始游戏。",
            18=>"游戏进程已提前退出，未能打开稳定的窗口。请查看启动日志中的退出记录。",
            20=>"已检测到游戏进程，但还没有看到游戏窗口。请稍候，不要重复启动。",
            _=>"未完成单机启动，请检查本地客户端和服务端文件。"
        };

    internal async Task<int> OpenSoloAsync(int servicePid,string revision)
    {
        bool Current()
        {
            var now=Read();
            return now.Phase=="ready"&&now.Pid==servicePid&&!now.Playing&&!Mods.HasPending;
        }
        int stage=10;
        try
        {
            RequireService();
            RequireClient();
            if(!Current())return stage;
            Mods.RequireApplied(revision);
            stage=11;
            var profile=SoloProfile.Open(state);
            try
            {
                stage=12;
                using var timeout=new CancellationTokenSource(TimeSpan.FromSeconds(50));
                var ct=timeout.Token;
                using var local=new LocalGameBridge(bridge,bridgeDir,client,DatabaseEnvironmentKeys());
                await local.ReadyAsync(ct);
                if(!Current())return 10;
                stage=profile.NewProfile?13:14;
                if(!await AuthorizeSoloProfileAsync(LocalChannelName(),servicePid,local.ProcessId,profile,ct))
                    return stage;
                if(!Current()||!local.IsRunning)return 10;
                profile.Complete();
                stage=10;
                if(!Current())return 10;
                Mods.RequireApplied(revision);
                bool compatible=NeedsStartupScheduling();
                stage=15;
                Log("本机验证通过，正在请求启动游戏。");
                var report=LaunchReport.Mark(bridgeDir);
                var launched=local.LaunchAsync(profile.Name,client,ct);
                // 在本次启动请求期间即开始观察，避免短时间内退出时遗漏。等待窗口后再回收自己启动的桥接组件。
                return await WaitForWindowAsync(launched,report,compatible);
            }
            finally { profile.Clear(); }
        }
        catch(OperationCanceledException){return stage==15?16:stage;}
        catch(Exception ex){Log($"游戏启动中断，阶段 {stage}，{ex.GetType().Name}。");return stage;}
    }
}

// 本机组件只负责就绪与启动。单机身份验证使用本区服务管道，组件不接收密码。
internal sealed class LocalGameBridge:IDisposable
{
    private const string LocalHost="127.0.0.1";
    private const int ChannelPort=7001;
    private readonly Process component;
    private readonly HttpClient http;
    private readonly int port;
    private readonly string gamePath;
    private int? launchedGamePid;
    internal bool IsRunning=>!component.HasExited;
    internal int ProcessId=>IsRunning?component.Id:throw new IOException("本机组件已退出。");
    internal int? LaunchedGamePid
    {
        get
        {
            if(launchedGamePid.HasValue)return launchedGamePid;
            using var owner=RemoteProcessIdentity.Open(component.Id,component.StartInfo.FileName);
            int? found=null;
            foreach(var candidate in Process.GetProcessesByName("DNF"))
            {
                using(candidate)
                try
                {
                    using var child=RemoteProcessIdentity.Open(candidate.Id,gamePath);
                    if(!child.IsChildOf(owner))continue;
                    if(found.HasValue)throw new IOException("本次组件创建了多个游戏，无法确认启动结果。");
                    found=candidate.Id;
                }
                catch(Exception ex) when(RemoteProcessIdentity.Unavailable(ex)||ex is InvalidDataException) { }
            }
            return launchedGamePid=found;
        }
        private set { launchedGamePid=value; }
    }
    internal static bool MultiInstanceEnabled(string clientDirectory)
    {
        string path=Path.Combine(clientDirectory,"100Plugins","MultiInstance","MultiInstance.ini");
        ModImport.CheckParents(path);
        return ReadIniInt("MultiInstance","Enabled",0,path)==1;
    }

    [DllImport("kernel32.dll", EntryPoint="GetPrivateProfileIntW", CharSet=CharSet.Unicode, ExactSpelling=true)]
    private static extern uint ReadIniInt(string section,string key,int fallback,string path);

    internal LocalGameBridge(string program,string directory,string client,IEnumerable<string>? serverSecrets=null)
    {
        gamePath=Path.GetFullPath(Path.Combine(client,"DNF.exe"));
        ModImport.CheckParents(program);
        ModImport.CheckParents(Path.ChangeExtension(program,".dll"));
        using(var reservation=new TcpListener(IPAddress.Loopback,0))
        {
            reservation.ExclusiveAddressUse=true;
            reservation.Start();
            port=((IPEndPoint)reservation.LocalEndpoint).Port;
        }
        var info=new ProcessStartInfo(program)
        {
            UseShellExecute=false,WorkingDirectory=directory,CreateNoWindow=true,
            WindowStyle=ProcessWindowStyle.Hidden,ArgumentList={"--port",port.ToString()}
        };
        info.Environment.Remove("CN100_MYSQL_CONNECTION");
        foreach(string key in serverSecrets??Array.Empty<string>())info.Environment.Remove(key);
        // 配套多开开关还需要本次启动的环境标记，不更改 Windows 或其他程序的环境。
        string multi=Path.Combine(client,"100Plugins","MultiInstance","MultiInstance.ini");
        ModImport.CheckParents(multi);
        if(MultiInstanceEnabled(client))
            info.Environment["DNF_MULTI_CLIENT"]="1";
        else
            info.Environment.Remove("DNF_MULTI_CLIENT");
        component=Process.Start(info)??throw new IOException("本机组件未启动。");
        http=new HttpClient(new SocketsHttpHandler {
            UseProxy=false,AllowAutoRedirect=false,UseCookies=false,
            ConnectTimeout=TimeSpan.FromSeconds(2)
        })
        {
            BaseAddress=new Uri($"http://{LocalHost}:{port}/"),
            Timeout=TimeSpan.FromSeconds(15),MaxResponseContentBufferSize=65536
        };
        http.DefaultRequestHeaders.ConnectionClose=true;
    }

    internal async Task ReadyAsync(CancellationToken cancel)
    {
        using var ready=CancellationTokenSource.CreateLinkedTokenSource(cancel);
        ready.CancelAfter(TimeSpan.FromSeconds(12));
        while(!component.HasExited)
        {
            await Task.Delay(120,ready.Token);
            try
            {
                using var ping=await http.GetAsync("api/ping",ready.Token);
                if(ping.IsSuccessStatusCode&&!component.HasExited)
                {
                    using var json=JsonDocument.Parse(await ping.Content.ReadAsByteArrayAsync(ready.Token));
                    if(HasOk(json.RootElement))return;
                }
            }
            catch(HttpRequestException){ }
        }
        throw new IOException("本机游戏组件已退出。");
    }

    private static bool HasOk(JsonElement root)
        => root.ValueKind==JsonValueKind.Object &&
            ((root.TryGetProperty("ok",out var ok)||root.TryGetProperty("Ok",out ok))
                &&ok.ValueKind==JsonValueKind.True);

    internal async Task<bool> LaunchAsync(string account,string clientDir,CancellationToken cancel)
    {
        if(component.HasExited)throw new IOException("本机组件已退出。");
        byte[] json=JsonSerializer.SerializeToUtf8Bytes(new {clientDir,account,host=LocalHost,port=ChannelPort});
        try
        {
            using var body=new ByteArrayContent(json);
            body.Headers.ContentType=new MediaTypeHeaderValue("application/json");
            using var response=await http.PostAsync("api/launch",body,cancel);
            using var parsed=JsonDocument.Parse(await response.Content.ReadAsByteArrayAsync(cancel));
            bool accepted=response.IsSuccessStatusCode&&HasOk(parsed.RootElement);
            if(accepted && (parsed.RootElement.TryGetProperty("pid",out var pid)||parsed.RootElement.TryGetProperty("Pid",out pid)) &&
                pid.TryGetInt32(out int id) && id>0)
            {
                using var owner=RemoteProcessIdentity.Open(component.Id,component.StartInfo.FileName);
                using var game=RemoteProcessIdentity.Open(id,gamePath);
                if(!game.IsChildOf(owner)||launchedGamePid is int found&&found!=id)
                    throw new IOException("本机组件返回的游戏进程归属不一致。");
                LaunchedGamePid=id;
            }
            return accepted;
        }
        finally { CryptographicOperations.ZeroMemory(json); }
    }

    public void Dispose()
    {
        http.Dispose();
        // 仅回收本次创建的短时组件，绝不结束游戏或其他启动器创建的实例。
        try
        {
            if(!component.HasExited)
            {
                component.Kill(entireProcessTree:false);
                component.WaitForExit(2500);
            }
        }
        catch(InvalidOperationException){ }
        finally { component.Dispose(); }
    }
}
