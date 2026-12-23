using System.ComponentModel;
using System.Diagnostics;

internal sealed partial class GameRuntime
{
    // 只认当前成品目录的游戏进程。不读取游戏内容，不操作游戏窗口。
    private Process? FindCurrentGame(int? preferredPid = null)
    {
        string expected=Path.Combine(client,"DNF.exe");
        if(preferredPid is int requested)
        {
            try
            {
                var preferred=Process.GetProcessById(requested);
                if(!preferred.HasExited&&Matches(preferred.MainModule?.FileName,expected))
                {
                    preferred.EnableRaisingEvents=true;
                    return preferred;
                }
                preferred.Dispose();
            }
            catch(Exception ex) when(ex is ArgumentException or InvalidOperationException or Win32Exception) { }
            return null;
        }
        Process? found=null;
        foreach(var p in Process.GetProcessesByName("DNF"))
        {
            try
            {
                if(found==null&&!p.HasExited&&Matches(p.MainModule?.FileName,expected))
                {
                    p.EnableRaisingEvents=true;
                    found=p;
                }
            }
            catch(Exception ex) when(ex is InvalidOperationException or Win32Exception) { }
            finally { if(p!=found)p.Dispose(); }
        }
        return found;
    }

    private const int EarlyAccessViolation=21;
    private const string AccessViolation="0xC0000005";

    private async Task<int> WaitForWindowAsync(Task<bool> request,LaunchReport? report,bool compatible,Func<int?>? launchedPid=null)
    {
        var timer=Stopwatch.StartNew();
        Process? current=null;
        StartupScheduling? scheduling=null;
        long? firstVisible=null;
        bool reported=false,everVisible=false;
        long nextReportCheck=0;
        int? started=null;

        int Exited(int pid,string code,long elapsed)
        {
            string phase=everVisible?"窗口已出现但未稳定":"尚未看到窗口";
            Log($"游戏进程 {pid} 在请求后 {elapsed} 毫秒退出，退出码 {code}，{phase}。");
            return !everVisible&&elapsed<=2000&&started==pid&&
                code.Equals(AccessViolation,StringComparison.OrdinalIgnoreCase)?EarlyAccessViolation:18;
        }
        try
        {
            while(timer.ElapsedMilliseconds<45000)
            {
                if(timer.ElapsedMilliseconds>=1000)scheduling?.Restore();
                if(request.IsCompleted&&!await request) {Log("本机组件未接受游戏启动请求。");return 15;}
                if(launchedPid!=null && launchedPid() is int exact) started=exact;
                if(report!=null&&timer.ElapsedMilliseconds>=nextReportCheck)
                {
                    var attempt=report.ReadAttempt(current?.Id);
                    started=attempt.Started;
                    nextReportCheck=timer.ElapsedMilliseconds+(started==null&&timer.ElapsedMilliseconds<500?10:350);
                    if(request.IsCompleted&&attempt.Exited is { } exited)
                        return Exited(exited.Id,exited.Code,timer.ElapsedMilliseconds);
                }
                if(current==null)
                {
                    current=launchedPid!=null&&started==null?null:FindCurrentGame(started);
                    if(current!=null) Log($"游戏进程已创建，进程号 {current.Id}。等待游戏窗口。");
                    else if(request.IsCompleted&&timer.ElapsedMilliseconds>=10000)
                    {
                        Log("组件已应答，10 秒内未观察到本区游戏进程。可能已在初始化时退出。");
                        return 17;
                    }
                }
                if(current!=null)
                {
                    current.Refresh();
                    if(current.HasExited)
                    {
                        long elapsed=timer.ElapsedMilliseconds;
                        string code;
                        try {code=$"0x{current.ExitCode:X8}";}
                        catch(Exception ex) when(ex is InvalidOperationException or Win32Exception){code="未记录";}
                        bool accepted=false;
                        try {accepted=await request;}catch(Exception){ /* 以下保留已捕获的进程退出记录 */ }
                        await Task.Delay(150);
                        var attempt=report?.ReadAttempt(current.Id)??default;
                        started=launchedPid!=null?launchedPid():accepted?attempt.Started:null;
                        return Exited(current.Id,attempt.Exited?.Code??code,elapsed);
                    }
                    if(compatible&&scheduling==null&&started==current.Id&&!everVisible&&timer.ElapsedMilliseconds<500)
                    {
                        scheduling=new StartupScheduling(current,Log);
                        scheduling.Begin();
                    }
                    bool visible;
                    try {visible=current.MainWindowHandle!=IntPtr.Zero;}
                    catch(Exception ex) when((ex is InvalidOperationException or Win32Exception)&&current.HasExited)
                    {
                        // 游戏可能恰好在上面的退出检查与窗口查询之间退出。下一轮仍按实际退出码处理。
                        continue;
                    }
                    if(visible)
                    {
                        if(!everVisible)
                        {
                            everVisible=true;
                            scheduling?.Restore();
                            Log($"游戏进程 {current.Id} 首次看到窗口，请求后 {timer.ElapsedMilliseconds} 毫秒。");
                        }
                        firstVisible??=timer.ElapsedMilliseconds;
                        if(request.IsCompleted&&timer.ElapsedMilliseconds-firstVisible.Value>=1800&&timer.ElapsedMilliseconds>=5000)
                        {
                            Log($"游戏窗口已出现，用时 {timer.Elapsed.TotalSeconds:F1} 秒；客户端仍可能正在加载本地资源。");
                            return 0;
                        }
                    }
                    else firstVisible=null;
                    if(!reported&&timer.ElapsedMilliseconds>=8000)
                    {
                        Log("游戏进程仍在运行，正在等待窗口完成初始化。");
                        reported=true;
                    }
                }
                await Task.Delay(compatible&&timer.ElapsedMilliseconds<500&&scheduling==null?10:
                    timer.ElapsedMilliseconds<2000?50:250).ConfigureAwait(false);
            }
            Log("等待游戏窗口超过 45 秒，未主动结束游戏或服务端。");
            return 20;
        }
        finally {scheduling?.Dispose();current?.Dispose();}
    }
}
