#nullable enable
using System;
using System.Buffers.Binary;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using Microsoft.Win32.SafeHandles;

namespace FreshRoot;

// 一次单机启动只创建一个通信组件。只认本区组件在密码验证后直接启动的本区游戏。
// 本机管道核对启动器及其直接创建的通信组件，游戏连接再核对组件的子进程。
internal static class SoloLogin
{
    internal readonly record struct Client(int Id, int Parent, long Created);
    // 仅按在运行的本机程序定位同套组件。两个布局均保留全路径、父子关系和创建时间校验。
    private static readonly DirectoryInfo CoreDirectory = new(AppContext.BaseDirectory);
    private static readonly bool ReleaseLayout = CoreDirectory.Name == "核心" && CoreDirectory.Parent?.Name == "服务端";
    private static readonly string Root = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", ".."));
    private static readonly string Programs = ReleaseLayout ? Path.Combine(Root, "服务端") : Path.Combine(Root, "06-版本成品", "单机版本");
    private static string? serverClientDirectory;
    internal static string ClientDirectory => serverClientDirectory ?? (ReleaseLayout ? Path.Combine(Root, "客户端") : Path.Combine(Root, "06-版本成品", "客户端-脱壳"));
    internal static void ConfigureRemoteClientDirectory(string path) => serverClientDirectory = Path.GetFullPath(path);
    private static readonly string BridgePath = Path.Combine(Programs, "单机通信", "DnfBridge.exe");
    private static readonly string LauncherPath = Path.Combine(Programs, "100CN典藏启动器", "100CN启动器.exe");
    private static readonly string GamePath = Path.Combine(ClientDirectory, "DNF.exe");

    // 保留的是验证当时的进程句柄。组件在看到游戏窗口后可以正常退出。
    // 游戏必须在验证后、该组件退出前创建。即使系统重用了进程号也不能认错。
    internal sealed class Bridge(int id, SafeProcessHandle handle) : IDisposable
    {
        private readonly long verified = DateTime.UtcNow.ToFileTimeUtc();
        internal int Id { get; } = id;
        internal bool Owns(Client game)
        {
            if (game.Parent != Id || game.Created < verified || handle.IsClosed) return false;
            return WaitForSingleObject(handle, 0) switch {
                258 => true, // WAIT_TIMEOUT，原进程仍在
                0 => GetProcessTimes(handle, out _, out long exit, out _, out _) && game.Created <= exit,
                _ => false
            };
        }
        public void Dispose() => handle.Dispose();
    }

    internal static Bridge? VerifiedBridge(Socket? request) => FindBridge(request, BridgePath);
    internal static Client? GameClient(Socket? connection) => FindClient(connection, GamePath);

    // The paired launcher delegates to this component. Keep the same
    // live process/child checks and use 100's own account/password verification.
    internal static bool AuthorizeLauncher(SafePipeHandle pipe, JsonElement data, CharStore store, AuthPending pending)
    {
        if (!OperatingSystem.IsWindows() || !GetNamedPipeClientProcessId(pipe, out int pid) || pid <= 0)
            return false;
        int bridgeId = data.GetProperty("bridgePid").GetInt32();
        string? account = data.GetProperty("account").GetString();
        string? password = data.GetProperty("password").GetString();
        if (bridgeId <= 0 || !AccountCredentials.Valid(account, password)) return false;
        using var launcher = OpenProcess(0x1000 | 0x100000, false, pid);
        SafeProcessHandle? child = OpenProcess(0x1000 | 0x100000, false, bridgeId);
        try
        {
            if (!ReadProcess(launcher, pid, LauncherPath, out var owner) ||
                !ReadProcess(child, bridgeId, BridgePath, out var bridge) ||
                bridge.Parent != owner.Id || bridge.Created < owner.Created ||
                !AccountCredentials.Verify(store, account, password) ||
                !GetNamedPipeClientProcessId(pipe, out int current) || current != pid ||
                WaitForSingleObject(launcher, 0) != 258 || WaitForSingleObject(child, 0) != 258) return false;
            pending.SetLocalProfile(account!, new Bridge(bridgeId, child));
            child = null;
            return true;
        }
        finally { child?.Dispose(); }
    }

    // The named pipe already restricts callers to the server's Windows user.
    // Match the actual pipe client and its live child, never a PID on its own.
    internal static bool AuthorizeProfile(SafePipeHandle pipe, JsonElement data, CharStore store, AuthPending pending)
    {
        if (!OperatingSystem.IsWindows() || !GetNamedPipeClientProcessId(pipe, out int pid) ||
            pid <= 0 || data.ValueKind != JsonValueKind.Object) return false;
        string? account = data.GetProperty("account").GetString();
        string? proof = data.GetProperty("password").GetString();
        bool create = data.GetProperty("create").GetBoolean();
        int bridgeId = data.GetProperty("bridgePid").GetInt32();
        if (bridgeId <= 0 || account?.Length != 20 || !account.StartsWith("solo", StringComparison.Ordinal) ||
            account.AsSpan(4).IndexOfAnyExcept("0123456789abcdef") >= 0 ||
            proof?.Length != 32 || proof.AsSpan().IndexOfAnyExcept("0123456789ABCDEF") >= 0) return false;

        using var launcher = OpenProcess(0x1000 | 0x100000, false, pid);
        SafeProcessHandle? child = OpenProcess(0x1000 | 0x100000, false, bridgeId);
        try
        {
            if (!ReadProcess(launcher, pid, LauncherPath, out var owner) ||
                !ReadProcess(child, bridgeId, BridgePath, out var bridge) ||
                bridge.Parent != owner.Id || bridge.Created < owner.Created ||
                !store.VerifyLocalProfile(account, proof, create) ||
                !GetNamedPipeClientProcessId(pipe, out int current) || current != pid ||
                WaitForSingleObject(launcher, 0) != 258 || WaitForSingleObject(child, 0) != 258) return false;
            pending.SetLocalProfile(account, new Bridge(bridgeId, child));
            child = null; // The one-use entry retains the original process handle.
            return true;
        }
        finally { child?.Dispose(); }
    }

