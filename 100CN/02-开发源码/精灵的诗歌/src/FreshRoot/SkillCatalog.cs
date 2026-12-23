using System;
using System.Collections.Generic;
using System.IO;

namespace FreshRoot;

public static class SkillCatalog
{
	public sealed record Def(int[] Costs, int RequiredLevel, int Interval, int GrowMax0, int[] Prereq, bool UsesTp, bool Active);

	public static readonly Dictionary<int, Def> Swordman = new Dictionary<int, Def>
	{
		{
			1,
			new Def(new int[1] { 20 }, 5, 5, 5, new int[0], UsesTp: false, Active: true)
		},
		{
			2,
			new Def(new int[1] { 25 }, 15, 2, 0, new int[2] { 47, 1 }, UsesTp: false, Active: true)
		},
		{
			3,
			new Def(new int[1] { 20 }, 25, 3, 0, new int[2] { 1, 1 }, UsesTp: false, Active: true)
		},
		{
			4,
			new Def(new int[1] { 15 }, 15, 3, 0, new int[0], UsesTp: false, Active: false)
		},
		{
			5,
			new Def(new int[1] { 15 }, 1, 2, 50, new int[0], UsesTp: false, Active: true)
		},
		{
			6,
			new Def(new int[1] { 30 }, 25, 3, 0, new int[2] { 5, 1 }, UsesTp: false, Active: false)
		},
		{
			7,
			new Def(new int[1] { 20 }, 30, 3, 20, new int[0], UsesTp: false, Active: true)
		},
		{
			8,
			new Def(new int[1] { 15 }, 15, 2, 50, new int[0], UsesTp: false, Active: true)
		},
		{
			9,
			new Def(new int[1] { 40 }, 35, 2, 0, new int[0], UsesTp: false, Active: true)
		},
		{
			10,
			new Def(new int[1], 15, 3, 0, new int[0], UsesTp: false, Active: false)
		},
		{
			11,
			new Def(new int[1] { 15 }, 5, 2, 1, new int[0], UsesTp: false, Active: true)
		},
		{
			12,
			new Def(new int[1] { 15 }, 15, 3, 30, new int[0], UsesTp: false, Active: false)
		},
		{
			13,
			new Def(new int[1] { 15 }, 15, 3, 30, new int[0], UsesTp: false, Active: false)
		},
		{
			14,
			new Def(new int[1] { 15 }, 15, 3, 30, new int[0], UsesTp: false, Active: false)
		},
		{
			15,
			new Def(new int[1] { 15 }, 15, 3, 30, new int[0], UsesTp: false, Active: false)
		},
		{
			16,
			new Def(new int[1] { 15 }, 5, 2, 50, new int[0], UsesTp: false, Active: true)
		},
		{
			17,
			new Def(new int[1] { 10 }, 5, 1, 1, new int[0], UsesTp: false, Active: true)
		},
		{
			18,
			new Def(new int[1] { 20 }, 20, 3, 0, new int[2] { 41, 1 }, UsesTp: false, Active: true)
		},
		{
			19,
			new Def(new int[1] { 15 }, 15, 3, 0, new int[0], UsesTp: false, Active: false)
		},
		{
			20,
			new Def(new int[1] { 15 }, 15, 2, 50, new int[0], UsesTp: false, Active: true)
		},
		{
			21,
			new Def(new int[1] { 25 }, 30, 2, 0, new int[0], UsesTp: false, Active: true)
		},
		{
			22,
			new Def(new int[1] { 40 }, 35, 2, 0, new int[2] { 21, 1 }, UsesTp: false, Active: true)
		},
		{
			23,
			new Def(new int[1] { 20 }, 35, 3, 0, new int[2] { 24, 1 }, UsesTp: false, Active: true)
		},
		{
			24,
			new Def(new int[1] { 30 }, 30, 2, 0, new int[2] { 76, 3 }, UsesTp: false, Active: true)
		},
		{
			25,
			new Def(new int[1] { 15 }, 5, 3, 10, new int[0], UsesTp: false, Active: true)
		},
		{
			27,
			new Def(new int[1] { 15 }, 15, 3, 0, new int[0], UsesTp: false, Active: false)
		},
		{
			29,
			new Def(new int[1], 18, 0, 0, new int[0], UsesTp: false, Active: false)
		},
		{
			30,
			new Def(new int[1] { 10 }, 15, 5, 0, new int[0], UsesTp: false, Active: false)
		},
		{
			31,
			new Def(new int[1] { 25 }, 25, 2, 50, new int[0], UsesTp: false, Active: true)
		},
		{
			32,
			new Def(new int[1] { 20 }, 25, 3, 0, new int[0], UsesTp: false, Active: true)
		},
		{
			33,
			new Def(new int[1] { 10 }, 15, 3, 0, new int[0], UsesTp: false, Active: false)
		},
		{
			34,
			new Def(new int[1] { 20 }, 20, 3, 0, new int[0], UsesTp: false, Active: true)
		},
		{
			35,
			new Def(new int[1] { 10 }, 15, 3, 5, new int[0], UsesTp: false, Active: false)
		},
		{
			36,
			new Def(new int[1] { 30 }, 30, 2, 0, new int[2] { 41, 1 }, UsesTp: false, Active: true)
		},
		{
			37,
			new Def(new int[1], 1, 0, 0, new int[0], UsesTp: false, Active: false)
		},
		{
			38,
			new Def(new int[1] { 20 }, 25, 3, 0, new int[0], UsesTp: false, Active: true)
		},
		{
			39,
			new Def(new int[1] { 10 }, 20, 3, 0, new int[0], UsesTp: false, Active: false)
		},
		{
			40,
			new Def(new int[1] { 20 }, 25, 3, 0, new int[0], UsesTp: false, Active: true)
		},
		{
			41,
			new Def(new int[1] { 50 }, 15, 3, 0, new int[2] { 25, 1 }, UsesTp: false, Active: true)
		},
		{
			42,
			new Def(new int[1] { 40 }, 22, 4, 0, new int[0], UsesTp: false, Active: false)
		},
		{
			43,
			new Def(new int[20]
			{
				20, 20, 20, 20, 20, 20, 20, 20, 20, 20,
				20, 20, 20, 20, 20, 20, 20, 20, 20, 20
			}, 14, 2, 0, new int[0], UsesTp: false, Active: false)
		},
		{
			44,
			new Def(new int[1] { 40 }, 35, 2, 0, new int[0], UsesTp: false, Active: true)
		},
		{
			46,
			new Def(new int[1] { 20 }, 1, 3, 10, new int[0], UsesTp: false, Active: true)
		},
		{
			47,
			new Def(new int[1] { 20 }, 15, 3, 0, new int[0], UsesTp: false, Active: true)
		},
		{
			49,
			new Def(new int[1] { 10 }, 15, 1, 0, new int[0], UsesTp: false, Active: true)
		},
		{
			50,
			new Def(new int[1] { 25 }, 20, 2, 50, new int[0], UsesTp: false, Active: true)
		},
		{
			51,
			new Def(new int[2] { 50, 30 }, 20, 15, 0, new int[2] { 50, 1 }, UsesTp: false, Active: false)
		},
		{
			52,
			new Def(new int[1] { 25 }, 30, 2, 0, new int[0], UsesTp: false, Active: true)
		},
		{
			53,
			new Def(new int[1] { 15 }, 25, 3, 0, new int[0], UsesTp: false, Active: false)
		},
		{
			55,
			new Def(new int[1], 18, 1, 0, new int[0], UsesTp: false, Active: false)
		},
		{
			56,
			new Def(new int[1], 1, 0, 0, new int[0], UsesTp: false, Active: false)
		},
		{
			57,
			new Def(new int[1] { 50 }, 40, 2, 0, new int[2] { 52, 1 }, UsesTp: false, Active: true)
		},
		{
			58,
			new Def(new int[1] { 15 }, 10, 2, 50, new int[0], UsesTp: false, Active: true)
		},
		{
			60,
			new Def(new int[1] { 50 }, 40, 2, 0, new int[2] { 111, 1 }, UsesTp: false, Active: true)
		},
		{
			61,
			new Def(new int[1], 1, 0, 0, new int[0], UsesTp: false, Active: false)
		},
		{
			62,
			new Def(new int[1] { 40 }, 35, 2, 0, new int[2] { 52, 1 }, UsesTp: false, Active: true)
		},
		{
			63,
			new Def(new int[1] { 20 }, 1, 1, 0, new int[0], UsesTp: false, Active: false)
		},
		{
			64,
			new Def(new int[1] { 15 }, 15, 2, 50, new int[0], UsesTp: false, Active: true)
		},
		{
			65,
			new Def(new int[1] { 15 }, 10, 2, 50, new int[0], UsesTp: false, Active: true)
		},
		{
			67,
			new Def(new int[1] { 50 }, 15, 15, 0, new int[0], UsesTp: false, Active: true)
		},
		{
			68,
			new Def(new int[1] { 30 }, 30, 2, 0, new int[0], UsesTp: false, Active: true)
		},
		{
			72,
			new Def(new int[1] { 50 }, 40, 2, 0, new int[2] { 8, 1 }, UsesTp: false, Active: true)
		},
		{
			73,
			new Def(new int[1] { 60 }, 45, 2, 0, new int[2] { 9, 1 }, UsesTp: false, Active: true)
		},
		{
			74,
			new Def(new int[1] { 60 }, 45, 2, 0, new int[2] { 2, 1 }, UsesTp: false, Active: true)
		},
		{
			75,
			new Def(new int[1] { 40 }, 35, 2, 0, new int[2] { 36, 1 }, UsesTp: false, Active: true)
		},
		{
			76,
			new Def(new int[1] { 15 }, 15, 3, 0, new int[0], UsesTp: false, Active: true)
		},
		{
			77,
			new Def(new int[1] { 15 }, 15, 2, 50, new int[0], UsesTp: false, Active: true)
		},
		{
			79,
			new Def(new int[1] { 40 }, 35, 2, 0, new int[2] { 24, 1 }, UsesTp: false, Active: true)
		},
		{
			80,
			new Def(new int[1] { 30 }, 20, 1, 0, new int[2] { 77, 1 }, UsesTp: false, Active: false)
		},
		{
			81,
			new Def(new int[1] { 60 }, 45, 2, 0, new int[2] { 103, 1 }, UsesTp: false, Active: true)
		},
		{
			82,
			new Def(new int[1] { 60 }, 45, 2, 0, new int[2] { 75, 1 }, UsesTp: false, Active: true)
		},
		{
			85,
			new Def(new int[1], 50, 5, 0, new int[0], UsesTp: false, Active: true)
		},
		{
			86,
			new Def(new int[1], 50, 5, 0, new int[0], UsesTp: false, Active: true)
		},
		{
			87,
			new Def(new int[1], 50, 5, 0, new int[0], UsesTp: false, Active: true)
		},
		{
			88,
			new Def(new int[1], 50, 5, 0, new int[0], UsesTp: false, Active: true)
		},
		{
			89,
			new Def(new int[1] { 45 }, 48, 3, 0, new int[0], UsesTp: false, Active: false)
		},
		{
			90,
			new Def(new int[1] { 45 }, 48, 3, 0, new int[0], UsesTp: false, Active: false)
		},
		{
			91,
			new Def(new int[1] { 45 }, 48, 3, 0, new int[0], UsesTp: false, Active: false)
		},
		{
			92,
			new Def(new int[1] { 45 }, 48, 3, 0, new int[0], UsesTp: false, Active: false)
		},
		{
			93,
			new Def(new int[1], 1, 0, 0, new int[0], UsesTp: false, Active: false)
		},
		{
			94,
			new Def(new int[1], 1, 0, 0, new int[0], UsesTp: false, Active: false)
		},
		{
			96,
			new Def(new int[1] { 60 }, 60, 2, 0, new int[2] { 263, 1 }, UsesTp: false, Active: true)
		},
		{
			97,
			new Def(new int[1] { 70 }, 70, 2, 0, new int[2] { 9, 1 }, UsesTp: false, Active: true)
		},
		{
			98,
			new Def(new int[1] { 50 }, 40, 2, 0, new int[2] { 68, 1 }, UsesTp: false, Active: true)
		},
		{
			99,
			new Def(new int[1] { 70 }, 70, 2, 0, new int[2] { 22, 1 }, UsesTp: false, Active: true)
		},
		{
			100,
			new Def(new int[1] { 60 }, 60, 2, 0, new int[2] { 21, 1 }, UsesTp: false, Active: true)
		},
		{
			101,
			new Def(new int[1] { 70 }, 70, 2, 0, new int[2] { 24, 1 }, UsesTp: false, Active: true)
		},
		{
			103,
			new Def(new int[1] { 50 }, 40, 2, 0, new int[2] { 23, 1 }, UsesTp: false, Active: true)
		},
		{
			105,
			new Def(new int[1] { 10 }, 20, 2, 0, new int[0], UsesTp: false, Active: true)
		},
		{
			107,
			new Def(new int[1] { 25 }, 20, 2, 0, new int[2] { 105, 1 }, UsesTp: false, Active: true)
		},
		{
			108,
			new Def(new int[1] { 25 }, 25, 2, 0, new int[2] { 105, 1 }, UsesTp: false, Active: true)
		},
		{
			109,
			new Def(new int[1] { 25 }, 30, 2, 0, new int[2] { 105, 1 }, UsesTp: false, Active: true)
		},
		{
			110,
			new Def(new int[1] { 20 }, 30, 3, 0, new int[2] { 105, 1 }, UsesTp: false, Active: true)
		},
		{
			111,
			new Def(new int[1] { 30 }, 30, 3, 0, new int[2] { 18, 1 }, UsesTp: false, Active: true)
		},
		{
			112,
			new Def(new int[1] { 60 }, 95, 3, 0, new int[0], UsesTp: false, Active: false)
		},
		{
			113,
			new Def(new int[1] { 100 }, 95, 2, 0, new int[0], UsesTp: false, Active: true)
		},
		{
			114,
			new Def(new int[2] { 200, 100 }, 100, 5, 0, new int[0], UsesTp: false, Active: true)
		},
		{
			115,
			new Def(new int[0], 55, 5, 0, new int[2] { 111, 1 }, UsesTp: true, Active: false)
		},
		{
			140,
			new Def(new int[0], 50, 5, 5, new int[2] { 20, 1 }, UsesTp: true, Active: false)
		},
		{
			141,
			new Def(new int[0], 50, 5, 5, new int[2] { 64, 1 }, UsesTp: true, Active: false)
		},
		{
			142,
			new Def(new int[0], 50, 5, 5, new int[2] { 5, 1 }, UsesTp: true, Active: false)
		},
		{
			143,
			new Def(new int[0], 50, 5, 5, new int[2] { 8, 1 }, UsesTp: true, Active: false)
		},
		{
			144,
			new Def(new int[0], 55, 5, 0, new int[2] { 7, 1 }, UsesTp: true, Active: false)
		},
		{
			145,
			new Def(new int[0], 55, 5, 0, new int[2] { 3, 1 }, UsesTp: true, Active: false)
		},
		{
			146,
			new Def(new int[0], 50, 5, 0, new int[2] { 41, 1 }, UsesTp: true, Active: false)
		},
		{
			147,
			new Def(new int[0], 55, 5, 0, new int[2] { 18, 1 }, UsesTp: true, Active: false)
		},
		{
			148,
			new Def(new int[0], 55, 5, 0, new int[2] { 34, 1 }, UsesTp: true, Active: false)
		},
		{
			150,
			new Def(new int[0], 55, 5, 0, new int[2] { 52, 1 }, UsesTp: true, Active: false)
		},
		{
			152,
			new Def(new int[0], 55, 5, 0, new int[2] { 72, 1 }, UsesTp: true, Active: false)
		},
		{
			153,
			new Def(new int[0], 50, 5, 5, new int[2] { 16, 1 }, UsesTp: true, Active: false)
		},
		{
			154,
			new Def(new int[0], 55, 5, 0, new int[2] { 9, 1 }, UsesTp: true, Active: false)
		},
		{
			155,
			new Def(new int[0], 50, 5, 5, new int[2] { 77, 1 }, UsesTp: true, Active: false)
		},
		{
			156,
			new Def(new int[0], 55, 5, 0, new int[2] { 75, 1 }, UsesTp: true, Active: false)
		},
		{
			157,
			new Def(new int[0], 50, 5, 5, new int[2] { 65, 1 }, UsesTp: true, Active: false)
		},
		{
			158,
			new Def(new int[0], 55, 5, 0, new int[2] { 79, 1 }, UsesTp: true, Active: false)
		},
		{
			159,
			new Def(new int[0], 50, 5, 1, new int[2] { 58, 1 }, UsesTp: true, Active: false)
		},
		{
			160,
			new Def(new int[0], 99, 5, 0, new int[2] { 1, 1 }, UsesTp: true, Active: false)
		},
		{
			161,
			new Def(new int[0], 50, 5, 3, new int[0], UsesTp: true, Active: false)
		},
		{
			162,
			new Def(new int[0], 50, 5, 5, new int[2] { 11, 1 }, UsesTp: true, Active: false)
		},
		{
			163,
			new Def(new int[0], 50, 5, 1, new int[2] { 1, 1 }, UsesTp: true, Active: false)
		},
		{
			165,
			new Def(new int[0], 55, 5, 0, new int[2] { 31, 1 }, UsesTp: true, Active: false)
		},
		{
			166,
			new Def(new int[0], 55, 5, 0, new int[2] { 24, 1 }, UsesTp: true, Active: false)
		},
		{
			167,
			new Def(new int[0], 55, 5, 0, new int[2] { 81, 1 }, UsesTp: true, Active: false)
		},
		{
			168,
			new Def(new int[0], 55, 5, 0, new int[2] { 103, 1 }, UsesTp: true, Active: false)
		},
		{
			169,
			new Def(new int[1] { 30 }, 1, 0, 1, new int[0], UsesTp: false, Active: true)
		},
		{
			172,
			new Def(new int[1], 1, 0, 1, new int[0], UsesTp: false, Active: false)
		},
		{
			173,
			new Def(new int[1], 1, 0, 1, new int[0], UsesTp: false, Active: false)
		},
		{
			174,
			new Def(new int[1], 1, 1, 1, new int[0], UsesTp: false, Active: false)
		},
		{
			175,
			new Def(new int[1] { 20 }, 10, 3, 10, new int[0], UsesTp: false, Active: true)
		},
		{
			176,
			new Def(new int[1] { 25 }, 15, 3, 10, new int[0], UsesTp: false, Active: true)
		},
		{
			178,
			new Def(new int[1] { 20 }, 20, 3, 10, new int[0], UsesTp: false, Active: false)
		},
		{
			179,
			new Def(new int[1] { 10 }, 1, 0, 10, new int[0], UsesTp: false, Active: false)
		},
		{
			180,
			new Def(new int[1] { 25 }, 15, 3, 10, new int[0], UsesTp: false, Active: true)
		},
		{
			181,
			new Def(new int[1], 1, 10, 2, new int[0], UsesTp: false, Active: false)
		},
		{
			182,
			new Def(new int[1], 1, 10, 2, new int[0], UsesTp: false, Active: false)
		},
		{
			183,
			new Def(new int[1], 1, 10, 0, new int[0], UsesTp: false, Active: false)
		},
		{
			184,
			new Def(new int[1], 1, 10, 2, new int[0], UsesTp: false, Active: false)
		},
		{
			185,
			new Def(new int[1], 1, 0, 1, new int[0], UsesTp: false, Active: false)
		},
		{
			186,
			new Def(new int[1] { 20 }, 20, 3, 10, new int[0], UsesTp: false, Active: false)
		},
		{
			187,
			new Def(new int[1], 1, 0, 1, new int[0], UsesTp: false, Active: false)
		},
		{
			190,
			new Def(new int[1] { 10 }, 1, 0, 1, new int[0], UsesTp: false, Active: true)
		},
		{
			191,
			new Def(new int[1], 20, 0, 10, new int[0], UsesTp: false, Active: false)
		},
		{
			192,
			new Def(new int[1], 20, 0, 10, new int[0], UsesTp: false, Active: false)
		},
		{
			193,
			new Def(new int[1], 20, 0, 10, new int[0], UsesTp: false, Active: false)
		},
		{
			194,
			new Def(new int[1], 20, 0, 10, new int[0], UsesTp: false, Active: false)
		},
		{
			195,
			new Def(new int[1], 0, 1, 20, new int[0], UsesTp: false, Active: false)
		},
		{
			196,
			new Def(new int[1], 1, 0, 0, new int[0], UsesTp: false, Active: false)
		},
		{
			197,
			new Def(new int[1], 1, 1, 0, new int[0], UsesTp: false, Active: false)
		},
		{
			200,
			new Def(new int[1], 2, 2, 8, new int[0], UsesTp: false, Active: false)
		},
		{
			201,
			new Def(new int[1], 1, 2, 8, new int[0], UsesTp: false, Active: false)
		},
		{
			210,
			new Def(new int[0], 55, 1, 0, new int[2] { 32, 1 }, UsesTp: true, Active: false)
		},
		{
			211,
			new Def(new int[0], 55, 5, 0, new int[2] { 50, 1 }, UsesTp: true, Active: false)
		},
		{
			212,
			new Def(new int[0], 55, 5, 0, new int[2] { 22, 1 }, UsesTp: true, Active: false)
		},
		{
			213,
			new Def(new int[0], 55, 5, 0, new int[2] { 62, 1 }, UsesTp: true, Active: false)
		},
		{
			214,
			new Def(new int[0], 55, 5, 0, new int[2] { 74, 1 }, UsesTp: true, Active: false)
		},
		{
			215,
			new Def(new int[0], 50, 5, 5, new int[2] { 46, 1 }, UsesTp: true, Active: false)
		},
		{
			216,
			new Def(new int[0], 55, 5, 0, new int[2] { 21, 1 }, UsesTp: true, Active: false)
		},
		{
			217,
			new Def(new int[0], 55, 5, 0, new int[2] { 73, 1 }, UsesTp: true, Active: false)
		},
		{
			218,
			new Def(new int[0], 55, 5, 0, new int[2] { 68, 1 }, UsesTp: true, Active: false)
		},
		{
			224,
			new Def(new int[0], 55, 5, 0, new int[2] { 36, 1 }, UsesTp: true, Active: false)
		},
		{
			225,
			new Def(new int[0], 55, 5, 0, new int[2] { 44, 1 }, UsesTp: true, Active: false)
		},
		{
			226,
			new Def(new int[0], 55, 5, 0, new int[2] { 60, 1 }, UsesTp: true, Active: false)
		},
		{
			227,
			new Def(new int[0], 55, 5, 0, new int[2] { 82, 1 }, UsesTp: true, Active: false)
		},
		{
			228,
			new Def(new int[0], 50, 5, 0, new int[2] { 2, 1 }, UsesTp: true, Active: false)
		},
		{
			229,
			new Def(new int[0], 55, 5, 0, new int[2] { 57, 1 }, UsesTp: true, Active: false)
		},
		{
			230,
			new Def(new int[1] { 80 }, 75, 3, 0, new int[0], UsesTp: false, Active: false)
		},
		{
			232,
			new Def(new int[1], 20, 2, 0, new int[0], UsesTp: false, Active: true)
		},
		{
			233,
			new Def(new int[1] { 80 }, 75, 3, 0, new int[0], UsesTp: false, Active: false)
		},
		{
			234,
			new Def(new int[1] { 80 }, 75, 2, 0, new int[0], UsesTp: false, Active: true)
		},
		{
			235,
			new Def(new int[1] { 80 }, 75, 2, 0, new int[0], UsesTp: false, Active: true)
		},
		{
			236,
			new Def(new int[1] { 60 }, 60, 2, 0, new int[0], UsesTp: false, Active: true)
		},
		{
			237,
			new Def(new int[1] { 80 }, 75, 2, 0, new int[0], UsesTp: false, Active: true)
		},
		{
			238,
			new Def(new int[2] { 200, 100 }, 85, 5, 0, new int[0], UsesTp: false, Active: true)
		},
		{
			239,
			new Def(new int[1] { 80 }, 75, 3, 0, new int[0], UsesTp: false, Active: false)
		},
		{
			240,
			new Def(new int[1] { 80 }, 75, 2, 0, new int[0], UsesTp: false, Active: true)
		},
		{
			241,
			new Def(new int[1] { 90 }, 80, 2, 0, new int[0], UsesTp: false, Active: true)
		},
		{
			242,
			new Def(new int[2] { 200, 100 }, 85, 5, 0, new int[0], UsesTp: false, Active: true)
		},
		{
			243,
			new Def(new int[2] { 200, 100 }, 85, 5, 0, new int[0], UsesTp: false, Active: true)
		},
		{
			244,
			new Def(new int[1] { 80 }, 75, 3, 0, new int[0], UsesTp: false, Active: false)
		},
		{
			245,
			new Def(new int[2] { 200, 100 }, 85, 5, 0, new int[0], UsesTp: false, Active: true)
		},
		{
			246,
			new Def(new int[1] { 20 }, 70, 0, 0, new int[0], UsesTp: false, Active: false)
		},
		{
			247,
			new Def(new int[0], 55, 5, 0, new int[6] { 107, 1, 108, 1, 109, 1 }, UsesTp: true, Active: false)
		},
		{
			248,
			new Def(new int[1], 15, 1, 0, new int[0], UsesTp: false, Active: false)
		},
		{
			249,
			new Def(new int[1] { 50 }, 65, 3, 0, new int[0], UsesTp: false, Active: true)
		},
		{
			258,
			new Def(new int[1] { 90 }, 80, 2, 0, new int[0], UsesTp: false, Active: true)
		},
		{
			260,
			new Def(new int[0], 55, 5, 0, new int[2] { 98, 1 }, UsesTp: true, Active: false)
		},
		{
			261,
			new Def(new int[1] { 25 }, 20, 3, 0, new int[0], UsesTp: false, Active: false)
		},
		{
			262,
			new Def(new int[1], 45, 2, 0, new int[2] { 82, 1 }, UsesTp: false, Active: true)
		},
		{
			263,
			new Def(new int[1] { 50 }, 40, 2, 0, new int[2] { 6, 1 }, UsesTp: false, Active: true)
		},
		{
			264,
			new Def(new int[1] { 90 }, 80, 2, 0, new int[2] { 240, 1 }, UsesTp: false, Active: true)
		},
		{
			265,
			new Def(new int[1] { 20 }, 20, 2, 0, new int[0], UsesTp: false, Active: false)
		},
		{
			266,
			new Def(new int[0], 55, 5, 0, new int[2] { 263, 1 }, UsesTp: true, Active: false)
		},
		{
			267,
			new Def(new int[1] { 70 }, 70, 2, 0, new int[2] { 44, 1 }, UsesTp: false, Active: true)
		},
		{
			268,
			new Def(new int[0], 60, 5, 0, new int[2] { 236, 1 }, UsesTp: true, Active: false)
		},
		{
			269,
			new Def(new int[0], 70, 5, 0, new int[2] { 97, 1 }, UsesTp: true, Active: false)
		},
		{
			270,
			new Def(new int[0], 60, 5, 0, new int[2] { 96, 1 }, UsesTp: true, Active: false)
		},
		{
			271,
			new Def(new int[0], 70, 5, 0, new int[2] { 267, 1 }, UsesTp: true, Active: false)
		},
		{
			272,
			new Def(new int[0], 60, 5, 0, new int[2] { 279, 1 }, UsesTp: true, Active: false)
		},
		{
			273,
			new Def(new int[0], 70, 5, 0, new int[2] { 101, 1 }, UsesTp: true, Active: false)
		},
		{
			274,
			new Def(new int[0], 60, 5, 0, new int[2] { 100, 1 }, UsesTp: true, Active: false)
		},
		{
			275,
			new Def(new int[0], 70, 5, 0, new int[2] { 99, 1 }, UsesTp: true, Active: false)
		},
		{
			278,
			new Def(new int[1] { 40 }, 35, 2, 0, new int[2] { 76, 1 }, UsesTp: false, Active: true)
		},
		{
			279,
			new Def(new int[1] { 60 }, 60, 2, 0, new int[0], UsesTp: false, Active: true)
		},
		{
			280,
			new Def(new int[0], 55, 5, 0, new int[2] { 278, 1 }, UsesTp: true, Active: false)
		},
		{
			281,
			new Def(new int[1], 1, 3, 0, new int[0], UsesTp: false, Active: false)
		},
		{
			282,
			new Def(new int[1] { 20 }, 15, 2, 50, new int[0], UsesTp: false, Active: true)
		},
		{
			283,
			new Def(new int[1] { 20 }, 15, 2, 0, new int[0], UsesTp: false, Active: true)
		},
		{
			284,
			new Def(new int[1] { 20 }, 20, 2, 0, new int[0], UsesTp: false, Active: true)
		},
		{
			285,
			new Def(new int[1] { 10 }, 20, 0, 0, new int[2] { 283, 1 }, UsesTp: false, Active: true)
		},
		{
			286,
			new Def(new int[1] { 30 }, 20, 3, 0, new int[0], UsesTp: false, Active: false)
		},
		{
			287,
			new Def(new int[1] { 25 }, 25, 2, 0, new int[2] { 284, 1 }, UsesTp: false, Active: true)
		},
		{
			288,
			new Def(new int[1] { 25 }, 25, 2, 0, new int[2] { 282, 1 }, UsesTp: false, Active: true)
		},
		{
			289,
			new Def(new int[1] { 25 }, 25, 3, 0, new int[0], UsesTp: false, Active: false)
		},
		{
			290,
			new Def(new int[1] { 30 }, 30, 3, 0, new int[0], UsesTp: false, Active: true)
		},
		{
			291,
			new Def(new int[1] { 30 }, 30, 2, 0, new int[0], UsesTp: false, Active: true)
		},
		{
			292,
			new Def(new int[1] { 40 }, 35, 2, 0, new int[2] { 288, 1 }, UsesTp: false, Active: true)
		},
		{
			293,
			new Def(new int[1] { 40 }, 35, 2, 0, new int[2] { 291, 1 }, UsesTp: false, Active: true)
		},
		{
			294,
			new Def(new int[1] { 50 }, 40, 2, 0, new int[2] { 287, 1 }, UsesTp: false, Active: true)
		},
		{
			295,
			new Def(new int[1] { 60 }, 45, 2, 0, new int[2] { 292, 1 }, UsesTp: false, Active: true)
		},
		{
			296,
			new Def(new int[1] { 45 }, 48, 3, 0, new int[0], UsesTp: false, Active: false)
		},
		{
			297,
			new Def(new int[1], 50, 5, 0, new int[0], UsesTp: false, Active: true)
		},
		{
			298,
			new Def(new int[1] { 60 }, 60, 2, 0, new int[0], UsesTp: false, Active: true)
		},
		{
			299,
			new Def(new int[1] { 70 }, 70, 2, 0, new int[0], UsesTp: false, Active: true)
		},
		{
			300,
			new Def(new int[1] { 80 }, 75, 3, 0, new int[0], UsesTp: false, Active: false)
		},
		{
			301,
			new Def(new int[1] { 80 }, 75, 2, 0, new int[0], UsesTp: false, Active: true)
		},
		{
			302,
			new Def(new int[1] { 90 }, 80, 2, 0, new int[0], UsesTp: false, Active: true)
		},
		{
			303,
			new Def(new int[2] { 200, 100 }, 85, 5, 0, new int[0], UsesTp: false, Active: true)
		},
		{
			304,
			new Def(new int[1] { 50 }, 30, 2, 0, new int[2] { 282, 1 }, UsesTp: false, Active: false)
		},
		{
			305,
			new Def(new int[1], 1, 0, 0, new int[0], UsesTp: false, Active: false)
		},
		{
			306,
			new Def(new int[0], 50, 5, 5, new int[2] { 282, 1 }, UsesTp: true, Active: false)
		},
		{
			307,
			new Def(new int[0], 50, 5, 0, new int[2] { 283, 1 }, UsesTp: true, Active: false)
		},
		{
			308,
			new Def(new int[0], 50, 5, 0, new int[2] { 284, 1 }, UsesTp: true, Active: false)
		},
		{
			309,
			new Def(new int[0], 50, 5, 0, new int[2] { 287, 1 }, UsesTp: true, Active: false)
		},
		{
			310,
			new Def(new int[0], 50, 5, 0, new int[2] { 288, 1 }, UsesTp: true, Active: false)
		},
		{
			311,
			new Def(new int[0], 55, 5, 0, new int[2] { 291, 1 }, UsesTp: true, Active: false)
		},
		{
			312,
			new Def(new int[0], 55, 5, 0, new int[2] { 292, 1 }, UsesTp: true, Active: false)
		},
		{
			313,
			new Def(new int[0], 55, 5, 0, new int[2] { 293, 1 }, UsesTp: true, Active: false)
		},
		{
			314,
			new Def(new int[0], 55, 5, 0, new int[2] { 294, 1 }, UsesTp: true, Active: false)
		},
		{
			315,
			new Def(new int[0], 55, 5, 0, new int[2] { 295, 1 }, UsesTp: true, Active: false)
		},
		{
			316,
			new Def(new int[0], 60, 5, 0, new int[2] { 298, 1 }, UsesTp: true, Active: false)
		},
		{
			317,
			new Def(new int[0], 70, 5, 0, new int[2] { 299, 1 }, UsesTp: true, Active: false)
		},
		{
			318,
			new Def(new int[1] { 90 }, 80, 2, 0, new int[0], UsesTp: false, Active: true)
		},
		{
			319,
			new Def(new int[1] { 60 }, 95, 3, 0, new int[0], UsesTp: false, Active: false)
		},
		{
			320,
			new Def(new int[1] { 60 }, 95, 3, 0, new int[0], UsesTp: false, Active: false)
		},
		{
			321,
			new Def(new int[1] { 60 }, 95, 3, 0, new int[0], UsesTp: false, Active: false)
		},
		{
			322,
			new Def(new int[1] { 60 }, 95, 3, 0, new int[0], UsesTp: false, Active: false)
		},
		{
			323,
			new Def(new int[1] { 60 }, 95, 3, 0, new int[0], UsesTp: false, Active: false)
		},
		{
			324,
			new Def(new int[2] { 200, 100 }, 100, 5, 0, new int[0], UsesTp: false, Active: false)
		},
		{
			325,
			new Def(new int[2] { 200, 100 }, 100, 5, 0, new int[0], UsesTp: false, Active: false)
		},
		{
			326,
			new Def(new int[2] { 200, 100 }, 100, 5, 0, new int[0], UsesTp: false, Active: false)
		},
		{
			327,
			new Def(new int[2] { 200, 100 }, 100, 5, 0, new int[0], UsesTp: false, Active: false)
		},
		{
			328,
			new Def(new int[2] { 200, 100 }, 100, 5, 0, new int[0], UsesTp: false, Active: false)
		},
		{
			329,
			new Def(new int[1] { 60 }, 95, 3, 0, new int[0], UsesTp: false, Active: false)
		},
		{
			330,
			new Def(new int[1] { 60 }, 95, 3, 0, new int[0], UsesTp: false, Active: false)
		},
		{
			331,
			new Def(new int[1] { 60 }, 95, 3, 0, new int[0], UsesTp: false, Active: false)
		},
		{
			332,
			new Def(new int[1] { 60 }, 95, 3, 0, new int[0], UsesTp: false, Active: false)
		},
		{
			333,
			new Def(new int[1] { 60 }, 95, 3, 0, new int[0], UsesTp: false, Active: false)
		},
		{
			334,
			new Def(new int[1] { 60 }, 95, 3, 0, new int[0], UsesTp: false, Active: false)
		},
		{
			335,
			new Def(new int[1] { 100 }, 95, 2, 0, new int[0], UsesTp: false, Active: true)
		},
		{
			336,
			new Def(new int[1] { 60 }, 95, 3, 0, new int[0], UsesTp: false, Active: false)
		},
		{
			337,
			new Def(new int[1] { 100 }, 95, 2, 0, new int[0], UsesTp: false, Active: true)
		},
		{
			338,
			new Def(new int[2] { 200, 100 }, 100, 5, 0, new int[0], UsesTp: false, Active: true)
		},
		{
			339,
			new Def(new int[1] { 100 }, 95, 2, 0, new int[0], UsesTp: false, Active: true)
		},
		{
			340,
			new Def(new int[1] { 60 }, 95, 3, 0, new int[0], UsesTp: false, Active: false)
		},
		{
			341,
			new Def(new int[1] { 60 }, 95, 3, 0, new int[0], UsesTp: false, Active: false)
		},
		{
			342,
			new Def(new int[1] { 100 }, 95, 2, 0, new int[0], UsesTp: false, Active: true)
		},
		{
			343,
			new Def(new int[2] { 200, 100 }, 100, 5, 0, new int[0], UsesTp: false, Active: true)
		},
		{
			344,
			new Def(new int[2] { 200, 100 }, 100, 5, 0, new int[0], UsesTp: false, Active: true)
		},
		{
			345,
			new Def(new int[2] { 200, 100 }, 100, 5, 0, new int[0], UsesTp: false, Active: true)
		},
		{
			501,
			new Def(new int[1], 1, 0, 0, new int[0], UsesTp: false, Active: false)
		},
		{
			502,
			new Def(new int[1], 50, 0, 0, new int[0], UsesTp: false, Active: false)
		},
		{
			503,
			new Def(new int[1], 75, 0, 0, new int[0], UsesTp: false, Active: false)
		},
		{
			504,
			new Def(new int[1] { 30 }, 1, 0, 1, new int[0], UsesTp: false, Active: true)
		},
		{
			505,
			new Def(new int[1] { 30 }, 1, 0, 1, new int[0], UsesTp: false, Active: true)
		},
		{
			506,
			new Def(new int[1], 1, 0, 1, new int[0], UsesTp: false, Active: false)
		},
		{
			511,
			new Def(new int[1], 1, 0, 1, new int[0], UsesTp: false, Active: false)
		}
	};

