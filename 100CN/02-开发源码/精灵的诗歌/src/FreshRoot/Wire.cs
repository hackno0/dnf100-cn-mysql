using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace FreshRoot;

public static class Wire
{
	public const int MaxFrame = 1048576;

	private static readonly uint[] Table = BuildTable();

	private static uint[] BuildTable()
	{
		uint[] array = new uint[256];
		uint num = 1u;
		for (int num2 = 128; num2 != 0; num2 >>= 1)
		{
			num = (((num & 1) != 0) ? (0x4DB89129 ^ (num >> 1)) : (num >> 1));
			for (int i = 0; i < 256; i += num2 << 1)
			{
				for (int j = 0; j < num2; j++)
				{
					array[i + num2 + j] = array[i + j] ^ num;
				}
			}
		}
		return array;
	}

	public static uint Checksum(ReadOnlySpan<byte> data)
	{
		uint num = uint.MaxValue;
		ReadOnlySpan<byte> readOnlySpan = data;
		for (int i = 0; i < readOnlySpan.Length; i++)
		{
			byte b = readOnlySpan[i];
			num = Table[(num ^ b) & 0xFF] ^ (num >> 8);
		}
		return ~num;
	}

	public static byte[] EncodeServer(byte cls, ushort opcode, ushort seq, byte[] body, bool compressed = false)
	{
		if (body.Length > 1048560)
		{
			throw new InvalidDataException("packet bounds");
		}
		byte[] array = new byte[16 + body.Length];
		array[0] = cls;
		BinaryPrimitives.WriteUInt16LittleEndian(array.AsSpan(1), opcode);
		BinaryPrimitives.WriteInt32LittleEndian(array.AsSpan(3), array.Length);
		BinaryPrimitives.WriteUInt16LittleEndian(array.AsSpan(11), seq);
		body.CopyTo(array, 16);
		if (cls == 0 && opcode == 1)
		{
			ObfuscateChannelInfo(array.AsSpan(16));
		}
		if (compressed)
		{
			if (cls != 0)
			{
				throw new InvalidDataException("compressed notifications require class 0");
			}
			Array.Clear(array, 11, 5);
			array[15] = 1;
			BinaryPrimitives.WriteUInt32LittleEndian(array.AsSpan(7), 1u);
		}
		else
		{
			BinaryPrimitives.WriteUInt32LittleEndian(array.AsSpan(7), Checksum(array.AsSpan(11)));
		}
		return array;
	}

	public static (byte Cls, ushort Op, ushort Seq, byte[] Body) DecodeClient(byte[] frame)
	{
		if (frame.Length < 13 || frame.Length > 1048576)
		{
			throw new InvalidDataException("invalid packet size");
		}
		if (BinaryPrimitives.ReadInt32LittleEndian(frame.AsSpan(3)) != frame.Length)
		{
			throw new InvalidDataException("invalid packet size");
		}
		if (Checksum(frame.AsSpan(11)) != BinaryPrimitives.ReadUInt32LittleEndian(frame.AsSpan(7)))
		{
			throw new InvalidDataException("invalid packet checksum");
		}
		byte[] subArray = frame[13..];
		ushort num = BinaryPrimitives.ReadUInt16LittleEndian(frame.AsSpan(1));
		if (frame[0] == 0 && num == 1)
		{
			DeobfuscateChannelInfo(subArray);
		}
		return (Cls: frame[0], Op: num, Seq: BinaryPrimitives.ReadUInt16LittleEndian(frame.AsSpan(11)), Body: subArray);
	}

	public static async Task<byte[]> ReadClientFrameAsync(Stream stream, CancellationToken ct)
	{
		byte[] head = new byte[13];
		await stream.ReadExactlyAsync(head, ct);
		int num = BinaryPrimitives.ReadInt32LittleEndian(head.AsSpan(3));
		if (num < 13 || num > 1048576)
		{
			throw new InvalidDataException("invalid incoming packet size");
		}
		byte[] frame = new byte[num];
		head.CopyTo(frame, 0);
		if (num > 13)
		{
			await stream.ReadExactlyAsync(frame.AsMemory(13), ct);
		}
		return frame;
	}

	public static async Task<byte[]> ReadServerFrameAsync(Stream stream, CancellationToken ct)
	{
		byte[] head = new byte[16];
		await stream.ReadExactlyAsync(head, ct);
		int num = BinaryPrimitives.ReadInt32LittleEndian(head.AsSpan(3));
		if (num < 16 || num > 1048576)
		{
			throw new InvalidDataException("invalid incoming packet size");
		}
		byte[] frame = new byte[num];
		head.CopyTo(frame, 0);
		if (num > 16)
		{
			await stream.ReadExactlyAsync(frame.AsMemory(16), ct);
		}
		return frame;
	}

