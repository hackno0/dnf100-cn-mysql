using System.Diagnostics;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using CN100.Transport;

internal static class RemoteSessionHost
{
    internal static async Task<int> RunAsync(Func<string> workspace)
    {
        bool announced=false;
        using var output=new StreamWriter(Console.OpenStandardOutput(),new UTF8Encoding(false)) {AutoFlush=true};
        try
        {
            using var input=new StreamReader(Console.OpenStandardInput(),new UTF8Encoding(false,true));
            using var deadline=new CancellationTokenSource(TimeSpan.FromSeconds(5));
            var line=await input.ReadLineAsync(deadline.Token);
            if(line is null||line.Length>4096)throw new InvalidDataException("远程启动请求无效。");
            using var json=JsonDocument.Parse(line);
            string account=json.RootElement.GetProperty("account").GetString()??"";
            string password=json.RootElement.GetProperty("password").GetString()??"";
            if(!RemoteProtocol.ValidAccount(account)||password.Length is <1 or >64)
                throw new InvalidDataException("账号或密码格式无效。");
            var runtime=new GameRuntime(workspace(),launcherMode:true);
            await runtime.RunRemoteGameAsync(account,password,async()=>{
                announced=true;
                await output.WriteLineAsync("CN100_RESULT "+JsonSerializer.Serialize(new{ok=true,message="100 游戏窗口已打开，本地资源仍需加载，完成后自动连接频道。"}));
            });
            return 0;
        }
        catch(Exception ex)
        {
            if(!announced)await output.WriteLineAsync("CN100_RESULT "+JsonSerializer.Serialize(new{ok=false,
                message=ex is InvalidDataException or IOException or InvalidOperationException?ex.Message:"100 远程启动未完成，请检查服务器连接。"}));
            return 1;
        }
    }
}

internal sealed partial class GameRuntime
{
    private string RemoteConfigPath=>Path.Combine(client,"remote100.json");
    internal bool RemoteConfigured=>File.Exists(RemoteConfigPath);

    internal async Task LaunchRemoteSessionAsync(string account,string password,CancellationToken ct)
    {
        var info=new ProcessStartInfo(Application.ExecutablePath) {
            WorkingDirectory=AppContext.BaseDirectory,UseShellExecute=false,CreateNoWindow=true,
            WindowStyle=ProcessWindowStyle.Hidden,RedirectStandardInput=true,RedirectStandardOutput=true,RedirectStandardError=true,
            ArgumentList={"--remote-session-stdio"}
        };
        info.Environment.Remove("CN100_MYSQL_CONNECTION");
        using var process=Process.Start(info)??throw new IOException("未能启动远程连接组件。");
        process.StandardInput.WriteLine(JsonSerializer.Serialize(new{account,password}));
        process.StandardInput.Close();
        _=process.StandardError.ReadToEndAsync(ct);
        while(true)
        {
            string? line=await process.StandardOutput.ReadLineAsync(ct);
            if(line==null)throw new IOException("远程连接组件已退出。");
            if(!line.StartsWith("CN100_RESULT ",StringComparison.Ordinal)||line.Length>4096)continue;
            using var reply=JsonDocument.Parse(line[13..]);
            if(reply.RootElement.GetProperty("ok").ValueKind!=JsonValueKind.True)
                throw new InvalidOperationException(reply.RootElement.GetProperty("message").GetString()??"远程启动未完成。");
            return;
        }
    }

