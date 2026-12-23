using System;
using System.Buffers.Binary;
using System.IO;
using System.Text;

namespace FreshRoot;

public sealed record LoginRequest(string MidText, string GameSignature, byte WebSite, uint VersionFront, uint VersionBack, uint PackedVersion, ushort ServerGroup)
{
	public static LoginRequest Parse(byte[] body)
	{
		if (body.Length == 0 || body.Length > 1048576)
		{
			throw new InvalidDataException("Invalid LOGIN body size.");
		}
		int off = 0;
		string text = ReadBlobAscii(body, ref off, "account", 1, 30);
		string text2 = text;
		foreach (char c in text2)
		{
			if (c < '!' || c > '~')
			{
				throw new InvalidDataException("LOGIN account is not printable ASCII.");
			}
		}
		off++;
		string gameSignature = ReadBlobAscii(body, ref off, "game signature", 0, 64);
		byte webSite = ReadByte(body, ref off);
		ReadBlob(body, ref off, "numeric blob");
		if (ReadBlob(body, ref off, "TenBount blob").Length != 512)
		{
			throw new InvalidDataException("LOGIN TenBount blob must be 512 bytes.");
		}
		uint versionFront = ReadU32(body, ref off);
		uint versionBack = ReadU32(body, ref off);
		uint packedVersion = ReadU32(body, ref off);
		ushort serverGroup = ReadU16(body, ref off);
		return new LoginRequest(text, gameSignature, webSite, versionFront, versionBack, packedVersion, serverGroup);
	}

	private static byte[] ReadBlob(byte[] body, ref int off, string name, int minLength = 0, int maxLength = int.MaxValue)
	{
		uint num = ReadU32(body, ref off);
		if (num < minLength || num > maxLength || off + num > body.Length)
		{
			throw new InvalidDataException($"Invalid LOGIN {name} length {num}.");
		}
		byte[] result = body.AsSpan(off, (int)num).ToArray();
		off += (int)num;
		return result;
	}

	private static string ReadBlobAscii(byte[] body, ref int off, string name, int minLength, int maxLength)
	{
		return Encoding.ASCII.GetString(ReadBlob(body, ref off, name, minLength, maxLength));
	}

	private static byte ReadByte(byte[] body, ref int off)
	{
		if (off >= body.Length)
		{
			throw new InvalidDataException("LOGIN body truncated.");
		}
		return body[off++];
	}

	private static ushort ReadU16(byte[] body, ref int off)
	{
		if (off + 2 > body.Length)
		{
			throw new InvalidDataException("LOGIN body truncated.");
		}
		ushort result = BinaryPrimitives.ReadUInt16LittleEndian(body.AsSpan(off));
		off += 2;
		return result;
	}

	private static uint ReadU32(byte[] body, ref int off)
	{
		if (off + 4 > body.Length)
		{
			throw new InvalidDataException("LOGIN body truncated.");
		}
		uint result = BinaryPrimitives.ReadUInt32LittleEndian(body.AsSpan(off));
		off += 4;
		return result;
	}
}
