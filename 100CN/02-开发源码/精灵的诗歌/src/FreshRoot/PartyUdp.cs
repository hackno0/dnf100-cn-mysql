using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;

namespace FreshRoot;

public static class PartyUdp
{
	public sealed record UdpEndpoint(byte NetworkType, uint Address0, uint Address1, ushort PortWord, uint NativeSize);

	public const byte DefaultStamina = 100;

	public static UdpEndpoint? ParseReport(byte[] body)
	{
		if (body.Length < 19)
		{
			return null;
		}
		if (BinaryPrimitives.ReadInt32LittleEndian(body.AsSpan(15)) != body.Length - 19)
		{
			return null;
		}
		return new UdpEndpoint(body[0], BinaryPrimitives.ReadUInt32LittleEndian(body.AsSpan(1)), BinaryPrimitives.ReadUInt32LittleEndian(body.AsSpan(5)), BinaryPrimitives.ReadUInt16LittleEndian(body.AsSpan(9)), BinaryPrimitives.ReadUInt32LittleEndian(body.AsSpan(11)));
	}

	public static byte[] BuildPeers11(IReadOnlyList<(ushort CharId, UdpEndpoint Ep, uint NetworkIdentity, byte Stamina)> peers)
	{
		List<byte> list = new List<byte> { (byte)peers.Count };
		foreach (var (v, udpEndpoint, num, item) in peers)
		{
			if (num == 0)
			{
				throw new InvalidDataException("PARTY_PEER_NETWORK_IDENTITY");
			}
			Wire.PutU16(list, v);
			Wire.PutU32(list, udpEndpoint.Address0);
			Wire.PutU32(list, udpEndpoint.Address1);
			Wire.PutU16(list, udpEndpoint.PortWord);
			Wire.PutU32(list, num);
			list.Add(udpEndpoint.NetworkType);
			Wire.PutU32(list, udpEndpoint.NativeSize);
			list.Add(item);
		}
		return list.ToArray();
	}

	public static byte[] BuildHost26(byte slot)
	{
		if (slot > 3)
		{
			throw new InvalidDataException("PARTY_HOST_SLOT");
		}
		return new byte[1] { slot };
	}
}