    internal async Task RunRemoteGameAsync(string account,string password,Func<Task> ready)
    {
        // A per-account lease prevents duplicate starts of the same account;
        // the short shared gate serializes resource/config writes and native creation.
        string run=Directory.GetParent(serviceDir)!.FullName;
        using var guard=File.Open(Path.Combine(run,$"remote-session-{account}.lock"),FileMode.OpenOrCreate,FileAccess.ReadWrite,FileShare.None);
        using var start=new CancellationTokenSource(TimeSpan.FromMinutes(3));
        using var launchGate=await AcquireRemoteStartGateAsync(Path.Combine(run,"launcher-start.lock"),start.Token);
        var stateBefore=Read();
        bool multi=LocalGameBridge.MultiInstanceEnabled(client);
        if(stateBefore.Phase!="offline"||(!multi&&stateBefore.Playing)||stateBefore.Grace!=0)
            throw new InvalidOperationException("请先正常退出当前 100 游戏和本机服务，再连接测试服务器。");
        RequireClient();
        ModImport.CheckParents(RemoteConfigPath);
        var endpoint=JsonSerializer.Deserialize<RemoteEndpoint>(File.ReadAllBytes(RemoteConfigPath),RemoteProtocol.Json)
            ??throw new InvalidDataException("缺少远程测试服配置。");
        endpoint.Validate();
        if(Mods.HasPending)throw new InvalidOperationException("客户端资源存在待处理修改，请先恢复。");
        var plan=Mods.PlanForLaunch();
        if(stateBefore.Playing&&(plan.NeedsPvf||plan.Count!=0))
            throw new InvalidOperationException("游戏运行中存在待应用资源改动，请先退出所有 100 游戏再更新。");
        var applied=await Task.Run(()=>Mods.ApplyForLaunch(plan));
        Mods.RequireApplied(applied.Revision);
        using(var pvf=File.OpenRead(Path.Combine(client,"Script.pvf")))
            if(!Convert.ToHexString(SHA256.HashData(pvf)).Equals(endpoint.PvfSha256,StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("客户端资源与测试服务器不一致，请先更新。");
        var session=await RemoteLoginClient.LoginAsync(endpoint,account,password,start.Token);
        try
        {
            using var bridge=new LocalGameBridge(this.bridge,bridgeDir,client);
            await bridge.ReadyAsync(start.Token);
            await using var broker=await RemoteBrokerClient.RegisterAsync(client,endpoint,session,bridge.ProcessId,
                Path.Combine(client,"DNF.exe"),start.Token);
            var launchRequest=bridge.LaunchAsync(account,client,start.Token);
            var window=WaitForWindowAsync(launchRequest,null,NeedsStartupScheduling(),()=>bridge.LaunchedGamePid);
            // Keep native config/log writes serialized until this bridge replies.
            try { await launchRequest; }
            finally { launchGate.Dispose(); }
            int result=await window;
            if(result!=0 && result!=20)throw new InvalidOperationException(LaunchFailure(result));
            int pid=bridge.LaunchedGamePid??throw new IOException("无法确认本次游戏进程。");
            using var game=Process.GetProcessById(pid);
            if(!string.Equals(game.MainModule?.FileName,Path.Combine(client,"DNF.exe"),StringComparison.OrdinalIgnoreCase)||game.HasExited)
                throw new IOException("本次游戏进程已改变。");
            Log("远程测试服连接已保留，游戏进程 "+pid+"；本地资源加载完成后会自动连接频道。");
            await ready();
            await game.WaitForExitAsync();
            Log("远程测试服游戏已退出，正在关闭本次连接。");
        }
        finally
        {
            using var stop=new CancellationTokenSource(TimeSpan.FromSeconds(5));
            try {await RemoteLoginClient.LogoutAsync(endpoint,session.Ticket,stop.Token);}
            catch(Exception ex) when(ex is IOException or OperationCanceledException or System.Security.Authentication.AuthenticationException) { }
        }
    }

    private static async Task<FileStream> AcquireRemoteStartGateAsync(string path,CancellationToken ct)
    {
        while(true)
        {
            ct.ThrowIfCancellationRequested();
            try {return File.Open(path,FileMode.OpenOrCreate,FileAccess.ReadWrite,FileShare.None);}
            catch(IOException){await Task.Delay(150,ct);}
        }
    }
}
