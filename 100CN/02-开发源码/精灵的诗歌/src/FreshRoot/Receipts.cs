using System;
using System.Buffers.Binary;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using Microsoft.Win32.SafeHandles;

namespace FreshRoot;

public static class Receipts
{
	// MIB_TCPROW_OWNER_PID is populated by GetExtendedTcpTable, not by managed assignments.
	[StructLayout(LayoutKind.Explicit)]
	private readonly struct TcpRowOwnerPid
	{
		[field: FieldOffset(0)]  public uint State { get; }
		[field: FieldOffset(4)]  public uint LocalAddress { get; }
		[field: FieldOffset(8)]  public uint LocalPort { get; }
		[field: FieldOffset(12)] public uint RemoteAddress { get; }
		[field: FieldOffset(16)] public uint RemotePort { get; }
		[field: FieldOffset(20)] public uint OwningPid { get; }
	}

	private const int AfInet = 2;

	private const int TcpTableOwnerPidAll = 5;

	private const uint ErrorInsufficientBuffer = 122u;

	private const int TcpStateEstablished = 5;

	private const int MaxTcpTableBytes = 4194304;

	private const uint ProcessQueryLimitedInformation = 4096u;

	public static ReceiptIdentity? Resolve(string root, TcpClient client)
	{
		if (!OperatingSystem.IsWindows())
		{
			return null;
		}
		if (!(client.Client.LocalEndPoint is IPEndPoint iPEndPoint) || !(client.Client.RemoteEndPoint is IPEndPoint iPEndPoint2))
		{
			return null;
		}
		if (iPEndPoint.AddressFamily != AddressFamily.InterNetwork || iPEndPoint2.AddressFamily != AddressFamily.InterNetwork)
		{
			return null;
		}
		if (!IPAddress.IsLoopback(iPEndPoint2.Address))
		{
			return null;
		}
		int num = OwnerPid(iPEndPoint2.Address, iPEndPoint2.Port, iPEndPoint.Address, iPEndPoint.Port);
		if (num <= 0)
		{
			return null;
		}
		return ReadForPid(root, num);
	}

	public static ReceiptIdentity? ReadForPid(string root, int pid)
	{
		if (pid <= 0)
		{
			return null;
		}
		string path = Path.Combine(root, "state", $"client-session-{pid}.json");
		try
		{
			ReceiptFile receiptFile = JsonSerializer.Deserialize<ReceiptFile>(File.ReadAllText(path), new JsonSerializerOptions
			{
				PropertyNameCaseInsensitive = true
			});
			if ((object)receiptFile == null || receiptFile.Schema != 1 || receiptFile.Pid != pid)
			{
				return null;
			}
			if (string.IsNullOrWhiteSpace(receiptFile.AccountId) || string.IsNullOrWhiteSpace(receiptFile.LogSession))
			{
				return null;
			}
			if (string.IsNullOrWhiteSpace(receiptFile.ClientPath))
			{
				return null;
			}
			using Process process = Process.GetProcessById(pid);
			if (process.HasExited || process.StartTime.ToUniversalTime().Ticks != receiptFile.StartedUtcTicks)
			{
				return null;
			}
			string text = ProcessImagePath(pid);
			if (text.Length == 0 || !string.Equals(Path.GetFullPath(text), Path.GetFullPath(receiptFile.ClientPath), StringComparison.OrdinalIgnoreCase))
			{
				return null;
			}
			return new ReceiptIdentity(receiptFile.AccountId, receiptFile.LogSession, pid);
		}
		catch (Exception ex) when ((ex is IOException || ex is UnauthorizedAccessException || ex is JsonException || ex is ArgumentException || ex is InvalidOperationException || ex is Win32Exception) ? true : false)
		{
			return null;
		}
	}

	private static string ProcessImagePath(int pid)
	{
		using SafeProcessHandle safeProcessHandle = OpenProcess(4096u, inherit: false, pid);
		if (safeProcessHandle.IsInvalid)
		{
			throw new Win32Exception(Marshal.GetLastWin32Error());
		}
		uint size = 32768u;
		StringBuilder stringBuilder = new StringBuilder((int)size);
		if (!QueryFullProcessImageName(safeProcessHandle, 0u, stringBuilder, ref size))
		{
			throw new Win32Exception(Marshal.GetLastWin32Error());
		}
		return stringBuilder.ToString();
	}

	private static int OwnerPid(IPAddress clientAddress, int clientPort, IPAddress serverAddress, int serverPort)
	{
		int size = 0;
		if (GetExtendedTcpTable(IntPtr.Zero, ref size, sort: true, 2, 5, 0u) != 122 || size < 4 || size > 4194304)
		{
			return 0;
		}
		nint num = Marshal.AllocHGlobal(size);
		try
		{
			if (GetExtendedTcpTable(num, ref size, sort: true, 2, 5, 0u) != 0 || size < 4)
			{
				return 0;
			}
			int num2 = Marshal.ReadInt32(num);
			int num3 = Marshal.SizeOf<TcpRowOwnerPid>();
			if (num2 < 0 || num2 > (size - 4) / num3)
			{
				return 0;
			}
			uint num4 = AddressValue(clientAddress);
			uint num5 = AddressValue(serverAddress);
			for (int i = 0; i < num2; i++)
			{
				TcpRowOwnerPid tcpRowOwnerPid = Marshal.PtrToStructure<TcpRowOwnerPid>(IntPtr.Add(num, 4 + i * num3));
				if (tcpRowOwnerPid.State == 5 && tcpRowOwnerPid.LocalAddress == num4 && tcpRowOwnerPid.RemoteAddress == num5 && HostPort(tcpRowOwnerPid.LocalPort) == clientPort && HostPort(tcpRowOwnerPid.RemotePort) == serverPort)
				{
					return checked((int)tcpRowOwnerPid.OwningPid);
				}
			}
			return 0;
		}
		finally
		{
			Marshal.FreeHGlobal(num);
		}
	}

	private static int HostPort(uint networkPort)
	{
		return BinaryPrimitives.ReverseEndianness((ushort)networkPort);
	}

	private static uint AddressValue(IPAddress address)
	{
		return BitConverter.ToUInt32(address.GetAddressBytes());
	}

	[DllImport("iphlpapi.dll", SetLastError = true)]
	private static extern uint GetExtendedTcpTable(nint table, ref int size, bool sort, int addressFamily, int tableClass, uint reserved);

	[DllImport("kernel32.dll", SetLastError = true)]
	private static extern SafeProcessHandle OpenProcess(uint access, bool inherit, int processId);

	[DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
	private static extern bool QueryFullProcessImageName(SafeProcessHandle process, uint flags, StringBuilder path, ref uint size);
}
