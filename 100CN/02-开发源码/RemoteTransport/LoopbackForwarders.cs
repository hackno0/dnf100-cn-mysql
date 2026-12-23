#nullable enable
using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Threading;
using System.Threading.Tasks;

namespace CN100.Transport;

// Owned by the paired 100 client helper for the lifetime of its game. Each
// connection is authenticated before any native game bytes leave this computer.
public sealed class LoopbackForwarders : IAsyncDisposable
{
    private readonly RemoteEndpoint endpoint;
    private readonly RemoteReply session;
    private readonly Func<TcpClient, bool> ownsClient;
    private readonly CancellationTokenSource stopping = new();
    private readonly List<TcpListener> listeners = new();
    private readonly ConcurrentDictionary<int, Task> active = new();
    private readonly List<Task> accepting = new();
    private int next;

    public LoopbackForwarders(RemoteEndpoint server, RemoteReply login, Func<TcpClient, bool> ownership)
    {
        endpoint = server;
        session = login;
        ownsClient = ownership ?? throw new ArgumentNullException(nameof(ownership));
        try {
            foreach (int port in session.Ports) {
                var listener = new TcpListener(IPAddress.Loopback, port);
                listener.ExclusiveAddressUse = true;
                listener.Start();
                listeners.Add(listener);
            }
            foreach (var listener in listeners) accepting.Add(AcceptAsync(listener));
        }
        catch {
            foreach (var listener in listeners) listener.Stop();
            stopping.Dispose();
            throw new IOException("100 本机连接端口正在使用，请先正常退出已有的 100 游戏和服务。");
        }
    }

    private async Task AcceptAsync(TcpListener listener)
    {
        try {
            while (!stopping.IsCancellationRequested) {
                var client = await listener.AcceptTcpClientAsync(stopping.Token);
                int id = Interlocked.Increment(ref next);
                Task task = ForwardAsync(client, ((IPEndPoint)listener.LocalEndpoint).Port);
                active[id] = task;
                _ = task.ContinueWith(completed => active.TryRemove(id, out var removed), CancellationToken.None,
                    TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
            }
        }
        catch (OperationCanceledException) when (stopping.IsCancellationRequested) { }
        catch (SocketException) when (stopping.IsCancellationRequested) { }
    }

    private async Task ForwardAsync(TcpClient client, int port)
    {
        using (client) {
            try {
                client.NoDelay = true;
                if (!ownsClient(client)) { await Task.Delay(30, stopping.Token); if (!ownsClient(client)) return; }
                using var deadline = CancellationTokenSource.CreateLinkedTokenSource(stopping.Token);
                deadline.CancelAfter(TimeSpan.FromSeconds(15));
                using var remote = await RemoteTlsConnection.ConnectAsync(endpoint, deadline.Token);
                await RemoteProtocol.WriteAsync(remote.Stream, new RemoteRequest {
                    Action = "open", Ticket = session.Ticket, Port = port
                }, deadline.Token);
                var reply = await RemoteProtocol.ReadAsync<RemoteReply>(remote.Stream, deadline.Token);
                if (!reply.Ok) return;
                await RemoteProtocol.CopyDuplexAsync(client.GetStream(), remote.Stream, stopping.Token);
            }
            catch (Exception ex) when (ex is IOException or SocketException or OperationCanceledException or
                System.Security.Authentication.AuthenticationException or ObjectDisposedException) { }
        }
    }

    public async ValueTask DisposeAsync()
    {
        stopping.Cancel();
        foreach (var listener in listeners) listener.Stop();
        await Task.WhenAll(accepting);
        await Task.WhenAll(active.Values.ToArray());
        stopping.Dispose();
    }
}
