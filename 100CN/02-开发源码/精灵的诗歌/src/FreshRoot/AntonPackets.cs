using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;

namespace FreshRoot;

// Anton raid wire formats. Behavior mirrors S100's AntonPackets
// (serve100-decompile, protocol-behavior reference only); re-implemented
// in FreshRoot style on top of Wire. Strings are U32 length + GBK bytes
// (the game's raid-packet reader), NOT Wire.PutStr (U16 + UTF-8).
// Op numbers: S2C noti 569-588, C2S cmd 650-662.
public static class AntonPackets
{
    static AntonPackets()
    {
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
    }

    private static readonly Encoding Gbk = Encoding.GetEncoding(54936);

    public static void PutStr(List<byte> w, string s, int maxBytes = 80)
    {
        byte[] bytes = Gbk.GetBytes(s ?? "");
        if (bytes.Length > maxBytes) bytes = bytes.Take(maxBytes).ToArray();
        Wire.PutU32(w, (uint)bytes.Length);
        w.AddRange(bytes);
    }

    private static void Z(List<byte> w, int n)
    {
        for (int i = 0; i < n; i++) w.Add(0);
    }

    // One raid member (used by the directory Object and the Modify create body).
    private static void Member(List<byte> w, CharRow row, uint raidId)
    {
        Wire.PutU16(w, (ushort)row.Id);
        w.Add(1);
        PutStr(w, row.Name, 30);
        w.Add((byte)row.Job);
        w.Add((byte)CharStore.GetGrowType(row));
        w.Add(0);
        w.Add(0);
        Wire.PutU32(w, (uint)row.Id);
        w.Add((byte)(raidId >> 16));
        w.Add((byte)(raidId >> 24));
        w.Add((byte)row.Level);
        Wire.PutU32(w, 0);
        Wire.PutU16(w, 0);
        Wire.PutU32(w, 0);
        w.Add(0);
        PutStr(w, "", 30);
        w.Add(0);
        Wire.PutU16(w, 0);
        Wire.PutU32(w, 0);
        Wire.PutU32(w, 0);
        w.Add(0);
        w.Add(0);
        Wire.PutU32(w, 0);
        w.Add(0);
        Wire.PutU16(w, 0);
        w.Add(0);
        Wire.PutU32(w, 0);
        Z(w, 3);
        Wire.PutU32(w, 0);
        Wire.PutU32(w, 0);
        w.Add(0);
    }

    // One raid object (directory entry + create body).
    private static void Object(List<byte> w, AntonRaid raid, CharRow row)
    {
        Wire.PutU32(w, raid.Id);
        PutStr(w, raid.Title, 80);
        w.Add(raid.RaidType);
        w.Add((byte)raid.State);
        w.Add((byte)raid.Phase);
        Wire.PutU32(w, 0);
        Z(w, 8);
        w.Add(7);
        Z(w, 2);
        Member(w, row, raid.Id);
    }

    // 本版 02A4E7E0，名单跟在详情之后或单独返回。两个入口共用相同的成员布局。
    private static void Members(List<byte> w, AntonRaid raid, IReadOnlyList<CharRow> members)
    {
        w.Add(checked((byte)members.Count));
        foreach (var member in members) Member(w, member, raid.Id);
    }

    // 38.9.12.0, C1353, 02FF0D20. 0 = 团资料，1 = 名单，2 = 两者。
    // 拒绝回调在错误码之后也会读取查询类型和团号。
    public static byte[] Info(uint id, byte part, AntonRaid raid, CharRow leader, IReadOnlyList<CharRow> members)
    {
        bool found = id != 0 && part <= 2 && raid?.Id == id && leader != null &&
            leader.Id == raid.CharacterId && members is { Count: > 0 and <= 255 } && members[0].Id == leader.Id;
        var w = new List<byte>(found ? Packets.Ack() : Packets.Fail(21));
        w.Add(part);
        Wire.PutU32(w, id);
        if (!found) return w.ToArray();
        if (part is 0 or 2) Object(w, raid, leader);
        if (part is 1 or 2) Members(w, raid, members);
        return w.ToArray();
    }

