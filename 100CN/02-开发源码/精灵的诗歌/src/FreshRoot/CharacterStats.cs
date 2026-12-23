using System;

namespace FreshRoot;

// Mode 1 contains base stats only. The client adds equipment effects once
// from its worn item list. Preserve the existing wire scale and HP/MP bonuses.
public static partial class CharacterStats
{
    private sealed record Initial(double Hp, double Mp, double Strength, double Vitality,
        double Intelligence, double Spirit, double Load, double MpRegen, double HitRecovery,
        double Fire, double Water, double Dark, double Light, double Move, double Attack,
        double Cast, double Jump, double Weight);
    private sealed record Growth(double Hp, double Mp, double Strength, double Vitality,
        double Intelligence, double Spirit, double Load, double MpRegen, double HitRecovery,
        double Fire, double Water, double Dark, double Light);
    private sealed record Career(Initial Base, Growth[] Branches);

    private const int BaseBonusHpTenths = 9800;
    private const int BaseBonusMpTenths = 10500;

    internal static bool HasBranch(int job, int branch) =>
        job >= 0 && job < Careers.Length && branch >= 0 && branch < Careers[job].Branches.Length;

	public struct BaseStats
	{
		public uint HpMax, MpMax;
		public ushort Strength, Vitality, Intelligence, Spirit;
		public short Fire, Water, Dark, Light;
		public uint InventoryLimit;
		public ushort HpRegen, MpRegen;
		public uint MoveSpeed;
		public ushort AttackSpeed, CastSpeed, HitRecovery, JumpPower;
		public uint Weight;
	}

	private static int ToTenths(double v) => (int)Math.Round(v * 10.0);

	// S100 Wire16: str/vit/int/spi clamp to [0, 65535]; the resistances
	// clamp to the signed range and are stored as two's-complement U16.
	private static ushort Wire16Unsigned(double tenths)
	{
		int v = ToTenths(tenths);
		if (v < 0) v = 0;
		if (v > 65535) v = 65535;
		return (ushort)v;
	}

	private static ushort Wire16Signed(double tenths)
	{
		int v = ToTenths(tenths);
		if (v < -32768) v = -32768;
		if (v > 32767) v = 32767;
		return (ushort)(short)v;
	}

	private static ushort Wire16Plain(int v)
	{
		if (v < 0) v = 0;
		if (v > 65535) v = 65535;
		return (ushort)v;
	}

	public static BaseStats ComputeBase(int job, int level, int growType)
	{
        int n = Math.Clamp(level, 1, 100) - 1;
        var career = Careers[job >= 0 && job < Careers.Length ? job : 0];
        int branch = growType & 15;
        var g = career.Branches[branch < career.Branches.Length ? branch : 0];
        var b = career.Base;
        var s = new BaseStats
        {
            HpMax = (uint)Math.Max(0, ToTenths(b.Hp + g.Hp * n) + BaseBonusHpTenths),
            MpMax = (uint)Math.Max(0, ToTenths(b.Mp + g.Mp * n) + BaseBonusMpTenths),
            Strength = Wire16Unsigned(b.Strength + g.Strength * n),
            Vitality = Wire16Unsigned(b.Vitality + g.Vitality * n),
            Intelligence = Wire16Unsigned(b.Intelligence + g.Intelligence * n),
            Spirit = Wire16Unsigned(b.Spirit + g.Spirit * n),
            Fire = unchecked((short)Wire16Signed(b.Fire + g.Fire * n)),
            Water = unchecked((short)Wire16Signed(b.Water + g.Water * n)),
            Dark = unchecked((short)Wire16Signed(b.Dark + g.Dark * n)),
            Light = unchecked((short)Wire16Signed(b.Light + g.Light * n)),
            InventoryLimit = (uint)Math.Max(0, ToTenths(b.Load + g.Load * n)),
            HpRegen = 0,
            MpRegen = Wire16Plain(ToTenths(b.MpRegen + g.MpRegen * n)),
            MoveSpeed = (uint)Math.Max(0, ToTenths(b.Move)),
            AttackSpeed = Wire16Plain(ToTenths(b.Attack)),
            CastSpeed = Wire16Plain(ToTenths(b.Cast)),
            HitRecovery = Wire16Plain(ToTenths(b.HitRecovery + g.HitRecovery * n)),
            JumpPower = Wire16Plain(ToTenths(b.Jump)),
            Weight = (uint)Math.Max(0, ToTenths(b.Weight)),
        };
		return s;
	}

	// 92-byte stat block in S100 CharacterPackets.Stats layout, to be
	// written at op2 body offset 40 (bytes [40,132)).
	public static byte[] BuildStatsBlock(int job, int level, int growType)
	{
		BaseStats s = ComputeBase(job, level, growType);
		byte[] b = new byte[92];
		BitConverter.GetBytes(s.HpMax).CopyTo(b, 0);
		BitConverter.GetBytes(s.MpMax).CopyTo(b, 4);
		BitConverter.GetBytes(s.Strength).CopyTo(b, 8);
		BitConverter.GetBytes(s.Vitality).CopyTo(b, 10);
		BitConverter.GetBytes(s.Intelligence).CopyTo(b, 12);
		BitConverter.GetBytes(s.Spirit).CopyTo(b, 14);
		BitConverter.GetBytes((ushort)s.Fire).CopyTo(b, 16);
		BitConverter.GetBytes((ushort)s.Water).CopyTo(b, 18);
		BitConverter.GetBytes((ushort)s.Dark).CopyTo(b, 20);
		BitConverter.GetBytes((ushort)s.Light).CopyTo(b, 22);
		// 18 status resistances (offsets 24..60) stay 0.
		BitConverter.GetBytes(s.InventoryLimit).CopyTo(b, 60);
		BitConverter.GetBytes(s.HpRegen).CopyTo(b, 64);
		BitConverter.GetBytes(s.MpRegen).CopyTo(b, 66);
		BitConverter.GetBytes(s.MoveSpeed).CopyTo(b, 68);
		BitConverter.GetBytes(s.AttackSpeed).CopyTo(b, 72);
		BitConverter.GetBytes(s.CastSpeed).CopyTo(b, 74);
		BitConverter.GetBytes(s.HitRecovery).CopyTo(b, 76);
		BitConverter.GetBytes(s.JumpPower).CopyTo(b, 78);
		BitConverter.GetBytes(s.Weight).CopyTo(b, 80);
		b[84] = 100;
		// offsets 85..92 stay 0.
		return b;
	}
}