    private static Bridge? FindBridge(Socket? request, string path)
    {
        var handle = Owner(request, path, out var process);
        return handle == null ? null : new Bridge(process.Id, handle);
    }

    private static Client? FindClient(Socket? connection, string path)
    {
        using var handle = Owner(connection, path, out var process);
        return handle == null ? null : process;
    }

    private static SafeProcessHandle? Owner(Socket? socket, string expected, out Client process)
    {
        process = default;
        SafeProcessHandle? handle = null;
        if (!OperatingSystem.IsWindows() || socket == null) return null;
        try
        {
            if (socket.LocalEndPoint is not IPEndPoint server || socket.RemoteEndPoint is not IPEndPoint peer ||
                !server.Address.Equals(IPAddress.Loopback) || !peer.Address.Equals(IPAddress.Loopback)) return null;
            int id = PeerId(peer.Port, server.Port);
            if (id <= 0) return null;
            handle = OpenProcess(0x1000 | 0x100000, false, id); // 查询及等待，无写权限
            if (!ReadProcess(handle, id, expected, out process) ||
                PeerId(peer.Port, server.Port) != id || WaitForSingleObject(handle, 0) != 258) return null;
            var result = handle;
            handle = null;
            return result;
        }
        catch (Exception e) when (e is SocketException or ObjectDisposedException or OverflowException
            or EntryPointNotFoundException or DllNotFoundException or PlatformNotSupportedException)
        {
            return null;
        }
        finally { handle?.Dispose(); }
    }

    private static bool ReadProcess(SafeProcessHandle handle, int id, string expected, out Client process)
    {
        process = default;
        if (handle.IsInvalid || WaitForSingleObject(handle, 0) != 258) return false;
        var name = new StringBuilder(32768);
        int count = name.Capacity;
        if (!QueryFullProcessImageNameW(handle, 0, name, ref count) ||
            !string.Equals(name.ToString(), expected, StringComparison.OrdinalIgnoreCase) ||
            !GetProcessTimes(handle, out long start, out _, out _, out _) ||
            NtQueryInformationProcess(handle, 0, out var info, Marshal.SizeOf<BasicInfo>(), out int size) != 0 ||
            size != Marshal.SizeOf<BasicInfo>() || info.Id != id || info.Parent <= 0) return false;
        process = new Client(id, checked((int)info.Parent), start);
        return true;
    }

    // Windows MIB_TCPROW2。只取这条回环连接对端的进程号，不保存表，不按名称猜测。
    private static int PeerId(int clientPort, int serverPort)
    {
        const uint loopback = 0x0100007f;
        static int Port(uint value) => BinaryPrimitives.ReverseEndianness((ushort)value);
        int size = 0;
        if (GetTcpTable2(null, ref size, false) != 122) return 0;
        for (int i = 0; i < 3 && size >= 4 && size <= 16 * 1024 * 1024; ++i)
        {
            var table = new byte[size];
            uint rc = GetTcpTable2(table, ref size, false);
            if (rc == 122) continue;
            if (rc != 0) return 0;
            int count = BinaryPrimitives.ReadInt32LittleEndian(table);
            var rows = MemoryMarshal.Cast<byte, TcpRow>(table.AsSpan(4));
            if ((uint)count > rows.Length) return 0;
            int owner = 0;
            foreach (ref readonly var row in rows[..count])
            {
                if (row.State != 5 || row.Local != loopback || row.Remote != loopback ||
                    Port(row.LocalPort) != clientPort || Port(row.RemotePort) != serverPort) continue;
                if (owner != 0 || row.Owner <= 0) return 0;
                owner = row.Owner;
            }
            return owner;
        }
        return 0;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct TcpRow { public uint State, Local, LocalPort, Remote, RemotePort; public int Owner, Offload; }
    [StructLayout(LayoutKind.Sequential)]
    private struct BasicInfo { public nint Status, Peb, Affinity, Priority, Id, Parent; }
    [DllImport("kernel32.dll", ExactSpelling=true)]
    private static extern bool GetNamedPipeClientProcessId(SafePipeHandle pipe, out int pid);
    [DllImport("iphlpapi.dll", ExactSpelling=true)]
    private static extern uint GetTcpTable2([Out] byte[]? table, ref int size, bool sort);
    [DllImport("kernel32.dll", ExactSpelling=true)]
    private static extern SafeProcessHandle OpenProcess(uint access, bool inherit, int pid);
    [DllImport("kernel32.dll", ExactSpelling=true, CharSet=CharSet.Unicode)]
    private static extern bool QueryFullProcessImageNameW(SafeProcessHandle handle, int flags, StringBuilder path, ref int size);
    [DllImport("kernel32.dll", ExactSpelling=true)]
    private static extern bool GetProcessTimes(SafeProcessHandle handle, out long start, out long exit, out long kernel, out long user);
    [DllImport("kernel32.dll", ExactSpelling=true)]
    private static extern uint WaitForSingleObject(SafeProcessHandle handle, uint milliseconds);
    [DllImport("ntdll.dll", ExactSpelling=true)]
    private static extern int NtQueryInformationProcess(SafeProcessHandle handle, int kind, out BasicInfo info, int size, out int used);
}
