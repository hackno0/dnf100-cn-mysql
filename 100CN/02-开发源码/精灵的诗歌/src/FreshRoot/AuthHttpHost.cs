using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace FreshRoot;

public sealed class AuthHttpHost
{
	public const int Port = 5052;

	private const int MaxHeaderBytes = 16384;

	private const int MaxBodyBytes = 4096;

	private readonly CharStore _store;

	private readonly FileLog _log;

	private readonly AuthPending _pending;

	private TcpListener? _listener;
    private readonly IPAddress listenAddress;

	public AuthHttpHost(CharStore store, FileLog log, AuthPending pending,IPAddress? address=null)
	{
		_store = store;
		_log = log;
		_pending = pending;
        listenAddress=address??IPAddress.Loopback;
        if(!IPAddress.IsLoopback(listenAddress))throw new System.IO.InvalidDataException("Local authentication must bind loopback.");
	}

	// Bind synchronously. Do not mark the server ready while another app owns the login port.
	public Task RunAsync(CancellationToken ct)
	{
		_listener = new TcpListener(listenAddress, Port);
		_listener.Start();
		_log.Write($"auth-http listening {_listener.LocalEndpoint}");
		return AcceptAsync(ct);
	}

	private async Task AcceptAsync(CancellationToken ct)
	{
		var connections = new ConnectionTasks(_log, "auth-http", ct);
		try
		{
			while (!ct.IsCancellationRequested)
			{
				TcpClient client;
				try
				{
					client = await _listener.AcceptTcpClientAsync(ct);
				}
				catch (OperationCanceledException)
				{
					break;
				}
				catch (ObjectDisposedException)
				{
					break;
				}
				connections.Track(HandleAsync(client, ct));
			}
			await connections.DrainAsync();
		}
		catch (Exception ex4)
		{
			_log.Write("DIAG auth-http loop error: " + ex4.Message);
		}
		finally
		{
			try
			{
				_listener.Stop();
			}
			catch
			{
			}
		}
	}

	public void Stop()
	{
		try
		{
			_listener?.Stop();
		}
		catch
		{
		}
	}

	private async Task HandleAsync(TcpClient client, CancellationToken ct)
	{
		using (client)
		{
			using NetworkStream stream = client.GetStream();
			_ = 2;
			try
			{
				(string, string, byte[])? tuple = await ReadHttpRequestAsync(stream, ct);
				if (!tuple.HasValue)
				{
					return;
				}
				var (text, text2, body) = tuple.Value;
				if (text != "POST" || (text2 != "/auth/login" && text2 != "/auth/register"))
				{
					await WriteJsonAsync(stream, 404, new
					{
						ok = false,
						error = "not found"
					}, ct);
					return;
				}
				int status;
				object payload;
				if (text2 == "/auth/register")
				{
					(status, payload) = Register(body);
				}
				else
				{
					(status, payload) = Login(body, client.Client);
				}
				await WriteJsonAsync(stream, status, payload, ct);
			}
			catch (Exception ex)
			{
				_log.Write("DIAG auth-http handler error: " + ex.Message);
			}
		}
	}

	private (int Status, object Payload) Register(byte[] body)
	{
		var (text, password, _, text2) = ParseCredentials(body);
		if (text2 != null)
		{
			return (Status: 400, Payload: new
			{
				ok = false,
				error = text2
			});
		}
		if (_store.GetAccount(text).Exists)
		{
			_log.Write("DIAG auth-register account=" + text + " result=already-exists");
			return (Status: 409, Payload: new
			{
				ok = false,
				error = "账号已存在，请直接登录"
			});
		}
		_store.CreateAccount(text, password);
		_log.Write("DIAG auth-register account=" + text + " result=created");
		return (Status: 200, Payload: new
		{
			ok = true,
			account = text
		});
	}

	private (int Status, object Payload) Login(byte[] body, Socket? request)
	{
		var (text, password, mac, text2) = ParseCredentials(body);
		if (text2 != null)
		{
			return (Status: 400, Payload: new
			{
				ok = false,
				error = text2
			});
		}
		if (AuthPending.NormalizeMac(mac).Length == 0)
		{
			_log.Write("DIAG auth-login account=" + text + " result=missing-mac");
			return (Status: 400, Payload: new
			{
				ok = false,
				error = "需要本机 MAC，请更新登录器"
			});
		}
		var (flag, text3) = _store.GetAccount(text);
		if (!flag)
		{
			_log.Write("DIAG auth-login account=" + text + " result=unknown-account");
			return (Status: 401, Payload: new
			{
				ok = false,
				error = "账号不存在，请先注册"
			});
		}
		if (string.IsNullOrEmpty(text3) || !CharStore.CheckPassword(password, text3))
		{
			_log.Write("DIAG auth-login account=" + text + " result=wrong-password");
			return (Status: 401, Payload: new
			{
				ok = false,
				error = "密码不对"
			});
		}
		_log.Write($"DIAG auth-login account={text} mac={AuthPending.NormalizeMac(mac)} result=verified");
		_pending.Set(text, mac, SoloLogin.VerifiedBridge(request));
		return (Status: 200, Payload: new
		{
			ok = true,
			account = text
		});
	}

