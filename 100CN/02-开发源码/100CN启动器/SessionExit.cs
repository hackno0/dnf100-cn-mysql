using System.Diagnostics;
using System.ComponentModel;

internal readonly record struct SessionProcess(int Id,DateTime Started)
{
    internal static SessionProcess Of(Process p)=>new(p.Id,p.StartTime.ToUniversalTime());
    internal bool MatchesProcess(Process current,string file)=>
        !current.HasExited&&this==Of(current)&&string.Equals(current.MainModule?.FileName,file,StringComparison.OrdinalIgnoreCase);
}

// 游戏、服务分别核对归属。其他实例需要服务时不申请停服。
internal static class SessionExit
{
    internal static async Task Run(Func<Task<bool>> closeClient,Func<GameState> read,Func<int,bool> owns,
        Func<int,Task<bool>> saved,Func<int,Task> stop,Action<string> report,
        int timeoutMs=35000,int interval=350)
    {
        if(!await closeClient())throw new IOException("游戏还没正常退出。请在游戏中确认退出，再关闭启动器。服务仍在运行。");
        var clock=Stopwatch.StartNew();
        while(true)
        {
            var state=read();
            if(state.Playing||state.Phase is "legacy" or "offline"||state.Pid>0&&!owns(state.Pid))return;
            if(state.CanStop&&await saved(state.Pid))
            {
                var check=read();
                if(!check.CanStop||check.Pid!=state.Pid||!owns(check.Pid))return;
                report("正在保存并关闭本机服务");
                await stop(check.Pid);
                return;
            }
            if(clock.ElapsedMilliseconds>=timeoutMs)throw new IOException("无法确认角色已保存，保留服务和启动器。请稍后重试。");
            await Task.Delay(interval);
        }
    }
}

internal sealed partial class GameRuntime
{
    private SessionProcess? managedClient,managedService;
    private string ClientImage=>Path.Combine(client,"DNF.exe");
    private void TrackLaunch(LaunchReport? report,DateTime start)
    {
        if(report?.ReadAttempt().Started is not int id)return;
        try
        {
            using var p=Process.GetProcessById(id);
            var token=SessionProcess.Of(p);
            if(token.Started>=start&&token.MatchesProcess(p,ClientImage))
            {
                managedClient=token;
                watchingClient=true; idleSince=null;
            }
        }
        catch(Exception e) when(e is ArgumentException or InvalidOperationException or Win32Exception)
        { Log("未认领已退出或无法核实的游戏进程。"); }
    }

    internal Task EndSessionAsync(Action<string> report)
    {
        bool Owns(int id)
        {
            if(managedService is not {} token||token.Id!=id)return false;
            using var current=Process.GetProcessById(id);
            return token.MatchesProcess(current,service);
        }
        async Task<bool> CloseGame()
        {
            if(managedClient is not {} token)return true;
            Process p;
            try{p=Process.GetProcessById(token.Id);}catch(ArgumentException){managedClient=null;return true;}
            using(p)
            {
                if(!p.HasExited&&token.MatchesProcess(p,ClientImage))
                {
                    report("正在请求游戏正常退出，请确认游戏内提示");
                    _=p.Handle;
                    if(!p.CloseMainWindow()&&!p.HasExited)return false;
                    using var wait=new CancellationTokenSource(TimeSpan.FromSeconds(35));
                    try{await p.WaitForExitAsync(wait.Token);}catch(OperationCanceledException){return false;}
                }
            }
            managedClient=null;
            return true;
        }
        async Task<bool> Saved(int id)
        {
            var roles=await GmCallAsync(id,"characters",new {});
            return !roles.EnumerateArray().Any(r=>r.GetProperty("online").GetBoolean());
        }
        return SessionExit.Run(CloseGame,Read,Owns,Saved,id=>StopAsync(id),report);
    }
}