	public static readonly int[][] InitialSkills = new int[7][]
	{
		new int[3] { 5, 1, 0 },
		new int[3] { 46, 1, 1 },
		new int[3] { 169, 1, 2 },
		new int[3] { 190, 1, 6 },
		new int[3] { 174, 1, 102 },
		new int[3] { 179, 7, 103 },
		new int[3] { 511, 1, 104 }
	};

	public static int Cost(Def def, int rank)
	{
		return def.Costs[Math.Min(rank - 1, def.Costs.Length - 1)];
	}

	public static int Cap(Def def, int charLevel)
	{
		if (charLevel < def.RequiredLevel)
		{
			return 0;
		}
		int num = Math.Min(def.GrowMax0, 255);
		if (def.Interval != 0)
		{
			num = Math.Min(num, 1 + (charLevel - def.RequiredLevel) / def.Interval);
		}
		return num;
	}

	public static int AllocateSlot(IReadOnlySet<int> reserved, bool active)
	{
		if (active)
		{
			for (int i = 0; i < 14; i++)
			{
				if (!reserved.Contains(i))
				{
					return i;
				}
			}
		}
		int free = FreeListSlot(reserved);
		if (free >= 0) return free;
		throw new InvalidDataException("No native skill slot available");
	}

	internal static int FreeListSlot(IReadOnlySet<int> reserved)
	{
		for (int j = 102; j <= 254; j++)
		{
			if (!reserved.Contains(j))
			{
				return j;
			}
		}
		return -1;
	}
}
