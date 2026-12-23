using System.ComponentModel;
using System.Diagnostics;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text;

internal static class ProcessIdentityCases
{
    // Reproduce the interval between CreateProcess and the child's loader starting.
    // This child is our own test executable; no game is suspended or inspected.
    internal static void Run(Assembly launcher,Action<bool,string> check)
    {
        string executable=Environment.ProcessPath!;
        var startup=new StartupInfo { Size=Marshal.SizeOf<StartupInfo>() };
        if(!CreateProcess(executable,new StringBuilder($"\"{executable}\" --process-identity-child"),
            0,0,false,0x08000004,0,null,ref startup,out var created))
            throw new Win32Exception(Marshal.GetLastWin32Error());
        try
        {
            var identity=launcher.GetType("RemoteProcessIdentity",throwOnError:true)!;
            var open=identity.GetMethod("Open",BindingFlags.Static|BindingFlags.NonPublic)!;
            var childOf=identity.GetMethod("IsChildOf",BindingFlags.Instance|BindingFlags.NonPublic)!;
            using var parent=(IDisposable)open.Invoke(null,[Environment.ProcessId,executable])!;
            IDisposable child;
            try { child=(IDisposable)open.Invoke(null,[(int)created.ProcessId,executable])!; }
            catch(TargetInvocationException ex) { throw new InvalidOperationException("FAIL owned process identity must work before the child loader is initialized",ex.InnerException); }
            using(child)
            {
                check((bool)identity.GetProperty("Alive",BindingFlags.Instance|BindingFlags.NonPublic)!.GetValue(child)!,
                    "owned process identity is valid before loader initialization");
                check((bool)childOf.Invoke(child,[parent])!,"pre-loader process retains its actual parent and creation time");
                bool rejected=false;
                try { using var unexpected=(IDisposable)open.Invoke(null,[(int)created.ProcessId,executable+".wrong"])!; }
                catch(TargetInvocationException ex) when(ex.InnerException is InvalidDataException) { rejected=true; }
                check(rejected,"pre-loader process with a different executable path remains rejected");
            }
        }
        finally
        {
            // Let only this test child start and exit through its own entry point.
            ResumeThread(created.Thread);
            WaitForSingleObject(created.Process,5000);
            CloseHandle(created.Thread);
            CloseHandle(created.Process);
        }
    }

    [StructLayout(LayoutKind.Sequential,CharSet=CharSet.Unicode)]
    private struct StartupInfo
    {
        public int Size;
        public string? Reserved,Desktop,Title;
        public uint X,Y,Width,Height,CharsX,CharsY,Fill,Flags;
        public ushort Show,ReservedLength;
        public nint ReservedData,Input,Output,Error;
    }
    [StructLayout(LayoutKind.Sequential)]
    private struct CreatedProcess { public nint Process,Thread; public uint ProcessId,ThreadId; }
    [DllImport("kernel32.dll",EntryPoint="CreateProcessW",CharSet=CharSet.Unicode,SetLastError=true)]
    [return:MarshalAs(UnmanagedType.Bool)]
    private static extern bool CreateProcess(string application,StringBuilder command,nint processAttributes,
        nint threadAttributes,bool inheritHandles,uint flags,nint environment,string? directory,
        ref StartupInfo startup,out CreatedProcess created);
    [DllImport("kernel32.dll")] private static extern uint ResumeThread(nint thread);
    [DllImport("kernel32.dll")] private static extern uint WaitForSingleObject(nint handle,uint milliseconds);
    [DllImport("kernel32.dll")] [return:MarshalAs(UnmanagedType.Bool)] private static extern bool CloseHandle(nint handle);
}
