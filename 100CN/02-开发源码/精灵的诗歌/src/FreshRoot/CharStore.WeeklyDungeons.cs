#nullable enable
using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.Linq;
using System.Text;

namespace FreshRoot;

public sealed partial class CharStore
{
    // CN100 adventurersystem2018.etc [first weekly dungeon info config].
    private static readonly byte[] WeeklyDefaults = [27,26,19,22,24];
    private static Encoding WeeklyNameEncoding => Encoding.GetEncoding(54936);

    // The native display table has 28 indices. Five retired indices have no
    // display rule in this client. Empty positions use 0xff, not dungeon 0.
    private static bool WeeklyIndex(byte id) =>
        id is 0 or 1 or 4 or (>=6 and <=15) or 17 or (>=19 and <=27);

    private static bool ValidWeeklySelection(byte[] values)
    {
        if (values.Length!=5) return false;
        var seen=new HashSet<byte>();
        return values.All(id=>id==byte.MaxValue || (WeeklyIndex(id) && seen.Add(id)));
    }

    // C783 and N708 share the same five-byte layout. Never persist a read,
    // including the first visit to a character with no saved selection.
    internal byte[]? WeeklyDungeons(CharRow expected,byte[]? selection=null)
    {
        if (PostgresUp || (selection!=null && !ValidWeeklySelection(selection))) return null;
        lock (_gate)
        {
            if (!_file.Characters.Any(c=>c.AccountId==expected.AccountId && c.Id==expected.Id)) return null;
            var data=AdventureData(expected.AccountId);
            var saved=data.WeeklyDungeons;
            if (selection==null) return (saved!=null && ValidWeeklySelection(saved) ? saved : WeeklyDefaults).ToArray();
            if (saved==null || !saved.SequenceEqual(selection))
                SaveAdventureData(expected.AccountId,data with { WeeklyDungeons=selection.ToArray() });
            return selection.ToArray();
        }
    }

    private CharRow[] WeeklyRoster(CharRow expected)
    {
        if (PostgresUp) return [];
        lock (_gate)
        {
            var account=_file.Characters.Where(c=>c.AccountId==expected.AccountId)
                .OrderBy(c=>c.Slot).ThenBy(c=>c.Id).ToArray();
            return account.Any(c=>c.Id==expected.Id) ? account : [];
        }
    }

    private static bool PutWeeklyName(List<byte> output,string name)
    {
        var raw=WeeklyNameEncoding.GetBytes(name);
        if (raw.Length is <1 or >=30 || name.Contains('\0')) return false;
        Wire.PutU32(output,(uint)raw.Length);
        output.AddRange(raw);
        return true;
    }

    // C781 requests the account's character list for the selected region.
    // N705 also feeds the name list. Its weekly tab filters to Lv95+ itself.
    internal byte[]? WeeklyCharacters(CharRow expected,byte region)
    {
        var roster=WeeklyRoster(expected);
        if (roster.Length is 0 or >byte.MaxValue) return null;
        var output=new List<byte>{region,(byte)roster.Length};
        foreach (var member in roster)
        {
            if (!PutWeeklyName(output,member.Name)) return null;
            output.Add(member.Id==expected.Id ? (byte)1 : (byte)0);
            Wire.PutU16(output,(ushort)Math.Clamp(member.Level,1,100));
            output.Add((byte)member.Job);
            output.Add((byte)AdventureRules.Branch(member));
            output.Add((byte)AdventureRules.Stage(member));
            output.Add(0);
        }
        return output.ToArray();
    }

    // C782 has a region, a column (28 means initial fetch), up to fourteen
    // names and no account ID. Resolve only names from the current account.
    internal byte[]? WeeklyCounts(CharRow expected,byte[] body)
    {
        if (body.Length<3 || body[1]>28 || body[2] is 0 or >14) return null;
        var roster=WeeklyRoster(expected);
        if (roster.Length==0) return null;
        var now=DateTimeOffset.UtcNow;
        var output=new List<byte>{body[0],body[2]};
        var selected=new HashSet<int>();
        int offset=3;
        for (int i=0;i<body[2];i++)
        {
            if (body.Length-offset<4) return null;
            int length=BinaryPrimitives.ReadInt32LittleEndian(body.AsSpan(offset));
            offset+=4;
            if (length is <1 or >=30 || body.Length-offset<length) return null;
            string name=WeeklyNameEncoding.GetString(body,offset,length);
            offset+=length;
            var member=roster.FirstOrDefault(c=>c.Name==name);
            if (member==null || !selected.Add(member.Id) || !PutWeeklyName(output,member.Name)) return null;
            output.AddRange(WeeklyRecord(member,now));
        }
        return offset==body.Length ? output.ToArray() : null;
    }

    // N706 has 28 used counts, 28 daily counts and 28 availability bytes.
    // The UI subtracts used counts from its own PVF caps. Daily-only special
    // rewards use the second array. Untracked content displays a dash. Using
    // -100 there would instead keep the native client requesting a refill.
    private byte[] WeeklyRecord(CharRow member,DateTimeOffset now)
    {
        var record=new byte[252];
        if (member.Level<95) return record;
        var counters=GetDungeonCounts(member,now);
        void Set(int column,int weekly,int daily)
        {
            if (GmPanelRates.UnlimitedEntries && column is 9 or 17 or 19 or 21) weekly=daily=0;
            BinaryPrimitives.WriteInt32LittleEndian(record.AsSpan(4*column),Math.Max(0,weekly));
            BinaryPrimitives.WriteInt32LittleEndian(record.AsSpan(112+4*column),Math.Max(0,daily));
            record[224+column]=1;
        }
        Set(0,counters.PreyWeekly,counters.PreyDaily);
        Set(1,counters.CosmoFiendWeekly,counters.CosmoFiendDaily);
        Set(7,counters.FiendWeekly,counters.FiendDaily);
        Set(9,counters.OculusWeekly,counters.OculusDaily);
        var special = WeeklySpecialCounts(member);
        foreach (int column in new[] {10,11,12,13,21,26})
            Set(column, column == 21 ? special.Weekly : 0, special.Daily[column]);
        Set(14,0,counters.OculusAbyssRewardDaily);
        Set(15,counters.SiroccoRaidWeekly,counters.SiroccoRaidDaily);
        Set(17,counters.ExileWeekly,counters.ExileDaily);
        Set(19,counters.BlackCrowWeekly,counters.BlackCrowDaily);
        var challenge=GetSiroccoChallengeState(member,now);
        Set(20,challenge.Weekly,challenge.Daily);
        Set(22,0,counters.BlackCrowDaily522);
        Set(23,0,counters.BlackCrowDaily523);
        Set(24,0,counters.BlackCrowDaily524);
        Set(25,0,counters.BlackCrowDaily525);
        Set(27,counters.OzmaWeekly,counters.OzmaDaily);
        return record;
    }
}