	private static (string Account, string Password, string Mac, string? Error) ParseCredentials(byte[] body)
	{
		string item = "";
		string text2;
		string text;
		try
		{
			using JsonDocument jsonDocument = JsonDocument.Parse(body);
			JsonElement rootElement = jsonDocument.RootElement;
			text = ((rootElement.TryGetProperty("account", out var value) && value.ValueKind == JsonValueKind.String) ? (value.GetString() ?? "") : "");
			text2 = ((rootElement.TryGetProperty("password", out var value2) && value2.ValueKind == JsonValueKind.String) ? (value2.GetString() ?? "") : "");
			item = ((rootElement.TryGetProperty("mac", out var value3) && value3.ValueKind == JsonValueKind.String) ? (value3.GetString() ?? "") : "");
		}
		catch (Exception)
		{
			return (Account: "", Password: "", Mac: "", Error: "bad json");
		}
		text = text.Trim();
		if (text.Length < 1 || text.Length > 30 || text.Any((char c) => c < '!' || c > '~'))
		{
			return (Account: "", Password: "", Mac: "", Error: "bad account");
		}
		if (string.IsNullOrEmpty(text2) || text2.Length > 64)
		{
			return (Account: "", Password: "", Mac: "", Error: "password required");
		}
		return (Account: text, Password: text2, Mac: item, Error: null);
	}

	private static async Task<(string Method, string Path, byte[] Body)?> ReadHttpRequestAsync(NetworkStream stream, CancellationToken ct)
	{
		List<byte> raw = new List<byte>();
		byte[] tmp = new byte[4096];
		int num;
		for (num = -1; num < 0; num = FindDoubleCrlf(raw))
		{
			if (raw.Count > 16384)
			{
				return null;
			}
			int num2 = await stream.ReadAsync(tmp, ct);
			if (num2 == 0)
			{
				return null;
			}
			raw.AddRange(new ArraySegment<byte>(tmp, 0, num2));
		}
		int bodyStart = num + 4;
		string text = Encoding.ASCII.GetString(raw.ToArray(), 0, num);
		string[] firstLine = text.Split(new string[1] { "\r\n" }, StringSplitOptions.None)[0].Split(' ');
		if (firstLine.Length < 2)
		{
			return null;
		}
		int contentLength = 0;
		foreach (string item2 in text.Split(new string[1] { "\r\n" }, StringSplitOptions.None).Skip(1))
		{
			int num3 = item2.IndexOf(':');
			if (num3 > 0 && item2.Substring(0, num3).Trim().Equals("Content-Length", StringComparison.OrdinalIgnoreCase))
			{
				int.TryParse(item2.Substring(num3 + 1).Trim(), out contentLength);
			}
		}
		if (contentLength < 0 || contentLength > 4096)
		{
			return null;
		}
		while (raw.Count - bodyStart < contentLength)
		{
			int num4 = await stream.ReadAsync(tmp, ct);
			if (num4 == 0)
			{
				return null;
			}
			raw.AddRange(new ArraySegment<byte>(tmp, 0, num4));
		}
		byte[] item = raw.Skip(bodyStart).Take(contentLength).ToArray();
		return (firstLine[0], firstLine[1], item);
	}

	private static int FindDoubleCrlf(List<byte> buf)
	{
		for (int i = 0; i + 3 < buf.Count; i++)
		{
			if (buf[i] == 13 && buf[i + 1] == 10 && buf[i + 2] == 13 && buf[i + 3] == 10)
			{
				return i;
			}
		}
		return -1;
	}

	private static async Task WriteJsonAsync(NetworkStream stream, int status, object payload, CancellationToken ct)
	{
		string s = JsonSerializer.Serialize(payload);
		byte[] body = Encoding.UTF8.GetBytes(s);
		string value = status switch
		{
			200 => "OK", 
			400 => "Bad Request", 
			401 => "Unauthorized", 
			404 => "Not Found", 
			_ => "OK", 
		};
		string s2 = $"HTTP/1.1 {status} {value}\r\nContent-Type: application/json\r\nContent-Length: {body.Length}\r\nConnection: close\r\n\r\n";
		await stream.WriteAsync(Encoding.ASCII.GetBytes(s2), ct);
		await stream.WriteAsync(body, ct);
	}
}
