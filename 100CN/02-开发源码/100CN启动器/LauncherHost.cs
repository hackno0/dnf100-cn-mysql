using System.Buffers.Binary;
using System.IO.Pipes;
using System.Security.Cryptography;
using System.Security.Principal;
using System.Text;
using System.Text.Json;

// Internal startup host for the paired simple launcher. Keep credentials private and
// no credential in command-line arguments or configuration files.
internal static class LauncherHost
{
    internal static async Task<int> RunAsync(Func<string> workspace)
    {
        using var output=new StreamWriter(Console.OpenStandardOutput(),new UTF8Encoding(false)) {AutoFlush=true};
        int code=1;
        string message="100 游戏未完成启动。";
        try
        {
            using var deadline=new CancellationTokenSource(TimeSpan.FromMinutes(10));
            using var inputDeadline=new CancellationTokenSource(TimeSpan.FromSeconds(5));
            using var input=new StreamReader(Console.OpenStandardInput(),new UTF8Encoding(false,true));
            var chars=new List<char>();
            var one=new char[1];
            while(chars.Count<=4096 && await input.ReadAsync(one.AsMemory(),inputDeadline.Token)>0)
            {
                if(one[0]=='\n')break;
                chars.Add(one[0]);
            }
            if(chars.Count is 0 or >4096)throw new InvalidDataException("100 登录请求无效。");
            using var json=JsonDocument.Parse(new string(chars.ToArray()));
            string account=json.RootElement.GetProperty("account").GetString()??"";
            string password=json.RootElement.GetProperty("password").GetString()??"";
            if(account.Length is <1 or >30 || password.Length is <1 or >64 ||
                account.Any(c=>c is not (>= 'a' and <= 'z' or >= '0' and <= '9' or '_' or '.' or '-')))
                throw new InvalidDataException("账号或密码格式无效。");
            using var identity=WindowsIdentity.GetCurrent();
            if(!new WindowsPrincipal(identity).IsInRole(WindowsBuiltInRole.Administrator))
            {
                code=740;
                message="100 原生启动组件需要 Windows 授权，请以管理员身份运行本次测试登录器。";
            }
            else
            {
                string root=workspace();
                var runtime=new GameRuntime(root,launcherMode:true);
                FileStream? guard=runtime.RemoteConfigured?null:File.Open(Path.Combine(root,"服务端","launcher-start.lock"),FileMode.OpenOrCreate,FileAccess.ReadWrite,FileShare.None);
                using (guard)
                {
                if(runtime.RemoteConfigured)await runtime.LaunchRemoteSessionAsync(account,password,deadline.Token);
                else await runtime.PlayFromLauncherAsync(account,password,deadline.Token);
                }
                code=0;
                message="100 游戏窗口已打开。";
            }
        }
        catch(OperationCanceledException){message="等待 100 启动超时，请确认运行状态后再试。";}
        catch(Exception e) when(e is InvalidDataException or IOException or InvalidOperationException)
        {message=e.GetBaseException().Message;}
        catch {message="100 启动组件未就绪，请查看本次隔离服务日志。";}
        await output.WriteLineAsync("CN100_RESULT "+JsonSerializer.Serialize(new {ok=code==0,message}));
        return code;
    }
}

internal sealed partial class GameRuntime
{
    internal async Task PlayFromLauncherAsync(string account,string password,CancellationToken ct)
    {
        var before=Read();
        if(!before.CanPrepare)throw new InvalidOperationException("100 游戏或服务正在使用，请稍后重试。");
        var plan=Mods.PlanForLaunch();
        if(plan.NeedsPvf && before.Phase=="ready")
        {
            await StopAsync(before.Pid);
            before=Read();
        }
        var applied=await Task.Run(()=>Mods.ApplyForLaunch(plan),ct);
        int pid=await PreparePlayAsync(before.Pid,(_,_)=>{},()=>ct.IsCancellationRequested);
        if(pid<=0)throw new InvalidOperationException("100 服务没有就绪。");
        Mods.RequireApplied(applied.Revision);
        RequireService();
        RequireClient();
        using var local=new LocalGameBridge(bridge,bridgeDir,client,DatabaseEnvironmentKeys());
        await local.ReadyAsync(ct);
        if(!await AuthorizeLauncherAsync(LocalChannelName(),pid,local.ProcessId,account,password,ct))
            throw new InvalidOperationException("账号、密码或 100 启动来源未通过验证。");
        var now=Read();
        if(now.Pid!=pid || !now.CanPlay)throw new InvalidOperationException("100 服务状态已变化，请重新登录。");
        Mods.RequireApplied(applied.Revision);
        var report=LaunchReport.Mark(bridgeDir);
        bool compatible=NeedsStartupScheduling();
        int result=await WaitForWindowAsync(local.LaunchAsync(account,client,ct),report,compatible);
        if(result!=0)throw new InvalidOperationException(LaunchFailure(result));
    }

    private static async Task<bool> AuthorizeLauncherAsync(string pipeName,int servicePid,int bridgePid,
        string account,string password,CancellationToken ct)
    {
        using var channel=new NamedPipeClientStream(".",pipeName,PipeDirection.InOut,PipeOptions.Asynchronous);
        await channel.ConnectAsync(3500,ct);
        if(!GetNamedPipeServerProcessId(channel.SafePipeHandle,out var owner)||owner!=servicePid)return false;
        byte[] request=JsonSerializer.SerializeToUtf8Bytes(new {operation="launcher-login",payload=new {account,password,bridgePid}});
        byte[] size=new byte[4];
        try
        {
            BinaryPrimitives.WriteInt32LittleEndian(size,request.Length);
            await channel.WriteAsync(size,ct);
            await channel.WriteAsync(request,ct);
            await channel.FlushAsync(ct);
        }
        finally {CryptographicOperations.ZeroMemory(request);}
        await channel.ReadExactlyAsync(size,ct);
        int length=BinaryPrimitives.ReadInt32LittleEndian(size);
        if(length is <1 or >4096)return false;
        byte[] body=new byte[length];
        await channel.ReadExactlyAsync(body,ct);
        using var reply=JsonDocument.Parse(body);
        return reply.RootElement.TryGetProperty("success",out var ok)&&ok.ValueKind==JsonValueKind.True &&
            reply.RootElement.TryGetProperty("data",out var data)&&data.TryGetProperty("verified",out var verified)&&
            verified.ValueKind==JsonValueKind.True;
    }
}
