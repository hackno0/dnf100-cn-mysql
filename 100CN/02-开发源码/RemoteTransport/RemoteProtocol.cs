#nullable enable
using System;
using System.Buffers.Binary;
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

namespace CN100.Transport;

// This framing carries only the authenticated transport setup. Original 100
// channel, game and member frames pass through unchanged after a successful open.
public static class RemoteProtocol
{
    public const int Version = 1;
    public const int MaximumJsonBytes = 8192;
    public static readonly JsonSerializerOptions Json = new() {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase, PropertyNameCaseInsensitive = true
    };

    public static bool ValidAccount(string? value) => value is { Length: >= 1 and <= 30 } &&
        value.All(c => c is >= 'a' and <= 'z' or >= '0' and <= '9' or '_' or '.' or '-');

    public static async Task<T> ReadAsync<T>(Stream stream, CancellationToken ct)
    {
        byte[] size = new byte[4];
        await stream.ReadExactlyAsync(size, ct);
        int count = BinaryPrimitives.ReadInt32LittleEndian(size);
        if (count is < 2 or > MaximumJsonBytes) throw new InvalidDataException("Invalid remote setup size.");
        byte[] body = new byte[count];
        try {
            await stream.ReadExactlyAsync(body, ct);
            return JsonSerializer.Deserialize<T>(body, Json) ?? throw new InvalidDataException("Empty remote setup.");
        }
        finally { CryptographicOperations.ZeroMemory(body); }
    }

    public static async Task WriteAsync<T>(Stream stream, T value, CancellationToken ct)
    {
        byte[] body = JsonSerializer.SerializeToUtf8Bytes(value, Json);
        try {
            if (body.Length > MaximumJsonBytes) throw new InvalidDataException("Remote setup exceeds its size limit.");
            byte[] size = new byte[4];
            BinaryPrimitives.WriteInt32LittleEndian(size, body.Length);
            await stream.WriteAsync(size, ct);
            await stream.WriteAsync(body, ct);
            await stream.FlushAsync(ct);
        }
        finally { CryptographicOperations.ZeroMemory(body); }
    }

    public static async Task CopyDuplexAsync(Stream first, Stream second, CancellationToken ct)
    {
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(ct);
        Task a = first.CopyToAsync(second, 32768, linked.Token);
        Task b = second.CopyToAsync(first, 32768, linked.Token);
        try { await Task.WhenAny(a, b); }
        finally { linked.Cancel(); }
        try { await Task.WhenAll(a, b); }
        catch (OperationCanceledException) when (linked.IsCancellationRequested) { }
    }

    public static bool IsSha256(string? value) => value is { Length: 64 } && value.All(Uri.IsHexDigit);
}

public sealed class RemoteRequest
{
    public int Version { get; set; } = RemoteProtocol.Version;
    public string Action { get; set; } = "";
    public string Account { get; set; } = "";
    public string Password { get; set; } = "";
    public string Ticket { get; set; } = "";
    public string PvfSha256 { get; set; } = "";
    public int Port { get; set; }
}

public sealed class RemoteReply
{
    public bool Ok { get; set; }
    public string Message { get; set; } = "";
    public int Version { get; set; } = RemoteProtocol.Version;
    public string Account { get; set; } = "";
    public string Ticket { get; set; } = "";
    public int[] Ports { get; set; } = Array.Empty<int>();
    public DateTimeOffset Expires { get; set; }
}

public sealed class RemoteEndpoint
{
    public string Host { get; set; } = "";
    public int Port { get; set; } = 18443;
    public string CertificateSha256 { get; set; } = "";
    public string PvfSha256 { get; set; } = "";

    public void Validate()
    {
        if (Uri.CheckHostName(Host) == UriHostNameType.Unknown || Port is < 1 or > 65535 ||
            !RemoteProtocol.IsSha256(CertificateSha256) || !RemoteProtocol.IsSha256(PvfSha256))
            throw new InvalidDataException("100 测试服务器连接配置无效。");
    }
}

public sealed class RemoteTlsConnection : IDisposable
{
    private readonly TcpClient tcp;
    public SslStream Stream { get; }
    private RemoteTlsConnection(TcpClient client, SslStream stream) { tcp = client; Stream = stream; }

    public static async Task<RemoteTlsConnection> ConnectAsync(RemoteEndpoint endpoint, CancellationToken ct)
    {
        endpoint.Validate();
        var tcp = new TcpClient { NoDelay = true };
        SslStream? tls = null;
        try {
            await tcp.ConnectAsync(endpoint.Host, endpoint.Port, ct);
            tls = new SslStream(tcp.GetStream(), false, (_, certificate, _, errors) => {
                if (certificate == null || (errors & (SslPolicyErrors.RemoteCertificateNotAvailable |
                    SslPolicyErrors.RemoteCertificateNameMismatch)) != 0) return false;
                // Explicitly trust this distribution's certificate, never an arbitrary
                // self-signed peer. Hostname and validity checks still apply.
                using var cert = X509CertificateLoader.LoadCertificate(certificate.GetRawCertData());
                DateTime now = DateTime.UtcNow;
                return now >= cert.NotBefore.ToUniversalTime() && now <= cert.NotAfter.ToUniversalTime() &&
                    CryptographicOperations.FixedTimeEquals(SHA256.HashData(cert.RawData),
                        Convert.FromHexString(endpoint.CertificateSha256));
            });
            await tls.AuthenticateAsClientAsync(new SslClientAuthenticationOptions {
                TargetHost = endpoint.Host, EnabledSslProtocols = SslProtocols.Tls12 | SslProtocols.Tls13
            }, ct);
            return new RemoteTlsConnection(tcp, tls);
        }
        catch { tls?.Dispose(); tcp.Dispose(); throw; }
    }

    public void Dispose() { Stream.Dispose(); tcp.Dispose(); }
}

public static class RemoteLoginClient
{
    public static async Task<RemoteReply> LoginAsync(RemoteEndpoint endpoint, string account, string password, CancellationToken ct)
    {
        using var connection = await RemoteTlsConnection.ConnectAsync(endpoint, ct);
        await RemoteProtocol.WriteAsync(connection.Stream, new RemoteRequest {
            Action = "login", Account = account, Password = password, PvfSha256 = endpoint.PvfSha256
        }, ct);
        var reply = await RemoteProtocol.ReadAsync<RemoteReply>(connection.Stream, ct);
        if (!reply.Ok) throw new InvalidDataException(reply.Message);
        if (reply.Version != RemoteProtocol.Version || reply.Account != account ||
            !RemoteProtocol.IsSha256(reply.Ticket) || reply.Expires <= DateTimeOffset.UtcNow ||
            reply.Ports.Length is < 3 or > 64 || reply.Ports.Distinct().Count() != reply.Ports.Length ||
            reply.Ports.Any(port => port is < 1 or > 65535))
            throw new InvalidDataException("100 测试服务器返回了无效的会话。");
        return reply;
    }

    public static async Task LogoutAsync(RemoteEndpoint endpoint, string ticket, CancellationToken ct)
    {
        using var connection = await RemoteTlsConnection.ConnectAsync(endpoint, ct);
        await RemoteProtocol.WriteAsync(connection.Stream, new RemoteRequest { Action = "logout", Ticket = ticket }, ct);
        _ = await RemoteProtocol.ReadAsync<RemoteReply>(connection.Stream, ct);
    }
}
