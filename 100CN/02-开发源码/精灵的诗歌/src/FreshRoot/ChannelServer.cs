using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Net.Sockets;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace FreshRoot;

public sealed class ChannelServer
{
	private readonly AppConfig _cfg;

	private readonly ChannelTable _table;

	private readonly FileLog _log;

	private readonly Func<ChanDef, uint> _online;

	private static readonly Encoding Gbk = Encoding.GetEncoding("GBK");

	public ChannelServer(AppConfig cfg, ChannelTable table, FileLog log, Func<ChanDef, uint> online)
	{
		_cfg = cfg;
		_table = table;
		_log = log;
		_online = online;
	}

	public static byte[] Envelope(byte type, byte[] body)
	{
		byte[] array = new byte[11 + body.Length];
		array[0] = 124;
		array[1] = type;
		BinaryPrimitives.WriteInt32LittleEndian(array.AsSpan(2), array.Length);
		array[10] = 1;
		body.CopyTo(array, 11);
		return array;
	}

	public static byte[] Protect(byte[] plain, string key)
	{
		return Wire.ZlibCompress(Wire.AesEcbEncryptZeroPadded(plain, key));
	}

	public static byte[] Unprotect(byte[] blob, string key)
	{
		return Wire.AesEcbDecryptZeroPadded(Wire.ZlibDecompress(blob), key);
	}

	public async Task RunAsync(TcpListener listener, CancellationToken ct)
	{
		var connections = new ConnectionTasks(_log, "channel", ct);
		while (!ct.IsCancellationRequested)
		{
			TcpClient client;
			try
			{
				client = await listener.AcceptTcpClientAsync(ct);
			}
			catch (OperationCanceledException)
			{
				break;
			}
			connections.Track(HandleAsync(client, ct));
		}
		await connections.DrainAsync();
	}

	private async Task HandleAsync(TcpClient client, CancellationToken ct)
	{
		using (client)
		{
			NetworkStream stream = client.GetStream();
			string key = DateTime.Now.ToString("yyyyMMdd") + "000006";
			string remote = client.Client.RemoteEndPoint?.ToString() ?? "?";
			try
			{
				while (!ct.IsCancellationRequested)
				{
					byte[] head = new byte[11];
					await stream.ReadExactlyAsync(head, ct);
					int num = BinaryPrimitives.ReadInt32LittleEndian(head.AsSpan(2));
					if (head[0] != 0 || num < 11 || num > 4096)
					{
						throw new InvalidDataException("channel packet bounds");
					}
					byte[] body = new byte[num - 11];
					if (body.Length != 0)
					{
						await stream.ReadExactlyAsync(body, ct);
					}
					byte b = head[1];
					_log.LogOp("C2S", "channel", b, body.Length, "from=" + remote);
					List<byte[]> list = new List<byte[]>();
					bool closeAfterReply = false;
					switch (b)
					{
					case 11:
					{
						byte[] array = new byte[36];
						Encoding.ASCII.GetBytes(key).CopyTo(array, 4);
						list.Add(Envelope(12, array));
						break;
					}
					case 9:
						list.Add(Envelope(10, Protect(Gbk.GetBytes(_table.ScriptText + "\0"), key)));
						break;
					case 17:
					{
						byte[] plain = _table.BuildDirectoryPlain(_cfg.PublicAddress, _online);
						list.Add(Envelope(18, Protect(plain, key)));
						_log.Write("DIAG channel op17 sent op18, closing channel to=" + remote);
						closeAfterReply = true;
						break;
					}
					default:
						_log.Write("channel unknown type=" + b + " from=" + remote);
						return;
					}
					foreach (byte[] item in list)
					{
						_log.LogOp("S2C", "channel", item[1], item.Length - 11, "to=" + remote);
						await stream.WriteAsync(item, ct);
					}
					if (closeAfterReply)
					{
						return;
					}
				}
			}
			catch (Exception ex) when ((ex is IOException || ex is OperationCanceledException || ex is InvalidDataException) ? true : false)
			{
				_log.Write("channel session closed " + remote + " " + ex.Message);
			}
		}
	}
}
