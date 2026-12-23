#nullable enable
using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Security;
using System.Net.Sockets;
using System.Security.Authentication;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using CN100.Transport;

namespace FreshRoot;

public sealed class RemoteServerConfig
{
    public bool Enabled { get; set; }
    public int Port { get; set; } = 18443;
    public string BindAddress { get; set; } = "0.0.0.0";
    public string CertificatePath { get; set; } = "";
    public string PrivateKeyPath { get; set; } = "";
    public string PvfSha256 { get; set; } = "";
    public string ClientDirectory { get; set; } = "";
    public string NativeBindAddress { get; set; } = "127.0.0.1";
    public bool GmEnabled { get; set; }
    public bool RegistrationEnabled { get; set; }
    public int GmWebPort { get; set; } = 18081;
    public string GmCredentialPath { get; set; } = "";

    internal IPAddress NativeListenAddress {
        get {
            if(!IPAddress.TryParse(NativeBindAddress,out var address)||!IPAddress.IsLoopback(address)||
                address.AddressFamily!=AddressFamily.InterNetwork)
                throw new InvalidDataException("Native remote services must bind an IPv4 loopback address.");
            return address;
        }
    }
    internal IPAddress ListenAddress=>IPAddress.TryParse(BindAddress,out var address)?address:
        throw new InvalidDataException("Remote listen address must be an IP address.");

    internal void Validate()
    {
        if (!Enabled) return;
        _=NativeListenAddress;
        _=ListenAddress;
        if (Port is < 1 or > 65535 || GmWebPort is < 1 or > 65535 ||
            !RemoteProtocol.IsSha256(PvfSha256) || !File.Exists(CertificatePath) ||
            !File.Exists(PrivateKeyPath) || !Directory.Exists(ClientDirectory))
            throw new InvalidDataException("Remote server configuration is incomplete.");
        if (GmEnabled && !File.Exists(GmCredentialPath))
            throw new InvalidDataException("Remote GM credentials are required.");
    }
}

// The registry is private to this process. A matching MAC or source IP alone
// never authorizes a remote player; each local socket belongs to a TLS ticket.
internal sealed class RemotePeerRegistry
{
    internal sealed record Peer(string Account, string LeaseId, IPAddress Address, bool Reconnect);
    private readonly ConcurrentDictionary<(int Source, int Destination), Peer> peers = new();
    internal bool Add(int source, int destination, Peer peer) => peers.TryAdd((source, destination), peer);
    internal void Remove(int source, int destination) => peers.TryRemove((source, destination), out _);
    internal Peer? Find(Socket socket) => socket.RemoteEndPoint is IPEndPoint remote &&
        socket.LocalEndPoint is IPEndPoint local && IPAddress.IsLoopback(remote.Address) &&
        peers.TryGetValue((remote.Port, local.Port), out var peer) && peer.Address.Equals(remote.Address) ? peer : null;
}

internal sealed class RemoteGateway : IDisposable
{
    private sealed class Lease(string account, IPAddress address, DateTimeOffset expires)
    {
        internal readonly string Account = account;
        internal readonly IPAddress Address = address;
        internal readonly DateTimeOffset Expires = expires;
        internal readonly CancellationTokenSource Ended = new();
        internal int Active;
        internal int GameConnections;
    }
    private readonly RemoteServerConfig config;
    private readonly CharStore store;
    private readonly FileLog log;
    private readonly RemotePeerRegistry registry;
    private readonly HashSet<int> ports;
    private readonly HashSet<int> gamePorts;
    private readonly X509Certificate2 certificate;
    private readonly ConcurrentDictionary<string, Lease> leases = new(StringComparer.Ordinal);
    private readonly SemaphoreSlim capacity = new(192, 192);
    private readonly ConcurrentDictionary<string, (DateTimeOffset Start, int Count)> loginAttempts = new();

