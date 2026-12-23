#nullable enable
using System.Buffers.Binary;
using System.Collections.Concurrent;
using System.ComponentModel;
using System.Diagnostics;
using System.IO.Pipes;
using System.Net;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Security.Principal;
using System.Text;
using System.Text.Json;
using Microsoft.Win32.SafeHandles;
using CN100.Transport;

// Each live same-user launcher pipe owns one account's bridge/game route.
internal sealed class RemoteBrokerLease(NamedPipeClientStream pipe) : IAsyncDisposable
{
    private bool disposed;
    public async ValueTask DisposeAsync()
    {
        if (disposed) return;
        disposed = true;
        try {
            using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(3));
            await RemoteProtocol.WriteAsync(pipe, new RemoteBrokerRequest { Action = "unregister" }, deadline.Token);
            _ = await RemoteProtocol.ReadAsync<RemoteBrokerReply>(pipe, deadline.Token);
        }
        catch (Exception ex) when (ex is IOException or OperationCanceledException or InvalidDataException) { }
        finally { pipe.Dispose(); }
    }
}

internal static class RemoteBrokerClient
{
    internal static string PipeName(string clientDirectory)
    {
        using var user = WindowsIdentity.GetCurrent();
        string key = Path.GetFullPath(clientDirectory).TrimEnd(Path.DirectorySeparatorChar).ToUpperInvariant() + "|" + user.User?.Value;
        return "DNF100-REMOTE-BROKER-V2-" + Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(key)))[..24];
    }

    internal static async Task<RemoteBrokerLease> RegisterAsync(string clientDirectory, RemoteEndpoint endpoint,
        RemoteReply session, int bridgePid, string gamePath, CancellationToken ct)
    {
        string pipeName = PipeName(clientDirectory);
        string gatePath = Path.Combine(clientDirectory, "runtime", "remote-broker-start.lock");
        Directory.CreateDirectory(Path.GetDirectoryName(gatePath)!);
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(ct);
        deadline.CancelAfter(TimeSpan.FromSeconds(15));
        FileStream? gate = null;
        while (gate == null) {
            deadline.Token.ThrowIfCancellationRequested();
            try { gate = File.Open(gatePath, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None); }
            catch (IOException) { await Task.Delay(100, deadline.Token); }
        }
        using (gate) {
            bool started = false;
            while (true) {
                deadline.Token.ThrowIfCancellationRequested();
                var channel = new NamedPipeClientStream(".", pipeName, PipeDirection.InOut,
                    PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
                try { await channel.ConnectAsync(300, deadline.Token); }
                catch (Exception ex) when (ex is TimeoutException or IOException) {
                    channel.Dispose();
                    if (!started) { StartBroker(clientDirectory); started = true; }
                    await Task.Delay(100, deadline.Token);
                    continue;
                }
                try {
                    if (!RemoteProcessIdentity.GetNamedPipeServerProcessId(channel.SafePipeHandle, out int serverPid))
                        throw new IOException("无法核对多开转发组件。");
                    using var server = RemoteProcessIdentity.Open(serverPid, Environment.ProcessPath!);
                    if (!server.Alive) throw new IOException("多开转发组件已退出。");
                    await RemoteProtocol.WriteAsync(channel, new RemoteBrokerRequest {
                        Action = "register", Ticket = session.Ticket, Endpoint = endpoint,
                        BridgePid = bridgePid, GamePath = Path.GetFullPath(gamePath), Ports = session.Ports
                    }, deadline.Token);
                    var reply = await RemoteProtocol.ReadAsync<RemoteBrokerReply>(channel, deadline.Token);
                    if (!reply.Ok) throw new IOException(reply.Message);
                    return new RemoteBrokerLease(channel);
                }
                catch { channel.Dispose(); throw; }
            }
        }
    }

    private static void StartBroker(string clientDirectory)
    {
        var info = new ProcessStartInfo(Environment.ProcessPath!) {
            UseShellExecute = false, CreateNoWindow = true, WindowStyle = ProcessWindowStyle.Hidden,
            WorkingDirectory = AppContext.BaseDirectory,
            ArgumentList = { "--remote-forwarder-broker", clientDirectory }
        };
        using var process = Process.Start(info) ?? throw new IOException("无法启动 100 多开转发组件。");
    }
}

