using System;
using System.Buffers.Binary;
using System.IO;
using System.IO.Pipes;
using System.Runtime.Versioning;
using System.Security.AccessControl;
using System.Security.Cryptography;
using System.Security.Principal;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Win32.SafeHandles;

namespace FreshRoot;

public sealed class GmPipeHost
{
	private sealed record GmRequest(string Operation, JsonElement Payload);

	private sealed record GmReply(bool Success, object? Data, string? Error);

	private const int MaxRequestBytes = 65536;

	private const int MaxResponseBytes = 8388608;

	private static readonly JsonSerializerOptions Json = new JsonSerializerOptions(JsonSerializerDefaults.Web);

	private readonly string _root;

	private readonly GmApplication _app;

	private readonly FileLog _log;

	private readonly CancellationTokenSource _stopped = new CancellationTokenSource();

	private Task? _loop;

    // Dedicated local sign-in, never dispatched as a GM action.
    internal Func<SafePipeHandle, JsonElement, bool>? ProfileLogin { get; init; }
    internal Func<SafePipeHandle, JsonElement, bool>? LauncherLogin { get; init; }

	public string StorePath => Path.Combine(_root, "state", "store.json");

	public GmPipeHost(string root, GmApplication app, FileLog log)
	{
		_root = root;
		_app = app;
		_log = log;
	}