    // noti 577 RAID_LIST (directory): U32(count) + [Object + U8(1)] per raid.
    public static byte[] Directory(IEnumerable<(AntonRaid Raid, CharRow Row)> raids)
    {
        List<byte> w = new();
        var list = raids.ToArray();
        Wire.PutU32(w, (uint)list.Length);
        foreach (var (raid, row) in list)
        {
            Object(w, raid, row);
            w.Add(1);
        }
        return w.ToArray();
    }

    // noti 578 RAID_MODIFY, kind 0 = create (Object + members), 2 = object only.
    public static byte[] Modify(AntonRaid raid, CharRow row, int kind, IReadOnlyList<CharRow>? members=null)
    {
        List<byte> w = new();
        Wire.PutU32(w, raid.Id);
        Wire.PutU32(w, (uint)kind);
        if (kind == 0)
        {
            Object(w, raid, row);
            Members(w, raid, members ?? new[] { row });
        }
        else if (kind == 2)
        {
            Object(w, raid, row);
        }
        return w.ToArray();
    }

    // noti 578 RAID_MODIFY, kind 1 = remove.
    public static byte[] ModifyRemove(uint raidId)
    {
        List<byte> w = new();
        Wire.PutU32(w, raidId);
        Wire.PutU32(w, 1u);
        return w.ToArray();
    }

    // noti 574 RAID_STATE: [state, phase].
    public static byte[] State(AntonRaid raid)
        => new byte[] { (byte)raid.State, (byte)raid.Phase };

    // noti 570 RAID_SET_SYMBOL: U8 count + sorted (U32 key, U32 value).
    public static byte[] Symbols(AntonRaid raid)
    {
        List<byte> w = new();
        var entries = raid.Symbols.OrderBy(kv => kv.Key).ToArray();
        w.Add((byte)entries.Length);
        foreach (var kv in entries)
        {
            Wire.PutU32(w, (uint)kv.Key);
            Wire.PutU32(w, (uint)kv.Value);
        }
        return w.ToArray();
    }

    // noti 572 RAID_DUNGEON_STATE: U8(0) + U8 count + sorted
    // (U32 dungeon, U8 state) + U32 hatchery (Symbols[8] if Symbols[7] > 0).
    public static byte[] Dungeons(AntonRaid raid)
    {
        List<byte> w = new();
        w.Add(0);
        var entries = raid.DungeonStates.OrderBy(kv => kv.Key).ToArray();
        w.Add((byte)entries.Length);
        foreach (var kv in entries)
        {
            Wire.PutU32(w, (uint)kv.Key);
            w.Add((byte)kv.Value);
        }
        uint hatchery = raid.GetSymbol(7) > 0 ? (uint)raid.GetSymbol(8) : 0u;
        Wire.PutU32(w, hatchery);
        return w.ToArray();
    }

    // noti 571 RAID_DUNGEON_PARTICIPATION_INFO:
    // U8(1) U32 dungeon U8(entered) U8(1) U16 charId.
    public static byte[] Participation(int dungeon, bool entered, int charId)
    {
        List<byte> w = new();
        w.Add(1);
        Wire.PutU32(w, (uint)dungeon);
        w.Add((byte)(entered ? 1 : 0));
        w.Add(1);
        Wire.PutU16(w, (ushort)charId);
        return w.ToArray();
    }

    // noti 585 RAID_ENTRY_COST_INFO: U32(1) U16 charId U8 ready U16 ticket count.
    public static byte[] EntryCost(int charId, bool ready, int ticketCount)
    {
        List<byte> w = new();
        Wire.PutU32(w, 1u);
        Wire.PutU16(w, (ushort)charId);
        w.Add((byte)(ready ? 1 : 0));
        Wire.PutU16(w, (ushort)ticketCount);
        return w.ToArray();
    }