internal sealed class RemoteBrokerRequest
{
    public string Action { get; set; } = "";
    public string Ticket { get; set; } = "";
    public RemoteEndpoint? Endpoint { get; set; }
    public int BridgePid { get; set; }
    public string GamePath { get; set; } = "";
    public int[] Ports { get; set; } = Array.Empty<int>();
}

internal sealed class RemoteBrokerReply
{
    public bool Ok { get; set; }
    public string Message { get; set; } = "";
}

internal static class RemoteMultiplexBroker
{
    // 1.1 adds Sirocco/Ozma squad channels after the original 17 channels.
    // Keep the old catalog valid, while limiting every route to known game ports.
    internal static readonly int[] NativePorts = [7001, 10019, .. Enumerable.Range(20000, 19), 20181];
    private static readonly int[] RequiredPorts = [7001, 10019, .. Enumerable.Range(20000, 17), 20181];
    internal static bool SupportedPorts(int[]? ports) => ports is {Length:>=20 and <=22} &&
        ports.Distinct().Count()==ports.Length && RequiredPorts.All(ports.Contains) && ports.All(NativePorts.Contains);

    private sealed class Session(string ticket, RemoteEndpoint endpoint, RemoteProcessIdentity host,
        RemoteProcessIdentity bridge, string gamePath, int[] ports) : IDisposable
    {
        internal readonly string Ticket = ticket;
        internal readonly RemoteEndpoint Endpoint = endpoint;
        internal readonly RemoteProcessIdentity Host = host, Bridge = bridge;
        internal readonly string GamePath = gamePath;
        internal readonly HashSet<int> Ports = ports.ToHashSet();
        internal readonly CancellationTokenSource Stop = new();
        internal bool Owns(int pid)
        {
            if (!Host.Alive || !Bridge.Alive || Stop.IsCancellationRequested) return false;
            if (pid == Bridge.Id) return true;
            try {
                using var game = RemoteProcessIdentity.Open(pid, GamePath);
                return game.IsChildOf(Bridge) && game.Alive;
            }
            catch (Exception ex) when (RemoteProcessIdentity.Unavailable(ex) || ex is InvalidDataException) { return false; }
        }
        public void Dispose() { Stop.Cancel(); Host.Dispose(); Bridge.Dispose(); }
    }