	public static string PipeName(string storePath)
	{
		string s = Path.GetFullPath(storePath).ToUpperInvariant();
		return "DNF100-GM-" + Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(s))).Substring(0, 24);
	}

	public void Start()
	{
		if (!OperatingSystem.IsWindows())
		{
			_log.Write("gm pipe skipped: named pipes are Windows-only (this host is not Windows)");
		}
		else
		{
			_loop = LoopAsync(_stopped.Token);
		}
	}

	public async Task StopAsync()
	{
		_stopped.Cancel();
		if (_loop != null)
		{
			try
			{
				await _loop;
			}
			catch (OperationCanceledException)
			{
			}
		}
		_stopped.Dispose();
	}

	[SupportedOSPlatform("windows")]
	private NamedPipeServerStream CreatePipe()
	{
		SecurityIdentifier securityIdentifier = WindowsIdentity.GetCurrent().User ?? throw new UnauthorizedAccessException("Missing Windows user SID.");
		PipeSecurity pipeSecurity = new PipeSecurity();
		pipeSecurity.SetOwner(securityIdentifier);
		pipeSecurity.AddAccessRule(new PipeAccessRule(securityIdentifier, PipeAccessRights.FullControl, AccessControlType.Allow));
		return NamedPipeServerStreamAcl.Create(PipeName(StorePath), PipeDirection.InOut, 1, PipeTransmissionMode.Byte, PipeOptions.None, 4096, 4096, pipeSecurity);
	}

	[SupportedOSPlatform("windows")]
	private async Task LoopAsync(CancellationToken ct)
	{
		NamedPipeServerStream pipe;
		try
		{
			pipe = CreatePipe();
		}
		catch (Exception ex)
		{
			_log.Write("gm pipe unavailable: " + ex.Message);
			return;
		}
		try
		{
			while (!ct.IsCancellationRequested)
			{
				using (pipe)
				{
					_ = 1;
					try
					{
						await pipe.WaitForConnectionAsync(ct);
						await HandleOneAsync(pipe, ct);
					}
					catch (OperationCanceledException) when (ct.IsCancellationRequested)
					{
						break;
					}
					catch (Exception ex3) when ((ex3 is IOException || ex3 is OperationCanceledException || ex3 is UnauthorizedAccessException || ex3 is JsonException || ex3 is InvalidDataException) ? true : false)
					{
						_log.Write("gm connection closed: " + ex3.Message);
					}
				}
				if (!ct.IsCancellationRequested)
				{
					pipe = CreatePipe();
				}
			}
		}
		catch (OperationCanceledException) when (ct.IsCancellationRequested)
		{
		}
		catch (Exception ex5)
		{
			_log.Write("gm pipe listener stopped: " + ex5.Message);
		}
		finally
		{
			pipe.Dispose();
		}
	}

	private async Task HandleOneAsync(NamedPipeServerStream pipe, CancellationToken ct)
	{
		using CancellationTokenSource deadline = CancellationTokenSource.CreateLinkedTokenSource(ct);
		deadline.CancelAfter(TimeSpan.FromSeconds(15L));
        byte[] frame = await ReadFrameAsync(pipe, MaxRequestBytes, deadline.Token);
        GmRequest gmRequest;
        try { gmRequest = JsonSerializer.Deserialize<GmRequest>(frame, Json) ?? throw new InvalidDataException("Empty GM request."); }
        finally { CryptographicOperations.ZeroMemory(frame); }
		if (string.IsNullOrWhiteSpace(gmRequest.Operation))
		{
			throw new InvalidDataException("GM request needs an operation.");
		}
		GmReply value;
        if (gmRequest.Operation == "launcher-login")
        {
            bool ok = false;
            try { ok = LauncherLogin?.Invoke(pipe.SafePipeHandle, gmRequest.Payload) == true; }
            catch (Exception ex) { _log.Write("launcher verification failed: " + ex.GetType().Name); }
            _log.Write(ok ? "launcher verified" : "launcher rejected");
            value = new GmReply(ok, new { verified = ok }, ok ? null : "账号、密码或 100 启动来源未通过验证。");
            await WriteFrameAsync(pipe, JsonSerializer.SerializeToUtf8Bytes(value, Json), MaxResponseBytes, deadline.Token);
            return;
        }
        if (gmRequest.Operation == "solo-profile-login")
        {
            bool ok = false;
            try { ok = ProfileLogin?.Invoke(pipe.SafePipeHandle, gmRequest.Payload) == true; }
            catch (Exception ex) { _log.Write("solo-profile verification failed: " + ex.GetType().Name); }
            _log.Write(ok ? "solo-profile verified" : "solo-profile rejected");
            value = new GmReply(ok, new { verified = ok }, ok ? null : "本机存档或启动来源未通过验证。");
            await WriteFrameAsync(pipe, JsonSerializer.SerializeToUtf8Bytes(value, Json), MaxResponseBytes, deadline.Token);
            return;
        }
		try
		{
			object? data = await _app.Dispatch(gmRequest.Operation, gmRequest.Payload.Clone());
			_log.Write("gm " + gmRequest.Operation + " ok");
			value = new GmReply(Success: true, data, null);
		}
		catch (Exception ex)
		{
			_log.Write("gm " + gmRequest.Operation + " error=" + ex.Message);
			value = new GmReply(Success: false, null, ex.Message);
		}
		deadline.CancelAfter(TimeSpan.FromSeconds(15L));
		await WriteFrameAsync(pipe, JsonSerializer.SerializeToUtf8Bytes(value, Json), 8388608, deadline.Token);
	}

	private static async Task<byte[]> ReadFrameAsync(Stream stream, int maxBytes, CancellationToken ct)
	{
		byte[] lenBuf = new byte[4];
		await ReadExactAsync(stream, lenBuf, ct);
		int num = BinaryPrimitives.ReadInt32LittleEndian(lenBuf);
		if (num <= 0 || num > maxBytes)
		{
			throw new InvalidDataException($"GM frame length {num} out of range (max {maxBytes}).");
		}
		byte[] body = new byte[num];
		await ReadExactAsync(stream, body, ct);
		return body;
	}

	private static async Task WriteFrameAsync(Stream stream, byte[] body, int maxBytes, CancellationToken ct)
	{
		if (body.Length > maxBytes)
		{
			throw new InvalidDataException($"GM reply too large: {body.Length} bytes (max {maxBytes}).");
		}
		byte[] array = new byte[4];
		BinaryPrimitives.WriteInt32LittleEndian(array, body.Length);
		await stream.WriteAsync(array, ct);
		await stream.WriteAsync(body, ct);
		await stream.FlushAsync(ct);
	}

	private static async Task ReadExactAsync(Stream stream, byte[] buf, CancellationToken ct)
	{
		int num;
		for (int read = 0; read < buf.Length; read += num)
		{
			num = await stream.ReadAsync(buf.AsMemory(read), ct);
			if (num == 0)
			{
				throw new IOException("GM connection closed mid-frame.");
			}
		}
	}
}
