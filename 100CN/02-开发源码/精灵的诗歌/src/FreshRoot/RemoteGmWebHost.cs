#nullable enable
using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Security;
using System.Net.Sockets;
using System.Reflection;
using System.Security.Authentication;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using CN100.Transport;

namespace FreshRoot;

internal sealed class RemoteGmWebHost : IDisposable
{
    private sealed record Credential(string Username, string PasswordHash);
    private sealed record Session(string Operator, string Csrf, DateTimeOffset Expires);
    private sealed record Request(string Method, string Path, Dictionary<string, string> Headers, byte[] Body);
    private sealed record Receipt(string Operator, string Digest, string State, DateTimeOffset Created, object? Response);
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);
    private static readonly HashSet<string> Reads = new(StringComparer.Ordinal) {
        "status", "characters", "accounts", "gold-status", "cera-status", "fatigue-status", "inbox", "quests",
        "events-status", "gm-panel", "gm-counts", "gm-gear", "gm-history", "item-options", "quest-ticket-list", "receipt",
        "full-receipt", "quest-preview", "task-list"
    };
    private static readonly HashSet<string> Writes = new(StringComparer.Ordinal) {
        "create-account", "gold", "cera", "fatigue", "level", "mail", "gm-panel-edit", "quest-dungeons",
        "quest-complete", "quest-uncomplete", "events-update", "gm-count-set", "gm-count-reset", "gm-gear-set", "gm-undo", "quest-ticket-send",
        "quest-level", "full-prepare", "full-mail", "task-edit"
    };
    private readonly RemoteServerConfig config;
    private readonly GmApplication app;
    private readonly CharStore store;
    private readonly FileLog log;
    private readonly Credential credential;
    private readonly X509Certificate2 certificate;
    private readonly ConcurrentDictionary<string, Session> sessions = new(StringComparer.Ordinal);
    private readonly ConcurrentDictionary<string, (DateTimeOffset Start, int Count)> attempts = new();
    private readonly SemaphoreSlim capacity = new(32, 32);
    private readonly SemaphoreSlim writes = new(1, 1);

    internal RemoteGmWebHost(RemoteServerConfig cfg, GmApplication gm, CharStore chars, FileLog logger)
    {
        config = cfg; app = gm; store = chars; log = logger;
        credential = JsonSerializer.Deserialize<Credential>(File.ReadAllBytes(cfg.GmCredentialPath), Json)
            ?? throw new InvalidDataException("Missing GM credential.");
        if (!RemoteProtocol.ValidAccount(credential.Username) || string.IsNullOrWhiteSpace(credential.PasswordHash))
            throw new InvalidDataException("Invalid GM credential configuration.");
        certificate = RemoteServerCertificate.Load(cfg.CertificatePath, cfg.PrivateKeyPath);
    }

    internal async Task RunAsync(CancellationToken ct)
    {
        var listener = new TcpListener(config.ListenAddress, config.GmWebPort);
        listener.Start();
        var connections = new ConnectionTasks(log, "gm-web", ct);
        log.Write("GM web ready port=" + config.GmWebPort);
        try {
            while (!ct.IsCancellationRequested) {
                var client = await listener.AcceptTcpClientAsync(ct);
                if (!capacity.Wait(0)) { client.Dispose(); continue; }
                connections.Track(HandleAsync(client, ct));
            }
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { }
        finally { listener.Stop(); await connections.DrainAsync(); }
    }

    private async Task HandleAsync(TcpClient client, CancellationToken ct)
    {
        using (client) {
            try {
                client.NoDelay = true;
                using var deadline = CancellationTokenSource.CreateLinkedTokenSource(ct);
                deadline.CancelAfter(TimeSpan.FromSeconds(30));
                using var tls = new SslStream(client.GetStream(), false);
                await tls.AuthenticateAsServerAsync(new SslServerAuthenticationOptions {
                    ServerCertificate = certificate, EnabledSslProtocols = SslProtocols.Tls12 | SslProtocols.Tls13
                }, deadline.Token);
                var request = await ReadRequestAsync(tls, deadline.Token);
                string cookie = "";
                if (request.Headers.TryGetValue("cookie", out var cookies))
                    cookie = cookies.Split(';').Select(x => x.Trim()).FirstOrDefault(x => x.StartsWith("CN100GM=", StringComparison.Ordinal))?[8..] ?? "";
                Session? session = null;
                if (cookie.Length == 64 && sessions.TryGetValue(cookie, out var found) && found.Expires > DateTimeOffset.UtcNow) session = found;
                if (request.Method == "GET" && request.Path is "/" or "/app.js" or "/management.js" or "/app.css") {
                    string resource = request.Path switch { "/" => "index.html", "/app.js" => "app.js", "/management.js" => "management.js", _ => "app.css" };
                    using var file = Assembly.GetExecutingAssembly().GetManifestResourceStream("FreshRoot.RemoteGm." + resource)
                        ?? throw new FileNotFoundException("GM web resource missing.");
                    using var bytes = new MemoryStream(); await file.CopyToAsync(bytes, deadline.Token);
                    await Respond(tls, 200, bytes.ToArray(), resource.EndsWith("html") ? "text/html; charset=utf-8" :
                        resource.EndsWith("js") ? "text/javascript; charset=utf-8" : "text/css; charset=utf-8", "", deadline.Token); return;
                }
                if (request.Method == "GET" && request.Path == "/api/session") {
                    await JsonReply(tls, session == null ? 401 : 200, session == null ? new { ok = false } :
                        (object)new { ok = true, username = session.Operator, csrf = session.Csrf }, "", deadline.Token); return;
                }
                if (request.Method != "POST" || !SameOrigin(request)) {
                    await JsonReply(tls, 403, new { ok = false, error = "请求来源无效。" }, "", deadline.Token); return;
                }
                using var json = JsonDocument.Parse(request.Body);
                var body = json.RootElement;
                if (request.Path == "/api/session") {
                    string ip = ((IPEndPoint)client.Client.RemoteEndPoint!).Address.ToString();
                    var now = DateTimeOffset.UtcNow;
                    if (attempts.Count > 4096) foreach (var old in attempts.Where(x => now - x.Value.Start > TimeSpan.FromMinutes(2))) attempts.TryRemove(old.Key, out _);
                    var count = attempts.AddOrUpdate(ip, (now, 1), (_, old) => now - old.Start >= TimeSpan.FromMinutes(1) ? (now, 1) : (old.Start, old.Count + 1));
                    string user = body.GetProperty("username").GetString() ?? "";
                    string password = body.GetProperty("password").GetString() ?? "";
                    if (count.Count > 12 || user != credential.Username || password.Length is < 1 or > 128 ||
                        !CharStore.CheckPassword(password, credential.PasswordHash)) {
                        await JsonReply(tls, 401, new { ok = false, error = "管理账号或密码未通过验证。" }, "", deadline.Token); return;
                    }
                    foreach (var old in sessions.Where(x => x.Value.Expires <= now)) sessions.TryRemove(old.Key, out _);
                    if (sessions.Count >= 32) { await JsonReply(tls, 429, new { ok = false, error = "管理会话已满。" }, "", deadline.Token); return; }
                    cookie = Convert.ToHexString(RandomNumberGenerator.GetBytes(32));
                    session = new(user, Convert.ToHexString(RandomNumberGenerator.GetBytes(32)), now.AddHours(2));
                    sessions[cookie] = session;
                    log.Write("GM web login operator=" + user);
                    await JsonReply(tls, 200, new { ok = true, username = user, csrf = session.Csrf },
                        "Set-Cookie: CN100GM=" + cookie + "; Path=/; Secure; HttpOnly; SameSite=Strict; Max-Age=7200\r\n", deadline.Token); return;
                }
                if (session == null) { await JsonReply(tls, 401, new { ok = false, error = "请先登录管理账号。" }, "", deadline.Token); return; }
                if (!request.Headers.TryGetValue("x-csrf-token", out var csrf) || csrf != session.Csrf) {
                    await JsonReply(tls, 403, new { ok = false, error = "管理会话校验失败，请刷新。" }, "", deadline.Token); return;
                }
                if (request.Path == "/api/logout") {
                    sessions.TryRemove(cookie, out _);
                    await JsonReply(tls, 200, new { ok = true }, "Set-Cookie: CN100GM=; Path=/; Secure; HttpOnly; SameSite=Strict; Max-Age=0\r\n", deadline.Token); return;
                }
                if (request.Path != "/api/command") { await JsonReply(tls, 404, new { ok = false }, "", deadline.Token); return; }
                object response;
                try { response = await CommandAsync(session.Operator, body); }
                catch (Exception ex) {
                    log.Write("GM web action rejected type=" + ex.GetType().Name);
                    response = new { ok = false, error = ex is InvalidDataException or ArgumentException ? ex.Message : "操作结果需要核对，请刷新角色和操作回执。" };
                }
                await JsonReply(tls, 200, response, "", deadline.Token);
            }
            catch (Exception ex) when (ex is IOException or AuthenticationException or SocketException or OperationCanceledException or
                JsonException or InvalidDataException or KeyNotFoundException or InvalidOperationException or FormatException) {
                if (!ct.IsCancellationRequested) log.Write("GM web connection closed type=" + ex.GetType().Name);
            }
            finally { capacity.Release(); }
        }
    }

    private async Task<object> CommandAsync(string actor, JsonElement body)
    {
        string operation = body.GetProperty("operation").GetString() ?? "";
        var payload = body.TryGetProperty("payload", out var value) ? value.Clone() : JsonSerializer.SerializeToElement(new { });
        if (Reads.Contains(operation)) return new { ok = true, data = operation == "accounts" ? store.ListAccountSummaries() : await app.Dispatch(operation, payload) };
        if (!Writes.Contains(operation)) throw new InvalidDataException("该远程管理操作未开放。");
        if (!body.TryGetProperty("requestId", out var id) || !Guid.TryParse(id.GetString(), out var parsed))
            throw new InvalidDataException("写操作必须包含本次操作编号。");
        string key = "remote-gm-" + parsed.ToString("N");
        string digest = Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(new { operation, payload }, Json)));
        await writes.WaitAsync();
        try {
            byte[]? previous = store.ReadNativeDocument(key);
            if (previous != null) {
                var receipt = JsonSerializer.Deserialize<Receipt>(previous, Json) ?? throw new InvalidDataException("管理回执损坏。");
                if (receipt.Operator != actor || receipt.Digest != digest) throw new InvalidDataException("操作编号已被其他内容使用。");
                if (receipt.State != "completed") throw new InvalidDataException("该操作已有待核对记录，请核对实际资产后处理，系统不会重复执行。");
                return receipt.Response ?? throw new InvalidDataException("管理回执缺少结果。");
            }
            var started = new Receipt(actor, digest, "pending", DateTimeOffset.UtcNow, null);
            store.SaveNativeDocument(key, JsonSerializer.SerializeToUtf8Bytes(started, Json));
            object response;
            try {
                object? data;
                if (operation == "create-account") {
                    string account = payload.GetProperty("account").GetString() ?? "";
                    string password = payload.GetProperty("password").GetString() ?? "";
                    if (!AccountCredentials.Valid(account, password)) throw new InvalidDataException("账号或密码格式无效。");
                    if (store.GetAccount(account).Exists) throw new InvalidDataException("账号已存在。");
                    if (!store.CreateAccount(account, password)) throw new InvalidDataException("账号未能创建。");
                    data = new { accountId = account, created = true };
                }
                else data = await app.Dispatch(operation, payload);
                response = new { ok = true, data, requestId = parsed.ToString("N") };
            }
            catch (Exception ex) {
                log.Write("GM web action failed operator=" + actor + " operation=" + operation + " id=" + parsed.ToString("N") + " type=" + ex.GetType().Name);
                // Pending remains durable. A process crash or uncertain commit must
                // never turn into an automatic second currency or mail grant.
                throw new InvalidDataException(ex is InvalidDataException or ArgumentException ? ex.Message : "操作未确认完成，请核对资产和回执。", ex);
            }
            store.SaveNativeDocument(key, JsonSerializer.SerializeToUtf8Bytes(started with { State = "completed", Response = response }, Json));
            log.Write("GM web action operator=" + actor + " operation=" + operation + " id=" + parsed.ToString("N"));
            return response;
        }
        finally { writes.Release(); }
    }

    private static bool SameOrigin(Request request) =>
        request.Headers.TryGetValue("content-type", out var type) && type.Split(';')[0].Trim() == "application/json" &&
        (!request.Headers.TryGetValue("origin", out var origin) ||
         (Uri.TryCreate(origin, UriKind.Absolute, out var uri) && uri.Scheme == "https" &&
          request.Headers.TryGetValue("host", out var host) && uri.Authority.Equals(host, StringComparison.OrdinalIgnoreCase)));

    private static async Task<Request> ReadRequestAsync(Stream stream, CancellationToken ct)
    {
        var header = new List<byte>();
        byte[] one = new byte[1];
        while (header.Count < 16384) {
            await stream.ReadExactlyAsync(one, ct); header.Add(one[0]);
            int n = header.Count;
            if (n >= 4 && header[n - 4] == 13 && header[n - 3] == 10 && header[n - 2] == 13 && header[n - 1] == 10) break;
        }
        if (header.Count >= 16384) throw new InvalidDataException("HTTP headers too large.");
        var lines = Encoding.ASCII.GetString(header.ToArray()).Split("\r\n", StringSplitOptions.None);
        var first = lines[0].Split(' ');
        if (first.Length != 3 || first[2] != "HTTP/1.1") throw new InvalidDataException("Invalid HTTP request.");
        var fields = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (string line in lines.Skip(1).Where(x => x.Length > 0)) {
            int colon = line.IndexOf(':');
            if (colon < 1 || !fields.TryAdd(line[..colon].Trim(), line[(colon + 1)..].Trim())) throw new InvalidDataException("Invalid duplicate HTTP header.");
        }
        if (fields.ContainsKey("transfer-encoding")) throw new InvalidDataException("Unsupported transfer encoding.");
        int length = fields.TryGetValue("content-length", out var size) ? int.Parse(size) : 0;
        if (length is < 0 or > 65536) throw new InvalidDataException("HTTP body too large.");
        byte[] body = new byte[length]; await stream.ReadExactlyAsync(body, ct);
        return new Request(first[0], first[1], fields, body);
    }
    private static Task JsonReply(Stream stream, int status, object value, string extra, CancellationToken ct) =>
        Respond(stream, status, JsonSerializer.SerializeToUtf8Bytes(value, Json), "application/json; charset=utf-8", extra, ct);
    private static async Task Respond(Stream stream, int status, byte[] body, string type, string extra, CancellationToken ct)
    {
        if (body.Length > 8388608) throw new InvalidDataException("GM response too large.");
        string header = $"HTTP/1.1 {status} Response\r\nContent-Type: {type}\r\nContent-Length: {body.Length}\r\nConnection: close\r\nCache-Control: no-store\r\nX-Content-Type-Options: nosniff\r\nContent-Security-Policy: default-src 'none'; script-src 'self'; style-src 'self'; connect-src 'self'; img-src data:; frame-ancestors 'none'; base-uri 'none'; form-action 'self'\r\n" + extra + "\r\n";
        await stream.WriteAsync(Encoding.ASCII.GetBytes(header), ct); await stream.WriteAsync(body, ct);
    }
    public void Dispose() { certificate.Dispose(); capacity.Dispose(); writes.Dispose(); }
}
