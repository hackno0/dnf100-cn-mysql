using System;
using System.Collections.Generic;

namespace FreshRoot;

// CN100 etc/randomoption. The equipment list is restricted to [random option] 1.
// Fees remain the single-player rate. Gift sources marked [random option unseal]
// already provide the seal and have no separate fee.
public static partial class SealCatalog
{
	private static readonly (byte Id, int Weight)[] Group1002 = new (byte, int)[]
	{
		(70, 1250), (71, 1250), (72, 1250), (73, 1250), (74, 1250),
		(75, 1250), (77, 1250), (80, 625), (81, 625),
	};

	private static readonly (byte Id, int Weight)[] Group1000 = new (byte, int)[]
	{
		(15, 908), (16, 908), (25, 908), (27, 908), (41, 908), (42, 908),
		(240, 908), (241, 908), (242, 908), (243, 908), (244, 3), (245, 3),
		(246, 3), (247, 3), (64, 1), (21, 908),
	};

	private static readonly (byte Id, int Weight)[] Group1001 = new (byte, int)[]
	{
		(15, 908), (16, 908), (26, 908), (27, 908), (41, 908), (42, 908),
		(240, 908), (241, 908), (242, 908), (243, 908), (244, 3), (245, 3),
		(246, 3), (247, 3), (64, 1), (21, 908),
	};

    // CN100 optiongroupselection.etc, rarity 2, seal 1.
    private static readonly (byte Id, int Weight)[] Group1003 =
    [
        (96,385),(100,769),(101,769),(102,769),(103,769),(104,769),(105,769),
        (117,769),(118,769),(119,769),(120,769),(130,385),(131,385),(132,385),(133,385),(134,385)
    ];
    private static readonly (byte Id, int Weight)[] Group1004 =
    [
        (140,1000),(141,1000),(142,1000),(143,1000),(144,1000),
        (145,1000),(150,1000),(151,1000),(152,1000),(153,1000)
    ];

    private static int Lookup(ReadOnlySpan<int> ranges, long id)
    {
        int lo=0, hi=ranges.Length/3-1;
        while (lo<=hi)
        {
            int mid=(lo+hi)/2;
            if (id<ranges[3*mid]) hi=mid-1;
            else if (id>ranges[3*mid+1]) lo=mid+1;
            else return ranges[3*mid+2];
        }
        return 0;
    }

    public static bool CanUnseal(long item) => Lookup(Equip,item)!=0;
    internal static bool AutoOpen(long box) => Lookup(Boxes,box)==1;

    private static (byte Id,int Weight)[] Pool(int group,int kind) => group switch
    {
        1000 => Group1000, 1001 => Group1001, 1002 => Group1002,
        1003 => Group1003, 1004 => Group1004,
        -1 => kind==2 ? Group1001 : Group1000, // unique boxing gloves
        _ => throw new ArgumentOutOfRangeException(nameof(group))
    };

    public static (byte Count, byte[] Ids, byte[] W1, byte[] W2) Roll(long itemId, Random random)
    {
        int groupId=Lookup(Equip,itemId);
        int rarity=EquipmentMetadata.Rarity(itemId);
        int level=EquipmentMetadata.Level(itemId);
        if (groupId==0 || rarity is not (2 or 3)) throw new ArgumentOutOfRangeException(nameof(itemId));

		// Count range + weights. rarity=2: [1,2], weights [10000, 600, 0].
		// rarity=3: [1,3], weights [10000, 3000, 200].
		int minCount, maxCount;
		int[] countWeights;
		if (rarity == 3)
		{
			minCount = 1; maxCount = 3;
			countWeights = new int[] { 10000, 3000, 200 };
		}
		else
		{
			minCount = 1; maxCount = 2;
			countWeights = new int[] { 10000, 600, 0 };
		}
		int count = PickCount(minCount, maxCount, countWeights, random);

		// Kind weights by level (rarity=2): <=30 -> [7000,7000,3000],
		// >=35 -> [7000,7000,2500].
		int[] kindWeights = rarity == 2 && level <= 30
			? new int[] { 7000, 7000, 3000 }
			: new int[] { 7000, 7000, 2500 };

		// Value ranges by rarity and kind: [min,max] inclusive.
		(int Min, int Max)[] valueRanges = rarity == 3
			? new (int, int)[] { (10, 35), (20, 40), (40, 65) }
			: new (int, int)[] { (0, 25), (10, 30), (30, 55) };

		byte[] ids = new byte[count];
		byte[] w1 = new byte[count];
		byte[] w2 = new byte[count];
		var used = new HashSet<byte>();
		for (int i = 0; i < count; i++)
		{
			int kind = PickIndex(kindWeights, random);
			byte id = PickId(Pool(groupId,kind), used, random);
			used.Add(id);
			(int lo, int hi) = valueRanges[kind];
			ids[i] = id;
			w1[i] = (byte)(lo + random.Next(hi - lo + 1));
			w2[i] = (byte)(lo + random.Next(hi - lo + 1));
		}
		return ((byte)count, ids, w1, w2);
	}

	private static int PickCount(int min, int max, int[] weights, Random random)
	{
		// Weighted pick over counts min..max (weights indexed by count-1).
		int total = 0;
		for (int n = min; n <= max; n++) total += weights[n - 1];
		if (total <= 0) return min;
		int roll = random.Next(total);
		for (int n = min; n <= max; n++)
		{
			if (roll < weights[n - 1]) return n;
			roll -= weights[n - 1];
		}
		return max;
	}

	private static int PickIndex(int[] weights, Random random)
	{
		int total = 0;
		foreach (int w in weights) total += w;
		int roll = random.Next(total);
		for (int i = 0; i < weights.Length; i++)
		{
			if (roll < weights[i]) return i;
			roll -= weights[i];
		}
		return weights.Length - 1;
	}

	private static byte PickId((byte Id, int Weight)[] group, HashSet<byte> used, Random random)
	{
		int total = 0;
		foreach (var (id, w) in group)
		{
			if (!used.Contains(id)) total += w;
		}
		if (total <= 0) return group[0].Id;
		int roll = random.Next(total);
		foreach (var (id, w) in group)
		{
			if (used.Contains(id)) continue;
			if (roll < w) return id;
			roll -= w;
		}
		return group[0].Id;
	}
}