    internal RemoteGateway(RemoteServerConfig cfg, CharStore chars, FileLog logger, RemotePeerRegistry peers,
        IEnumerable<int> allowedPorts, IEnumerable<int> games)
    {
        config = cfg; store = chars; log = logger; registry = peers;
        ports = allowedPorts.ToHashSet(); gamePorts = games.ToHashSet();
        certificate = RemoteServerCertificate.Load(cfg.CertificatePath, cfg.PrivateKeyPath);
        if (ports.Contains(cfg.Port) || ports.Contains(cfg.GmWebPort))
            throw new InvalidDataException("Remote gateway port conflicts with a native service.");
    }

    internal async Task RunAsync(CancellationToken ct)
    {
        var listener = new TcpListener(config.ListenAddress, config.Port);
        listener.Start();
        var connections = new ConnectionTasks(log, "remote-gateway", ct);
        log.Write($"remote gateway ready port={config.Port} nativePorts={ports.Count}");
        try {
            while (!ct.IsCancellationRequested) {
                var client = await listener.AcceptTcpClientAsync(ct);
                if (!capacity.Wait(0)) { client.Dispose(); continue; }
                connections.Track(HandleAsync(client, ct));
            }
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { }
        finally {
            listener.Stop();
            foreach (var lease in leases.Values) lease.Ended.Cancel();
            await connections.DrainAsync();
        }
    }

    private bool AllowLogin(string address)
    {
        var now = DateTimeOffset.UtcNow;
        if (loginAttempts.Count > 4096)
            foreach (var old in loginAttempts.Where(x => now - x.Value.Start > TimeSpan.FromMinutes(2)))
                loginAttempts.TryRemove(old.Key, out _);
        var item = loginAttempts.AddOrUpdate(address, (now, 1), (_, previous) =>
            now - previous.Start >= TimeSpan.FromMinutes(1) ? (now, 1) : (previous.Start, previous.Count + 1));
        return item.Count <= 20;
    }

    private async Task HandleAsync(TcpClient client, CancellationToken ct)
    {
        using (client) {
            try {
                client.NoDelay = true;
                using var tls = new SslStream(client.GetStream(), false);
                using var setup = CancellationTokenSource.CreateLinkedTokenSource(ct);
                setup.CancelAfter(TimeSpan.FromSeconds(15));
                await tls.AuthenticateAsServerAsync(new SslServerAuthenticationOptions {
                    ServerCertificate = certificate, EnabledSslProtocols = SslProtocols.Tls12 | SslProtocols.Tls13
                }, setup.Token);
                var request = await RemoteProtocol.ReadAsync<RemoteRequest>(tls, setup.Token);
                if (request.Version != RemoteProtocol.Version) { await Deny(tls, "连接版本不匹配。", setup.Token); return; }
                if(request.Action=="register") {
                    string address=((IPEndPoint)client.Client.RemoteEndPoint!).Address.ToString();
                    if(!config.RegistrationEnabled){await Deny(tls,"服务器暂未开放注册。",setup.Token);return;}
                    if(!AllowLogin(address)){await Deny(tls,"尝试次数过多，请稍后再试。",setup.Token);return;}
                    if(!string.Equals(request.PvfSha256,config.PvfSha256,StringComparison.OrdinalIgnoreCase)){
                        await Deny(tls,"客户端资源与服务器不一致。",setup.Token);return;
                    }
                    var registered=store.RegisterRemoteAccount(request.Account,request.Password);
                    await RemoteProtocol.WriteAsync(tls,new RemoteReply{Ok=registered.Ok,Message=registered.Message,
                        Account=registered.Ok?request.Account:""},setup.Token);return;
                }
                if (request.Action == "login") {
                    string address = ((IPEndPoint)client.Client.RemoteEndPoint!).Address.ToString();
                    if (!AllowLogin(address)) { await Deny(tls, "尝试次数过多，请稍后再试。", setup.Token); return; }
                    if (!AccountCredentials.Verify(store, request.Account, request.Password)) {
                        log.Write("remote login rejected");
                        await Deny(tls, "账号或密码未通过验证。", setup.Token); return;
                    }
                    if (!string.Equals(request.PvfSha256, config.PvfSha256, StringComparison.OrdinalIgnoreCase)) {
                        await Deny(tls, "客户端资源与测试服务器不一致，请使用配套客户端。", setup.Token); return;
                    }
                    PruneLeases();
                    if (leases.Count >= 128) { await Deny(tls, "测试会话已满，请稍后再试。", setup.Token); return; }
                    string ticket = Convert.ToHexString(RandomNumberGenerator.GetBytes(32));
                    IPAddress ip;
                    do {
                        byte[] random = RandomNumberGenerator.GetBytes(3);
                        ip = new IPAddress(new byte[] { 127, (byte)(64 + random[0] % 63), random[1], (byte)(1 + random[2] % 253) });
                    } while (leases.Values.Any(l => l.Address.Equals(ip)));
                    var lease = new Lease(request.Account, ip, DateTimeOffset.UtcNow.AddHours(8));
                    leases[ticket] = lease;
                    await RemoteProtocol.WriteAsync(tls, new RemoteReply { Ok = true, Account = lease.Account,
                        Ticket = ticket, Expires = lease.Expires, Ports = ports.Order().ToArray() }, setup.Token);
                    log.Write("remote login verified account=" + request.Account);
                    return;
                }
                if (!RemoteProtocol.IsSha256(request.Ticket) || !leases.TryGetValue(request.Ticket, out var current) ||
                    current.Expires <= DateTimeOffset.UtcNow || current.Ended.IsCancellationRequested) {
                    await Deny(tls, "登录会话已失效，请重新登录。", setup.Token); return;
                }
                if (request.Action == "logout") {
                    if (leases.TryRemove(request.Ticket, out var removed)) removed.Ended.Cancel();
                    await RemoteProtocol.WriteAsync(tls, new RemoteReply { Ok = true }, setup.Token); return;
                }
                if (request.Action != "open" || !ports.Contains(request.Port) || Interlocked.Increment(ref current.Active) > 32) {
                    if (request.Action == "open" && ports.Contains(request.Port)) Interlocked.Decrement(ref current.Active);
                    await Deny(tls, "连接目标不可用。", setup.Token); return;
                }
                try { await OpenAsync(tls, request.Port, request.Ticket, current, setup.Token, ct); }
                finally { Interlocked.Decrement(ref current.Active); }
            }
            catch (Exception ex) when (ex is IOException or SocketException or AuthenticationException or
                OperationCanceledException or JsonException or InvalidDataException or ObjectDisposedException) {
                if (!ct.IsCancellationRequested) log.Write("remote connection closed type=" + ex.GetType().Name);
            }
            finally { capacity.Release(); }
        }
    }

    private async Task OpenAsync(SslStream tls, int port, string leaseId, Lease lease, CancellationToken setup, CancellationToken ct)
    {
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(ct, lease.Ended.Token);
        linked.CancelAfter(lease.Expires - DateTimeOffset.UtcNow);
        using var local = new TcpClient(new IPEndPoint(lease.Address, 0)) { NoDelay = true };
        int source = ((IPEndPoint)local.Client.LocalEndPoint!).Port;
        bool reconnect = gamePorts.Contains(port) && Interlocked.Increment(ref lease.GameConnections) > 1;
        if (!registry.Add(source, port, new RemotePeerRegistry.Peer(lease.Account, leaseId, lease.Address, reconnect)))
            throw new IOException("Remote local socket collision.");
        try {
            await local.ConnectAsync(config.NativeListenAddress, port, setup);
            await RemoteProtocol.WriteAsync(tls, new RemoteReply { Ok = true }, setup);
            await RemoteProtocol.CopyDuplexAsync(tls, local.GetStream(), linked.Token);
        }
        finally { registry.Remove(source, port); }
    }

    private void PruneLeases()
    {
        foreach (var pair in leases.Where(x => x.Value.Expires <= DateTimeOffset.UtcNow || x.Value.Ended.IsCancellationRequested))
            if (leases.TryRemove(pair.Key, out var old)) old.Ended.Cancel();
    }
    private static Task Deny(Stream stream, string message, CancellationToken ct) =>
        RemoteProtocol.WriteAsync(stream, new RemoteReply { Message = message }, ct);
    public void Dispose() { certificate.Dispose(); capacity.Dispose(); foreach (var lease in leases.Values) lease.Ended.Dispose(); }
}
