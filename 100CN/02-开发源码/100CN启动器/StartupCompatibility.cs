using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Security.Cryptography;

internal sealed partial class GameRuntime
{
    // 08:43:56 的转储中，旧组件的工作线程在客户端初始化期间经过这两个文件。
    // 只对这对版本尝试错开启动线程的运行时间，不改组件、开关或系统配置。
    [DllImport("kernel32.dll")]
    private static extern ushort GetActiveProcessorGroupCount();

    private bool NeedsStartupScheduling()
    {
        static string Digest(string file)
        {
            ModImport.CheckParents(file);
            using var input=File.OpenRead(file);
            return Convert.ToHexString(SHA256.HashData(input));
        }
        try
        {
            return GetActiveProcessorGroupCount()==1 &&
                Digest(Path.Combine(client,"100Plugins","100CNPlugins.dll"))==
                    "A8BF9CCEA0CA8E6856B9CFC6AF9E3D160D2A3335A90E2ED1C191AC81CBEACA2A" &&
                Digest(Path.Combine(client,"chrome_elf.dll"))==
                    "278DB13B4B5AA495F73D6BF1F9662019D8B73B2BC2E78C3B96473D1457909E63";
        }
        catch(Exception ex) when(ex is IOException or InvalidDataException or UnauthorizedAccessException or EntryPointNotFoundException)
        {
            Log($"跳过启动兼容调度，无法确认本机组件版本或处理器组。{ex.GetType().Name}");
            return false;
        }
    }

    // 仅在本次通信日志的 PID 和本区游戏路径都已确认时使用。优先在第一秒内恢复，
    // 异常离开等待循环时也会恢复。不覆盖其他工具或游戏自行更改的处理器分配。
    private sealed class StartupScheduling(Process game,Action<string> log) : IDisposable
    {
        private nint original,temporary;
        private bool restoreFailed;

        public void Begin()
        {
            try
            {
                var mask=game.ProcessorAffinity;
                var single=mask & unchecked(-mask);
                if(single==0||mask==single)return;
                game.ProcessorAffinity=single;
                original=mask;
                temporary=single;
                log($"游戏进程 {game.Id} 已启用短时启动兼容调度。");
            }
            catch(Exception ex) when(ex is Win32Exception or InvalidOperationException or NotSupportedException)
            {
                log($"游戏进程 {game.Id} 未应用启动兼容调度。{ex.GetType().Name}");
            }
        }

        public void Restore()
        {
            if(original==0)return;
            try
            {
                game.Refresh();
                if(!game.HasExited&&game.ProcessorAffinity==temporary)
                {
                    game.ProcessorAffinity=original;
                    log($"游戏进程 {game.Id} 已恢复原处理器分配。");
                }
                original=0;
            }
            catch(Exception ex) when(ex is Win32Exception or InvalidOperationException or NotSupportedException)
            {
                if(!restoreFailed)log($"游戏进程 {game.Id} 恢复处理器分配时遇到问题。{ex.Message}");
                restoreFailed=true;
            }
        }

        public void Dispose()
        {
            Restore();
            if(original!=0)log($"游戏进程 {game.Id} 未确认恢复原处理器分配。");
        }
    }
}