    internal static async Task<int> RunAsync(string clientDirectory, string bridgePath)
    {
        if (!OperatingSystem.IsWindows()) return 1;
        string client = Path.GetFullPath(clientDirectory), gamePath = Path.Combine(client, "DNF.exe");
        var endpoint = JsonSerializer.Deserialize<RemoteEndpoint>(File.ReadAllBytes(Path.Combine(client, "remote100.json")), RemoteProtocol.Json)
            ?? throw new InvalidDataException("缺少多开服务器配置。");
        endpoint.Validate();
        Directory.CreateDirectory(Path.Combine(client, "runtime"));
        FileStream guard;
        try { guard = File.Open(Path.Combine(client, "runtime", "remote-broker-active.lock"), FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None); }
        catch (IOException) { return 1; }
        using (guard)
        using (var stop = new CancellationTokenSource()) {
            var sessions = new ConcurrentDictionary<string, Session>(StringComparer.Ordinal);
            var listeners = new List<TcpListener>();
            var accepting = new List<Task>();
            var active = new ConcurrentDictionary<long, Task>();
            long next = 0, idleSince = Environment.TickCount64;
            int connections = 0;
            void Track(Task task)
            {
                long id = Interlocked.Increment(ref next);
                active[id] = task;
                _ = task.ContinueWith(done => { active.TryRemove(id, out _); _ = done.Exception; },
                    CancellationToken.None, TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
            }
            void Log(string message)
            {
                try { lock (active) File.AppendAllText(Path.Combine(client, "runtime", "remote-broker.log"), $"{DateTime.Now:yyyy-MM-dd HH:mm:ss} {message}{Environment.NewLine}"); }
                catch (IOException) { }
            }
            async Task HandlePipe(NamedPipeServerStream pipe)
            {
                Session? session = null;
                using (pipe) try {
                    using var registration = CancellationTokenSource.CreateLinkedTokenSource(stop.Token);
                    registration.CancelAfter(TimeSpan.FromSeconds(5));
                    if (!RemoteProcessIdentity.GetNamedPipeClientProcessId(pipe.SafePipeHandle, out int hostPid)) return;
                    var request = await RemoteProtocol.ReadAsync<RemoteBrokerRequest>(pipe, registration.Token);
                    if (request.Action != "register" || request.Endpoint == null || !RemoteProtocol.IsSha256(request.Ticket) ||
                        !string.Equals(request.GamePath, gamePath, StringComparison.OrdinalIgnoreCase) ||
                        !SupportedPorts(request.Ports) ||
                        !SameEndpoint(request.Endpoint, endpoint) || sessions.Count >= 16)
                        throw new InvalidDataException("多开注册参数或资源不匹配。");
                    RemoteProcessIdentity? host = null, bridge = null;
                    try {
                        host = RemoteProcessIdentity.Open(hostPid, Environment.ProcessPath!);
                        bridge = RemoteProcessIdentity.Open(request.BridgePid, bridgePath);
                        if (!bridge.IsChildOf(host)) throw new InvalidDataException("多开组件进程归属不匹配。");
                        session = new Session(request.Ticket, endpoint, host, bridge, gamePath, request.Ports);
                        host = null; bridge = null;
                    }
                    finally { host?.Dispose(); bridge?.Dispose(); }
                    if (!sessions.TryAdd(session.Ticket, session)) throw new InvalidDataException("该多开会话已经登记。");
                    Interlocked.Exchange(ref idleSince, Environment.TickCount64);
                    Log($"registered host={hostPid} bridge={session.Bridge.Id}");
                    await RemoteProtocol.WriteAsync(pipe, new RemoteBrokerReply { Ok = true }, registration.Token);
                    var message = await RemoteProtocol.ReadAsync<RemoteBrokerRequest>(pipe, stop.Token);
                    if (message.Action == "unregister") {
                        sessions.TryRemove(session.Ticket, out _);
                        session.Stop.Cancel();
                        await RemoteProtocol.WriteAsync(pipe, new RemoteBrokerReply { Ok = true }, stop.Token);
                    }
                }
                catch (Exception ex) when (ex is IOException or InvalidDataException or OperationCanceledException or JsonException || RemoteProcessIdentity.Unavailable(ex)) {
                    Log("pipe closed " + ex.GetType().Name);
                    if (session == null && pipe.IsConnected) {
                        try { using var replyDeadline = new CancellationTokenSource(1000); await RemoteProtocol.WriteAsync(pipe, new RemoteBrokerReply { Message = "无法登记本次多开连接，请检查本机组件。" }, replyDeadline.Token); }
                        catch (Exception failure) when (failure is IOException or OperationCanceledException) { }
                    }
                }
                finally {
                    if (session != null) {
                        if (sessions.TryGetValue(session.Ticket, out var current) && ReferenceEquals(current, session)) sessions.TryRemove(session.Ticket, out _);
                        Log($"unregistered host={session.Host.Id} bridge={session.Bridge.Id}");
                        session.Dispose();
                    }
                    Interlocked.Exchange(ref idleSince, Environment.TickCount64);
                    Interlocked.Decrement(ref connections);
                }
            }
            async Task PipeLoop()
            {
                while (!stop.IsCancellationRequested) {
                    var pipe = new NamedPipeServerStream(RemoteBrokerClient.PipeName(client), PipeDirection.InOut, 32,
                        PipeTransmissionMode.Byte, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
                    try {
                        await pipe.WaitForConnectionAsync(stop.Token);
                        if (Interlocked.Increment(ref connections) > 24) { Interlocked.Decrement(ref connections); pipe.Dispose(); continue; }
                        Track(HandlePipe(pipe));
                    }
                    catch { pipe.Dispose(); throw; }
                }
            }
            async Task Forward(TcpClient socket, int port)
            {
                using (socket) try {
                    socket.NoDelay = true;
                    using var deadline = CancellationTokenSource.CreateLinkedTokenSource(stop.Token);
                    deadline.CancelAfter(TimeSpan.FromSeconds(15));
                    Session? session = null;
                    int owner = 0;
                    for (int attempt = 0; attempt < 8 && session == null; ++attempt) {
                        owner = RemoteProcessIdentity.SocketOwner(socket);
                        var candidates = sessions.Values.Where(s => s.Owns(owner)).Take(2).ToArray();
                        if (candidates.Length == 1) session = candidates[0];
                        if (candidates.Length > 1) return;
                        if (session == null) await Task.Delay(30, deadline.Token);
                    }
                    if (session == null || !session.Ports.Contains(port) || RemoteProcessIdentity.SocketOwner(socket) != owner) { Log($"refused port={port} owner={owner}"); return; }
                    using var lifetime = CancellationTokenSource.CreateLinkedTokenSource(stop.Token, session.Stop.Token);
                    using var setup = CancellationTokenSource.CreateLinkedTokenSource(deadline.Token, lifetime.Token);
                    using var remote = await RemoteTlsConnection.ConnectAsync(session.Endpoint, setup.Token);
                    await RemoteProtocol.WriteAsync(remote.Stream, new RemoteRequest { Action = "open", Ticket = session.Ticket, Port = port }, setup.Token);
                    var reply = await RemoteProtocol.ReadAsync<RemoteReply>(remote.Stream, setup.Token);
                    if (!reply.Ok) { Log($"server refused port={port} owner={owner}"); return; }
                    Log($"opened port={port} owner={owner} bridge={session.Bridge.Id}");
                    await RemoteProtocol.CopyDuplexAsync(socket.GetStream(), remote.Stream, lifetime.Token);
                }
                catch (Exception ex) when (ex is IOException or SocketException or OperationCanceledException or
                    System.Security.Authentication.AuthenticationException or ObjectDisposedException) { Log($"connection closed port={port} reason={ex.GetType().Name}"); }
            }
            async Task Accept(TcpListener listener)
            {
                while (!stop.IsCancellationRequested) {
                    var socket = await listener.AcceptTcpClientAsync(stop.Token);
                    if (active.Count > 512) { socket.Dispose(); continue; }
                    Track(Forward(socket, ((IPEndPoint)listener.LocalEndpoint).Port));
                }
            }
            async Task Idle()
            {
                while (!stop.IsCancellationRequested) {
                    await Task.Delay(1000, stop.Token);
                    if (!sessions.IsEmpty || Volatile.Read(ref connections) != 0) Interlocked.Exchange(ref idleSince, Environment.TickCount64);
                    else if (Environment.TickCount64 - Interlocked.Read(ref idleSince) >= 15000) { stop.Cancel(); return; }
                    foreach (var session in sessions.Values)
                        if (!session.Host.Alive || !session.Bridge.Alive) session.Stop.Cancel();
                }
            }
            try {
                foreach (int port in NativePorts) {
                    var listener = new TcpListener(IPAddress.Loopback, port) { ExclusiveAddressUse = true };
                    listener.Start(); listeners.Add(listener); accepting.Add(Accept(listener));
                }
                accepting.Add(PipeLoop()); accepting.Add(Idle());
                Log("ready");
                await Task.WhenAny(accepting);
                return stop.IsCancellationRequested ? 0 : 1;
            }
            catch (SocketException) { Log("native port already occupied"); return 1; }
            finally {
                stop.Cancel();
                foreach (var listener in listeners) listener.Stop();
                foreach (var session in sessions.Values) session.Stop.Cancel();
                try { await Task.WhenAll(accepting); } catch (Exception ex) when (ex is OperationCanceledException or SocketException or IOException or ObjectDisposedException) { }
                try { await Task.WhenAll(active.Values.ToArray()); } catch (Exception ex) when (ex is OperationCanceledException or IOException or ObjectDisposedException) { }
                Log("stopped");
            }
        }
    }

    private static bool SameEndpoint(RemoteEndpoint a, RemoteEndpoint b) => a.Host == b.Host && a.Port == b.Port &&
        string.Equals(a.CertificateSha256, b.CertificateSha256, StringComparison.OrdinalIgnoreCase) &&
        string.Equals(a.PvfSha256, b.PvfSha256, StringComparison.OrdinalIgnoreCase);
}

// Hold a process handle and creation time so a recycled PID cannot inherit a route.
// These checks read OS metadata, never the game's memory.
internal sealed class RemoteProcessIdentity : IDisposable
{
    private readonly Process process;
    internal int Id { get; }
    internal long Created { get; }
    private RemoteProcessIdentity(Process value) { process = value; Id = value.Id; Created = value.StartTime.ToUniversalTime().Ticks; _ = value.Handle; }
    internal bool Alive { get { try { return !process.HasExited && process.StartTime.ToUniversalTime().Ticks == Created; } catch (Exception ex) when (Unavailable(ex)) { return false; } } }
    internal static bool Unavailable(Exception ex) => ex is InvalidOperationException or Win32Exception or ArgumentException;
    internal static RemoteProcessIdentity Open(int pid, string path)
    {
        var process = Process.GetProcessById(pid);
        try {
            string expected=Path.GetFullPath(path);
            // The bridge can reply before the child's loader has initialized.
            // Query the OS image path without enumerating its user-mode modules.
            var image=new StringBuilder(32768);
            int length=image.Capacity;
            if(!QueryFullProcessImageName(process.SafeHandle,0,image,ref length))
                throw new Win32Exception(Marshal.GetLastWin32Error());
            string actual=image.ToString();
            if (process.HasExited || !string.Equals(actual, expected, StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException($"进程路径不匹配：pid={pid} expected={expected} actual={actual}。");
            return new RemoteProcessIdentity(process);
        }
        catch { process.Dispose(); throw; }
    }
    internal bool IsChildOf(RemoteProcessIdentity parent) => Alive && parent.Alive && Created >= parent.Created &&
        NtQueryInformationProcess(process.Handle, 0, out var info, Marshal.SizeOf<BasicInfo>(), out int length) == 0 &&
        length == Marshal.SizeOf<BasicInfo>() && info.Parent == parent.Id;
    public void Dispose() => process.Dispose();

    internal static int SocketOwner(TcpClient client)
    {
        if (client.Client.LocalEndPoint is not IPEndPoint server || client.Client.RemoteEndPoint is not IPEndPoint peer ||
            !IPAddress.IsLoopback(server.Address) || !IPAddress.IsLoopback(peer.Address)) return 0;
        int size = 0;
        if (GetTcpTable2(null, ref size, false) != 122) return 0;
        for (int attempt = 0; attempt < 3 && size is >= 4 and <= 16 * 1024 * 1024; ++attempt) {
            var bytes = new byte[size]; uint status = GetTcpTable2(bytes, ref size, false);
            if (status == 122) continue;
            if (status != 0 || size > bytes.Length) return 0;
            int count = BinaryPrimitives.ReadInt32LittleEndian(bytes);
            int width = Marshal.SizeOf<TcpRow>();
            if (count < 0 || count > (size - 4) / width) return 0;
            int owner = 0;
            for (int i = 0; i < count; ++i) {
                var row = MemoryMarshal.Read<TcpRow>(bytes.AsSpan(4 + i * width, width));
                static int Port(uint value) => BinaryPrimitives.ReverseEndianness((ushort)value);
                if (row.State != 5 || row.Local != 0x0100007f || row.Remote != 0x0100007f ||
                    Port(row.LocalPort) != peer.Port || Port(row.RemotePort) != server.Port) continue;
                if (owner != 0 || row.Owner <= 0) return 0;
                owner = row.Owner;
            }
            return owner;
        }
        return 0;
    }
    [StructLayout(LayoutKind.Sequential)] private struct TcpRow { public uint State, Local, LocalPort, Remote, RemotePort; public int Owner, Offload; }
    [StructLayout(LayoutKind.Sequential)] private struct BasicInfo { public nint Status, Peb, Affinity, Priority, Id, Parent; }
    [DllImport("kernel32.dll", SetLastError = true)] internal static extern bool GetNamedPipeServerProcessId(SafePipeHandle pipe, out int pid);
    [DllImport("kernel32.dll", SetLastError = true)] internal static extern bool GetNamedPipeClientProcessId(SafePipeHandle pipe, out int pid);
    [DllImport("kernel32.dll",EntryPoint="QueryFullProcessImageNameW",CharSet=CharSet.Unicode,SetLastError=true)]
    [return:MarshalAs(UnmanagedType.Bool)]
    private static extern bool QueryFullProcessImageName(SafeProcessHandle process,uint flags,StringBuilder image,ref int size);
    [DllImport("iphlpapi.dll", ExactSpelling = true)] private static extern uint GetTcpTable2([Out] byte[]? table, ref int size, bool sort);
    [DllImport("ntdll.dll", ExactSpelling = true)] private static extern int NtQueryInformationProcess(IntPtr handle, int kind, out BasicInfo info, int size, out int used);
}