	public static void ObfuscateChannelInfo(Span<byte> body)
	{
		for (int i = 0; i < body.Length; i++)
		{
			int num = body[i] ^ 0xB5;
			body[i] = (byte)((num << 2) | (num >> 6));
		}
	}

	public static void DeobfuscateChannelInfo(Span<byte> body)
	{
		for (int i = 0; i < body.Length; i++)
		{
			int num = body[i];
			body[i] = (byte)(((num << 6) | (num >> 2)) ^ 0xB5);
		}
	}

	public static void PutU16(List<byte> w, ushort v)
	{
		w.AddRange(BinaryPrimitivesToBytesU16(v));
	}

	public static void PutU32(List<byte> w, uint v)
	{
		w.AddRange(BinaryPrimitivesToBytesU32(v));
	}

	public static void PutI32(List<byte> w, int v)
	{
		PutU32(w, (uint)v);
	}

	public static void PutStr(List<byte> w, string s)
	{
		byte[] bytes = Encoding.UTF8.GetBytes(s ?? "");
		PutU16(w, (ushort)bytes.Length);
		w.AddRange(bytes);
	}

	public static void PutFixed(List<byte> w, string s, int size, Encoding? enc = null)
	{
		if (enc == null)
		{
			enc = Encoding.ASCII;
		}
		byte[] bytes = enc.GetBytes(s ?? "");
		int num = Math.Min(bytes.Length, size);
		w.AddRange(bytes.AsSpan(0, num).ToArray());
		for (int i = num; i < size; i++)
		{
			w.Add(0);
		}
	}

	private static byte[] BinaryPrimitivesToBytesU16(ushort v)
	{
		byte[] array = new byte[2];
		BinaryPrimitives.WriteUInt16LittleEndian(array, v);
		return array;
	}

	private static byte[] BinaryPrimitivesToBytesU32(uint v)
	{
		byte[] array = new byte[4];
		BinaryPrimitives.WriteUInt32LittleEndian(array, v);
		return array;
	}

	public static ushort ReadU16(byte[] b, ref int off)
	{
		ushort result = BinaryPrimitives.ReadUInt16LittleEndian(b.AsSpan(off));
		off += 2;
		return result;
	}

	public static uint ReadU32(byte[] b, ref int off)
	{
		uint result = BinaryPrimitives.ReadUInt32LittleEndian(b.AsSpan(off));
		off += 4;
		return result;
	}

	public static int ReadI32(byte[] b, ref int off)
	{
		return (int)ReadU32(b, ref off);
	}

	public static string ReadStr(byte[] b, ref int off)
	{
		int num = ReadU16(b, ref off);
		if (off + num > b.Length)
		{
			throw new InvalidDataException("string overruns body");
		}
		string result = Encoding.UTF8.GetString(b, off, num);
		off += num;
		return result;
	}

	public static byte[] ZlibCompress(byte[] data)
	{
		using MemoryStream memoryStream = new MemoryStream();
		using (ZLibStream zLibStream = new ZLibStream(memoryStream, CompressionLevel.Optimal, leaveOpen: true))
		{
			zLibStream.Write(data);
		}
		return memoryStream.ToArray();
	}

	public static byte[] ZlibDecompress(byte[] data)
	{
		using MemoryStream stream = new MemoryStream(data);
		using ZLibStream zLibStream = new ZLibStream(stream, CompressionMode.Decompress);
		using MemoryStream memoryStream = new MemoryStream();
		zLibStream.CopyTo(memoryStream);
		return memoryStream.ToArray();
	}

	public static byte[] AesEcbEncryptZeroPadded(byte[] data, string key)
	{
		using Aes aes = Aes.Create();
		aes.Key = Encoding.ASCII.GetBytes(key.PadRight(16, '\0').Substring(0, 16));
		aes.Mode = CipherMode.ECB;
		aes.Padding = PaddingMode.None;
		byte[] array = new byte[(data.Length + 15) / 16 * 16];
		data.CopyTo(array, 0);
		return aes.EncryptEcb(array, PaddingMode.None);
	}

	public static byte[] AesEcbDecryptZeroPadded(byte[] data, string key)
	{
		using Aes aes = Aes.Create();
		aes.Key = Encoding.ASCII.GetBytes(key.PadRight(16, '\0').Substring(0, 16));
		aes.Mode = CipherMode.ECB;
		aes.Padding = PaddingMode.None;
		return aes.DecryptEcb(data, PaddingMode.None);
	}
}