    // noti 583 RAID_SET_TIMER: U8 kind + U32 dungeon + U32 due + U32 remaining.
    public static byte[] Timer(AntonTimer timer, long now)
    {
        List<byte> w = new();
        w.Add((byte)timer.Kind);
        Wire.PutU32(w, (uint)timer.Dungeon);
        Wire.PutU32(w, (uint)timer.Due);
        Wire.PutU32(w, (uint)Math.Max(0, timer.Due - now));
        return w.ToArray();
    }

    // noti 584 RAID_REMAIN_TIME: U8 kind + U32 seconds.
    public static byte[] Remaining(int kind, int seconds)
    {
        List<byte> w = new();
        w.Add((byte)kind);
        Wire.PutU32(w, (uint)Math.Max(0, seconds));
        return w.ToArray();
    }

    // noti 588 RAID_RESULT: U8(0) U8 phase U32 clearSeconds U16 deaths
    // U8(rank+2) U8(0).
    public static byte[] Result(AntonRaid raid)
    {
        List<byte> w = new();
        w.Add(0);
        w.Add((byte)raid.Phase);
        Wire.PutU32(w, (uint)raid.ClearSeconds);
        Wire.PutU16(w, (ushort)raid.Deaths);
        w.Add((byte)(AntonRaidCatalog.ResolveRank(raid.Deaths) + 2));
        w.Add(0);
        return w.ToArray();
    }

    // noti 587 RAID_REWARD_LIST: U8 type(0/1/3) U8 rowcount(0/1) +
    // [U16 charId U8 card Str name U8 job U8 itemcount(0/1) +
    //  (U8 flags U32 itemId U16 count U8(0) U32(0) U32(0))].
    public static byte[] Reward(AntonRaid raid, int type, CharRow row)
    {
        List<byte> w = new();
        w.Add((byte)type);
        AntonLoot loot = raid.Rewards.TryGetValue(type, out var l) ? l : new AntonLoot(0, 0, 0);
        int card = raid.SelectedCards.TryGetValue(type, out int c) ? c : 0;
        w.Add(1);
        Wire.PutU16(w, (ushort)row.Id);
        w.Add((byte)card);
        PutStr(w, row.Name, 30);
        w.Add((byte)row.Job);
        bool hasItem = loot.ItemId != 0 && loot.Count > 0;
        w.Add((byte)(hasItem ? 1 : 0));
        if (hasItem)
        {
            w.Add((byte)loot.Flags);
            Wire.PutU32(w, (uint)loot.ItemId);
            Wire.PutU16(w, (ushort)loot.Count);
            w.Add(0);
            Wire.PutU32(w, 0);
            Wire.PutU32(w, 0);
        }
        return w.ToArray();
    }

    // 02A56454 回到 02A56040，每件按 1+4+2+1+4+4 读取。外层按角色循环。
    // 一次领取对应的物品已在 C46 后冻结，单个数量超出 U16 时分行展示。
    public static byte[] RaidItems(CharRow actor,byte card,(uint Item,uint Count)[] items)
    {
        var data=new List<byte>{1,1};
        Wire.PutU16(data,(ushort)actor.Id);
        data.Add(card);
        PutStr(data,actor.Name,30);
        data.Add((byte)actor.Job);
        int pos=data.Count;
        data.Add(0);
        foreach(var (item,count) in items)
        {
            if(item==0)continue;
            uint left=count;
            while(left>0 && data[pos]<byte.MaxValue)
            {
                ushort part=(ushort)Math.Min(left,ushort.MaxValue);
                data.Add(0);
                Wire.PutU32(data,item);
                Wire.PutU16(data,part);
                data.Add(0);
                Wire.PutU32(data,0);
                Wire.PutU32(data,0);
                left-=part;
                data[pos]++;
            }
        }
        return data.ToArray();
    }

    // noti 575 RAID_MESSAGE style failure: U8(0) U16 code (used by
    // AntonProject for out-of-band failures like "raid state changed").
    public static byte[] Failure(int code)
    {
        List<byte> w = new();
        w.Add(0);
        Wire.PutU16(w, (ushort)code);
        return w.ToArray();
    }
}
