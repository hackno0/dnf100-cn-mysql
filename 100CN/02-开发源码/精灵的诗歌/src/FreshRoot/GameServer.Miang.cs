using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;

namespace FreshRoot;

public sealed partial class MiangRunState
{
    public Guid Admission { get; }
    public MiangCatalog.CompassDef Compass { get; }
    public MiangCatalog.FloorDef Floor { get; }
    public MiangCatalog.DungeonTemplate Template { get; }
    public byte[] Options { get; }
    public byte NormalCount { get; }
    public byte FollowerCount { get; }
    public ushort FusionPower { get; }
    public int RemainingNormal { get; set; }
    public int RemainingFollower { get; set; }
    public int OwnerCharId { get; }
    public string OwnerAccount { get; }
    public bool Cleared { get; set; }
    public uint NextDropKey { get; set; } = 60000;
    public ushort NextDropScene { get; set; } = 600;

    public Dictionary<int, (ushort Actor, uint Code, byte Level, byte Type, byte Special, byte Ai)[]> RoomMonsters { get; } = new();
    public Dictionary<int, Dictionary<ushort, string>> MonsterRoles { get; } = new();

    public MiangRunState(MiangCatalog.CompassDef compass, byte[] compassRaw, int ownerCharId, string ownerAccount, int seed, Guid? admission=null)
    {
        var cat = MiangCatalog.Current;
        Compass = compass;
        Floor = cat.FloorsById[compass.Floor];
        Admission=admission??Guid.NewGuid();
        var basis=cat.FindDungeon((uint)compass.DungeonId) ?? throw new InvalidDataException("Miang dungeon template missing");
        (Template,Maze)=LayoutFor(basis,new Random(seed).Next(100));
        Options = compassRaw.AsSpan(128, 8).ToArray();
        FollowerCount = compassRaw[136];
        NormalCount = compassRaw[137];
        FusionPower = BinaryPrimitives.ReadUInt16LittleEndian(compassRaw.AsSpan(138));
        RemainingNormal = NormalCount;
        RemainingFollower = FollowerCount;
        OwnerCharId = ownerCharId;
        OwnerAccount = ownerAccount;

        ReadRestrictions();
        BuildRooms(seed);
    }

    private void BuildRooms(int seed)
    {
        var cat = MiangCatalog.Current;
        var rng = new Random(seed);

        int addCommon = !Compass.Special ? NormalCount : 0;
        int addFollower = !Compass.Special ? FollowerCount : 0;

        // The 620 ordinary dungeons use fourteen maps for their 1,040
        // [miang devil palace alter map list] cells. Use the original grid
        // because treasure variants can replace the room's map resource.
        var basis=cat.FindDungeon((uint)Compass.DungeonId)!;
        var altars=basis.Rooms.Where(r=>IsAltar(r.MapId)).Select(r=>r.Index).ToArray();
        var beasts=Options.Where(v=>v is >=146 and <=149).Distinct().Take(altars.Length).ToArray();
        var eligible = Template.Rooms
            .Where(r => r.Index!=0 && !IsBoss(r.Index) && !altars.Contains(r.Index) &&
                (MiangVariants.Treasures.ContainsKey(r.MapId) || (cat.FindMap(r.MapId)?.EventPos.Length ?? 0)>0))
            .ToArray();
        // A beast takes the place of one altar follower, never the final boss.
        int followers=Math.Min(addFollower,altars.Length-beasts.Length);

        for (int rIdx = 0; rIdx < Template.Rooms.Length; rIdx++)
        {
            var r = Template.Rooms[rIdx];
            var map = cat.FindMap(r.MapId);
            var list = new List<(ushort Actor, uint Code, byte Level, byte Type, byte Special, byte Ai)>();
            var roles = new Dictionary<ushort, string>();
            ushort actor = 403;

            if (map != null)
            {
                foreach (var m in map.Monsters)
                {
                    byte mType = (byte)Math.Clamp(m.Type, 0, 255);
                    byte mLvl = (byte)Math.Clamp(m.Level, 1, 255);
                    list.Add((actor, (uint)m.Code, mLvl, mType, 0, 255));
                    roles[actor] = m.Boss ? "boss" : (m.Type == 2 ? "follower" : "common");
                    actor++;
                }
            }

            if(MiangVariants.Treasures.TryGetValue(r.MapId,out var treasure))
            {
                list.Add((actor,treasure,(byte)Template.BasisLevel,0,0,255));
                roles[actor++]="treasure";
            }

            // Inject dynamic common/follower monsters for this room
            int posInEligible = Array.FindIndex(eligible, e => e.MapId == r.MapId && e.Index == r.Index);
            if (posInEligible >= 0 && eligible.Length > 0)
            {
                int nCommon = addCommon / eligible.Length + (posInEligible < addCommon % eligible.Length ? 1 : 0);
                byte basisLvl = (byte)Math.Clamp(Template.BasisLevel, 1, 255);

                for (int i = 0; i < nCommon && Template.Common.Length > 0; i++)
                {
                    uint code = (uint)Template.Common[rng.Next(Template.Common.Length)];
                    list.Add((actor, code, basisLvl, 0, 0, 255));
                    roles[actor] = "common";
                    actor++;
                }
            }
            int altar=Array.IndexOf(altars,r.Index);
            if (altar>=0 && altar<beasts.Length)
            {
                byte option=beasts[altar];
                list.Add((actor,VillainCode(option),(byte)Template.BasisLevel,2,0,255));
                roles[actor++]="villain";
            }
            else if(altar>=beasts.Length && altar<beasts.Length+followers && Template.Follower.Length>0)
            {
                uint code=(uint)Template.Follower[rng.Next(Template.Follower.Length)];
                list.Add((actor,code,(byte)Template.BasisLevel,2,0,255));
                roles[actor++]="follower";
            }

            RoomMonsters[r.Index] = list.ToArray();
            MonsterRoles[r.Index] = roles;
        }
    }

    private static bool IsAltar(int map) => map is 400000737 or 400000791 or 400000756 or 400000813 or
        400000773 or 400001190 or 400000736 or 400000793 or 400000775 or 400001192 or
        400001714 or 400000755 or 400000812 or 400001716;

    // list/monster.lst, VillainFirst..Fourth and instancebuff 146..149.
    internal static uint VillainCode(byte option) => option switch
    {
        146=>407000676,147=>407000677,148=>407000678,149=>407000683,_=>0
    };

    public (uint MapId, int Index) RoomAt(byte x, byte y)
    {
        foreach (var r in Template.Rooms)
            if (r.X == x && r.Y == y) return ((uint)r.MapId, r.Index);
        return (0u, -1);
    }

    public byte[] BuildDungeonInfo1926()
    {
        var b = new List<byte>(18);
        b.AddRange(Options);
        b.Add(FollowerCount);
        b.Add(NormalCount);
        Wire.PutU32(b, (uint)Compass.Floor);
        Wire.PutU32(b, FusionPower);
        return b.ToArray();
    }
}

public sealed partial class GameServer
{
    private static byte[] MiangDungeonAck(uint result, byte action, int slot)
    {
        var b = new List<byte>(10) { 1 };
        Wire.PutU32(b, result);
        b.Add(action);
        Wire.PutU32(b, unchecked((uint)slot));
        return b.ToArray();
    }

    private static byte[] MiangItemResultAck(uint result, int slot)
    {
        var b = new List<byte>(9) { 1 };
        Wire.PutU32(b, result);
        Wire.PutU32(b, unchecked((uint)slot));
        return b.ToArray();
    }

    private static byte[] MiangEnterableCompass1927(JadeItem? compass)
    {
        if (compass == null) return new byte[] { 1 };
        var b = new List<byte>(154) { 0 };
        var raw = (byte[])compass.Raw.Clone();
        BitConverter.GetBytes((ushort)compass.Slot).CopyTo(raw, 0);
        BitConverter.GetBytes(1u).CopyTo(raw, 6);
        b.AddRange(raw);
        return b.ToArray();
    }

    private static byte[] MiangFundingPrice2051(ushort member, uint price)
    {
        var b = new List<byte>(8);
        Wire.PutU16(b, member);
        Wire.PutU16(b, 0);
        Wire.PutU32(b, price);
        return b.ToArray();
    }

    private MoveOutcome MoveMiangItemspace(GameSession s, byte srcList, ushort srcSlot, byte dstList, ushort dstSlot, uint count,
        uint sourceItem, uint targetItem, uint targetCount)
    {
        if (s.Selected == null || count > 1) return MoveFail("miang invalid count");
        if (srcList == 47 && dstList == 47)
        {
            // 本版解封确认 C19 (02E1BB0E) 按交换两端发，先发空装备格。
            // 原请求的两格保持不变，仅把实际有物品的一端交给 MoveOddItem。
            bool exchange = targetItem != 0 && count == 0 && targetCount == 0
                && ((srcSlot is >= 200 and <= 208 && dstSlot < 200) ||
                    (dstSlot is >= 200 and <= 208 && srcSlot < 200));
            bool reverse = exchange && sourceItem == 0;
            if (exchange)
            {
                var items = JadeInventory.Read(s.Selected);
                if ((items.FirstOrDefault(i => i.Slot == srcSlot)?.ItemId ?? 0) != sourceItem ||
                    !items.Any(i => i.Slot == dstSlot && i.ItemId == targetItem))
                    return MoveFail("odd exchange selection changed");
            }
            var res = reverse ? _store.MoveOddItem(s.Selected, dstSlot, srcSlot)
                              : _store.MoveOddItem(s.Selected, srcSlot, dstSlot);
            if (res.Row == null) return MoveFail("odd move rejected");
            ApplyTicketRow(s, res.Row);
            return new MoveOutcome(true, "", res.ItemId, 1, reverse ? dstSlot : res.DstSlot, false, srcSlot >= 200 || dstSlot is >= 200 and <= 208 || res.DstSlot >= 200, new());
        }
        if (srcList == 48 && dstList == 48)
        {
            if (s.MiangPlacedSlot >= 0 && (srcSlot == s.MiangPlacedSlot || dstSlot == s.MiangPlacedSlot))
                return MoveFail("placed compass locked");
            var res = _store.MoveCompassItem(s.Selected, srcSlot, dstSlot);
            if (res.Row == null) return MoveFail("compass move rejected");
            ApplyTicketRow(s, res.Row);
            return new MoveOutcome(true, "", res.ItemId, 1, res.DstSlot, false, false, new());
        }
        return MoveFail($"miang unsupported route {srcList}->{dstList}");
    }

    private const string MiangClosedNotice="云上长安战未央当前未开启，未消耗物品。";

    private async Task HandleMiangDisassembleAsync(Stream stream, GameSession s, byte[] body)
    {
        if (!CurrentPlayer(s) || body.Length < 8)
        {
            await SendAsync(stream, s, 1, 26, Packets.Fail(20), "miang-disjoint-bad");
            return;
        }
        byte list = body[0];
        ushort toolSlot = BitConverter.ToUInt16(body, 1);
        uint npcId = BitConverter.ToUInt32(body, 3);
        int count = body[7];
        if (!Activities.Enabled(2535))
        {
            await SendAsync(stream,s,1,26,Packets.Fail(20),"miang-disjoint-closed");
            await ActivityFeedbackAsync(stream,s,MiangClosedNotice);
            return;
        }
        // 200618_miang NPCs exposing [disjoint item] and [open visible event] 2535.
        if (s.Phase!="Town" || npcId is not (400001114 or 400001139 or 400001144 or 400001146 or 400001147) ||
            list != 47 || toolSlot != ushort.MaxValue || count < 1 || count > 56 || body.Length != 8 + 2 * count)
        {
            await SendAsync(stream, s, 1, 26, Packets.Fail(20), "miang-disjoint-badbody");
            return;
        }
        var slots = new List<ushort>(count);
        for (int i = 0; i < count; i++) slots.Add(BitConverter.ToUInt16(body, 8 + 2 * i));

        var committed = _store.CommitMiangDisassembly(s.Selected!, slots);
        if (committed.Row == null || committed.Rewards == null)
        {
            await SendAsync(stream, s, 1, 26, Packets.Fail(20), "miang-disjoint-rejected");
            return;
        }
        ApplyTicketRow(s, committed.Row);
        var w = new List<byte> { 1, (byte)slots.Count };
        foreach (ushort slot in slots) Wire.PutU16(w, slot);
        w.Add(47);
        Wire.PutU16(w, toolSlot);
        w.Add((byte)committed.Rewards.Count);
        foreach (var (slot, itemId, granted) in committed.Rewards)
        {
            Wire.PutU16(w, slot);
            Wire.PutU32(w, itemId);
            Wire.PutU32(w, granted);
        }
        await SendAsync(stream, s, 1, 26, w.ToArray(), "miang-disjoint-done26");
        await SendItemMain13Async(stream, s);
        await SendJadesAsync(stream, s);
        _log.Write($"DIAG miang-disjoint char={s.Selected!.Id} npc={npcId} slots={slots.Count} rewards={string.Join(",", committed.Rewards.Select(r => r.ItemId + "x" + r.Granted))}");
    }

    private async Task HandleMiangPacketAsync(Stream stream, GameSession s, string remote, ushort op, byte[] body)
    {
        if (!CurrentPlayer(s))
        {
            await SendAsync(stream, s, 1, op, Packets.Fail(19), "miang-unauth");
            return;
        }
        // 38.9.12.0 sends a separate 13-byte structure prefix inside the frame.
        // Keep the existing direct payload form, but never try two interpretations.
        int size=op switch
        {
            1782 => 5, 1783 => 21, 1784 or 1823 => 12, 1822 => 32, 1891 => 4, _ => 0
        };
        if (size==0 || (body.Length!=size && body.Length!=13+size))
        {
            var error=op is 1783 or 1784 or 1822 or 1823 ? MiangItemResultAck(4,-1) : Packets.Fail(19);
            await SendAsync(stream,s,1,op,error,"miang-invalid-size");
            return;
        }
        if (body.Length!=size) body=body[13..];
        // A preview never paid the entry fee. Removing it is allowed even after the GM closes the event.
        if (!Activities.Enabled(2535) && !(op==1782 && body[0]==1))
        {
            if (s.Phase=="Town" && (op is 1782 or 1891))
            {
                s.MiangPlacedSlot=-1;
                s.MiangPreview=null;
                s.MiangPlacedOwner=0;
                s.MiangFundingPrice=0;
                await SendAsync(stream,s,0,1927,MiangEnterableCompass1927(null),"miang-closed-1927");
            }
            var reply=op switch
            {
                1782 => MiangDungeonAck(4,body[0],BitConverter.ToInt32(body,1)),
                1783 or 1784 or 1822 or 1823 => MiangItemResultAck(4,-1),
                _ => Packets.Fail(19)
            };
            await SendAsync(stream,s,1,op,reply,"miang-closed");
            await ActivityFeedbackAsync(stream,s,MiangClosedNotice);
            return;
        }
        switch (op)
        {
            case 1782: // MIANG_DEVIL_PALACE_DUNGEON (5 bytes: action:u8, slot:i32)
            {
                byte action = body[0];
                int slot = BitConverter.ToInt32(body, 1);
                if (action == 0) // Place
                {
                    if (s.Phase!="Town" || s.MiangRun!=null || slot < 0 || slot > 99) { await SendAsync(stream, s, 1, 1782, MiangDungeonAck(4, action, slot), "miang-place-badslot"); return; }
                    var compass = JadeInventory.ReadCompasses(s.Selected!).FirstOrDefault(c => c.Slot == slot);
                    if (compass==null || !CharStore.ValidCompass(compass)) { await SendAsync(stream, s, 1, 1782, MiangDungeonAck(4, action, slot), "miang-place-missing"); return; }
                    var def = MiangCatalog.Current.FindCompass(compass.ItemId);
                    if (def == null || s.Selected!.Level < def.MinLevel)
                    {
                        await SendAsync(stream, s, 1, 1782, MiangDungeonAck(7, action, slot), "miang-place-level");
                        await ActivityFeedbackAsync(stream,s,def==null ? "未央幻境 · 请重新选择有效的司南。" :
                            $"未央幻境 · {def.Floor} 阶司南需要 {def.MinLevel} 级，未扣司南。");
                        return;
                    }
                    s.MiangPlacedSlot = slot;
                    s.MiangPlacedOwner=s.Selected.Id;
                    s.MiangPreview=compass with {Raw=(byte[])compass.Raw.Clone()};
                    await SendCompassesAsync(stream, s);
                    await SendAsync(stream, s, 0, 1927, MiangEnterableCompass1927(compass), "miang-place-1927");
                    await SendAsync(stream, s, 1, 1782, MiangDungeonAck(0, action, slot), "miang-place-ok1782");
                    return;
                }
                if (action == 1) // Remove
                {
                    s.MiangPlacedSlot = -1;
                    s.MiangPreview=null;
                    s.MiangPlacedOwner=0;
                    s.MiangFundingPrice = 0;
                    await SendAsync(stream, s, 0, 1927, MiangEnterableCompass1927(null), "miang-remove-1927");
                    await SendAsync(stream, s, 1, 1782, MiangDungeonAck(0, action, slot), "miang-remove-ok1782");
                    return;
                }
                if (action == 2) // Enter
                {
                    await EnterMiangDungeonAsync(stream, s, slot);
                    return;
                }
                await SendAsync(stream, s, 1, 1782, Packets.Fail(19), "miang1782-badaction");
                return;
            }
            case 1783: // MIANG_DEVIL_PALACE_ODD_COMPOUND (21 bytes: mode:u8, slotA:i32, idA:i32, slotB:i32, idB:i32, matSlot:i32)
            {
                if (s.Phase != "Town") { await SendAsync(stream, s, 1, 1783, MiangItemResultAck(4, -1), "miang-compound-bad"); return; }
                byte mode = body[0];
                int slotA = BitConverter.ToInt32(body, 1), idA = BitConverter.ToInt32(body, 5);
                int slotB = BitConverter.ToInt32(body, 9), idB = BitConverter.ToInt32(body, 13);
                int matSlot = BitConverter.ToInt32(body, 17);
                var res = _store.CommitMiangOddCompound(s.Selected!, mode, slotA, idA, slotB, idB, matSlot);
                if (res.Row == null) { await SendAsync(stream, s, 1, 1783, MiangItemResultAck(res.ErrorCode, -1), "miang-compound-fail"); return; }
                ApplyTicketRow(s, res.Row);
                await SendItemMain13Async(stream, s);
                await SendJadesAsync(stream, s);
                await SendAsync(stream, s, 1, 1783, MiangItemResultAck(0, res.ResultSlot), "miang-compound-ok1783");
                _log.Write($"DIAG miang-odd-compound char={s.Selected!.Id} mode={mode} outSlot={res.ResultSlot} outItem={res.ResultItemId}");
                return;
            }
            case 1784: // MIANG_DEVIL_PALACE_ODD_SEAL (12 bytes: slot:i32, id:i32, matSlot:i32)
            {
                if (s.Phase != "Town") { await SendAsync(stream, s, 1, 1784, MiangItemResultAck(4, -1), "miang-seal-bad"); return; }
                int slot = BitConverter.ToInt32(body, 0), id = BitConverter.ToInt32(body, 4), matSlot = BitConverter.ToInt32(body, 8);
                var res = _store.CommitMiangOddSeal(s.Selected!, slot, id, matSlot);
                if (res.Row == null) { await SendAsync(stream, s, 1, 1784, MiangItemResultAck(res.ErrorCode, -1), "miang-seal-fail"); return; }
                ApplyTicketRow(s, res.Row);
                await SendItemMain13Async(stream, s);
                await SendJadesAsync(stream, s);
                await SendAsync(stream, s, 1, 1784, MiangItemResultAck(0, res.ResultSlot), "miang-seal-ok1784");
                _log.Write($"DIAG miang-odd-seal char={s.Selected!.Id} slot={res.ResultSlot} item={res.ResultItemId}");
                return;
            }
            case 1822: // MIANG_DEVIL_PALACE_COMPASS_COMPOUND (32 bytes: 4 * (slot:i32, id:i32))
            {
                if (s.Phase != "Town") { await SendAsync(stream, s, 1, 1822, MiangItemResultAck(4, -1), "miang-ccomp-bad"); return; }
                var sources = new List<(int Slot, int ItemId)>(4);
                for (int i = 0; i < 4; i++)
                {
                    int sl = BitConverter.ToInt32(body, i * 8);
                    int id = BitConverter.ToInt32(body, i * 8 + 4);
                    if (s.MiangPlacedSlot == sl) { await SendAsync(stream, s, 1, 1822, MiangItemResultAck(4, -1), "miang-ccomp-locked"); return; }
                    sources.Add((sl, id));
                }
                var res = _store.CommitMiangCompassCompound(s.Selected!, sources);
                if (res.Row == null) { await SendAsync(stream, s, 1, 1822, MiangItemResultAck(res.ErrorCode, -1), "miang-ccomp-fail"); return; }
                ApplyTicketRow(s, res.Row);
                await SendCompassesAsync(stream, s);
                await SendAsync(stream, s, 1, 1822, MiangItemResultAck(0, res.ResultSlot), "miang-ccomp-ok1822");
                _log.Write($"DIAG miang-compass-compound char={s.Selected!.Id} outSlot={res.ResultSlot} outItem={res.ResultItemId}");
                return;
            }
            case 1823: // MIANG_DEVIL_PALACE_COMPASS_FUSION (12 bytes: compassSlot:i32, compassId:i32, oddSlot:i32)
            {
                if (s.Phase != "Town") { await SendAsync(stream, s, 1, 1823, MiangItemResultAck(4, -1), "miang-cfuse-bad"); return; }
                int cSlot = BitConverter.ToInt32(body, 0), cId = BitConverter.ToInt32(body, 4), oSlot = BitConverter.ToInt32(body, 8);
                if (s.MiangPlacedSlot == cSlot) { await SendAsync(stream, s, 1, 1823, MiangItemResultAck(4, -1), "miang-cfuse-locked"); return; }
                var res = _store.CommitMiangCompassFusion(s.Selected!, cSlot, cId, oSlot);
                if (res.Row == null) { await SendAsync(stream, s, 1, 1823, MiangItemResultAck(res.ErrorCode, -1), "miang-cfuse-fail"); return; }
                ApplyTicketRow(s, res.Row);
                await SendJadesAsync(stream, s);
                await SendCompassesAsync(stream, s);
                await SendAsync(stream, s, 1, 1823, MiangItemResultAck(0, res.ResultSlot), "miang-cfuse-ok1823");
                _log.Write($"DIAG miang-compass-fusion char={s.Selected!.Id} compassSlot={cSlot} oddSlot={oSlot}");
                return;
            }
            case 1891: // MIANG_DEVIL_PALACE_COMPASS_FUNDING (4 bytes: price:i32)
            {
                if (s.Phase != "Town" || s.MiangPlacedSlot < 0)
                {
                    await SendAsync(stream, s, 1, 1891, Packets.Fail(19), "miang-fund-bad");
                    return;
                }
                int price = BitConverter.ToInt32(body, 0);
                if (price < 0) { await SendAsync(stream, s, 1, 1891, Packets.Fail(19), "miang-fund-neg"); return; }
                s.MiangFundingPrice = price;
                await SendAsync(stream, s, 0, 2051, MiangFundingPrice2051(0, (uint)price), "miang-fund-2051");
                await SendAsync(stream, s, 1, 1891, new byte[] { 1 }, "miang-fund-ok1891");
                return;
            }
        }
    }

    private async Task EnterMiangDungeonAsync(Stream stream, GameSession s, int slot)
    {
        if (s.Phase!="Town" || s.Selected==null || s.Selected.Id!=s.MiangPlacedOwner ||
            s.MiangPreview is not {} preview || s.MiangPlacedSlot!=slot || preview.Slot!=slot ||
            slot<0 || slot>99 || s.MiangRun!=null)
        {
            await SendAsync(stream, s, 1, 1782, MiangDungeonAck(4, 2, slot), "miang-enter-not-placed");
            return;
        }
        var compass = JadeInventory.ReadCompasses(s.Selected!).FirstOrDefault(c => c.Slot == slot);
        if (compass==null || !CharStore.ValidCompass(compass) || compass.ItemId!=preview.ItemId ||
            !compass.Raw.AsSpan().SequenceEqual(preview.Raw))
        {
            await SendAsync(stream, s, 1, 1782, MiangDungeonAck(4, 2, slot), "miang-enter-missing");
            return;
        }
        var def = MiangCatalog.Current.FindCompass(compass.ItemId);
        if (def == null)
        {
            await SendAsync(stream, s, 1, 1782, MiangDungeonAck(4, 2, slot), "miang-enter-def-missing");
            return;
        }

        // Gather solo or party sessions
        GameSession[] members;
        if (s.PartyId != 0)
        {
            members = SpecialMembers(s);
            if(members.Length==0)
            {
                await SendAsync(stream,s,1,1782,MiangDungeonAck(4,2,slot),"miang-member-missing");
                return;
            }
            if (!def.Party && members.Length > 1)
            {
                await SendAsync(stream, s, 1, 1782, MiangDungeonAck(4, 2, slot), "miang-enter-solo-only");
                return;
            }
            if (members[0] != s)
            {
                await SendAsync(stream, s, 1, 1782, MiangDungeonAck(4, 2, slot), "miang-enter-leader-only");
                return;
            }
        }
        else
        {
            members = new[] { s };
        }

        if(members.Any(m=>!CurrentPlayer(m) || m.Phase!="Town" || m.MiangRun!=null ||
            m.SpecialRunKind!=0 || m.SpecialRunPartyId!=0))
        {
            await SendAsync(stream,s,1,1782,MiangDungeonAck(4,2,slot),"miang-member-state");
            return;
        }
        // Resolve the instance before consuming anything. Normalize the day
        // within the single party commit, keeping all old snapshots usable on failure.
        var now=DateTimeOffset.UtcNow;
        int seed = Random.Shared.Next(1, int.MaxValue);
        var token=Guid.NewGuid();
        var instances=members.Select(_=>new MiangRunState(def,compass.Raw,s.Selected!.Id,s.Account!,seed,token)).ToArray();
        var run=instances[0];
        uint firstMap = (uint)run.Template.Rooms[0].MapId;
        byte[] info1926 = run.BuildDungeonInfo1926();
        var beforeEntry = members.Select(p => p.Selected!).ToArray();
        var (committedRows,error)=_store.EnterMiangParty(beforeEntry,preview,run.Admission,now);
        if(committedRows==null)
        {
            await SendAsync(stream,s,1,1782,MiangDungeonAck(error,2,slot),"miang-enter-commit-fail");
            if (members.Length==1 && CurrentPlayer(s) && s.Selected?.Id==beforeEntry[0].Id)
            {
                string cause=error switch
                {
                    7 => $"本阶需要 {def.MinLevel} 级。",
                    8 => $"入场至少需要 {def.MinFatigue} 点疲劳值，当前 {CharStore.GetFatigueAt(beforeEntry[0],now)} 点。",
                    22 when MiangCatalog.Current.FloorsById.TryGetValue(def.Floor,out var floor) =>
                        $"需要玉荣力 {floor.RequiredPower}，当前穿戴提供 {JadeInventory.WornVirtualPower(beforeEntry[0])}。",
                    _ => "未能保存入场，请重新放入司南。"
                };
                await ActivityFeedbackAsync(stream,s,$"未央幻境 · {cause}未扣司南。");
            }
            return;
        }

        for (int i = 0; i < members.Length; i++)
        {
            var m = members[i];
            ApplyTicketRow(m, committedRows[i]);
            // C1782 enters the whole party without C16. Use the two snapshots of
            // this member at the same service time, including the final 1 FP.
            m.EntryPetSerial = PetProgress.Equipped(committedRows[i])?.Serial ?? 0;
            m.PetFatiguePaid = m.EntryPetSerial == 0 ? 0 : Math.Max(0,
                CharStore.GetFatigueAt(beforeEntry[i], now) - CharStore.GetFatigueAt(committedRows[i], now));
            m.MiangPlacedSlot = -1;
            m.MiangPreview=null;
            m.MiangPlacedOwner=0;
            m.MiangFundingPrice = 0;
            m.MiangRun=instances[i];
            m.ActiveDungeonRoute=null;
            m.PreDungeonTown = m.Town;
            m.PreDungeonArea = m.Area;
            m.PreDungeonX = m.X;
            m.PreDungeonY = m.Y;
            m.PreDungeonDir = m.Dir;
            m.DungeonId = (uint)def.DungeonId;
            m.DungeonDifficulty = def.Difficulty;
            m.MapId = firstMap;
            m.Room = 0;
            m.Kills = 0;
            m.Op43Count = 0;
            m.PickedDrops.Clear();
            m.RoomKills.Clear();
            m.KilledByMap.Clear();
            instances[i].Begin(m);
            m.GroundDrops.Clear();
            m.PlayerDead = false;
            m.SettlementStarted = false;
            m.SettlementPublished = false;
            m.CardScrollReady = m.CardLayoutReady = m.FreeCardClaimed = m.PaidCardRevealed = false;
            m.FreeCardIndex = m.PaidCardIndex = -1;
            m.CardRound = null;
            ClearPreviousCards(m);
            m.AutoCardDue = default;
            m.DungeonEnteredAt = now;
            m.Op31Sent = false;
            m.Phase = "DungeonSelect";
        }

        // Install all saved snapshots before sending the first network update.
        for(int i=0;i<members.Length;i++)
        {
            var m=members[i];
            var ms=m.Stream!;
            await EventFatigueAsync(ms,m,beforeEntry[i],now);
            await SendAsync(ms, m, 0, 27, new byte[47], "miang-enter-selector27");
            await SendCompassesAsync(ms, m);
            await SendAsync(ms, m, 0, 1927, MiangEnterableCompass1927(null), "miang-enter-clear1927");
            await SendAsync(ms, m, 0, 9, members.Length > 1 ? NativePartyInfo(m, refresh: true) : S100LogBytes.DungeonOp9.ToArray(), "miang-dgn-op9");
            await SendAsync(ms, m, 0, 5, S100LogBytes.DungeonOp5.ToArray(), "miang-dgn-op5");
            await SendAsync(ms, m, 0, 105, new byte[1], "miang-dgn-105");
            await SendAsync(ms, m, 0, 2, DungeonUserInfo637For(m), "miang-dgn-userinfo637");
            await SendAsync(ms, m, 0, 13, Packets.ItemHead13(), "miang-dgn-item13-head");
            await SendAsync(ms, m, 0, 1437, S100LogBytes.Town1437.ToArray(), "miang-dgn-1437");
            await SendJadesAsync(ms, m);
            await SendAsync(ms, m, 0, 2, DungeonUserInfo549For(m), "miang-dgn-userinfo549");
            uint gold = (uint)Math.Max(0, CharStore.GetGold(m.Selected!));
            var inv = CharStore.GetInventory(m.Selected!);
            ushort extra = CharStore.GetExpansionExtraSlots(m.Selected!);
            await SendAsync(ms, m, 0, 13, Packets.ItemMain13(gold, inv, extra, CharStore.GetUnsealed(m.Selected!), CharStore.GetDurability(m.Selected!)), "miang-dgn-item13-main");
            await SendPetsAsync(ms, m);
            await SendAsync(ms, m, 0, 13, Packets.ItemContainer13(31u), "miang-dgn-c31");
            await SendAsync(ms, m, 0, 13, MedalInventory(m.Selected!), "miang-dgn-c38");
            await SendAsync(ms, m, 0, 13, TalismanInventory(m.Selected!), "miang-dgn-c46");
            // Refresh only worn talismans after list 46, as on normal dungeon entry.
            foreach (var stone in CharStore.GetWornTalismans(m.Selected!))
                await SendAsync(ms, m, 0, 14, TalismanWorn14(stone), "miang-talisman-worn14");
            await SendCompassesAsync(ms, m);

            byte[] info28 = Packets.DungeonInfo(m.DungeonId, m.DungeonDifficulty);
            info28[7] = run.Maze;
            info28[8] = (byte)run.Template.BossX;
            info28[9] = (byte)run.Template.BossY;
            await SendAsync(ms, m, 0, 28, info28, "miang-dgn-info28");
            await SendAsync(ms, m, 0, 1926, info1926, "miang-dgn-info1926");
            await SendAsync(ms, m, 0, 29, StartMapFor(m, firstMap, null), "miang-dgn-startmap29");
            m.Phase = "Dungeon";
            if (i == 0)
                await SendAsync(ms, m, 1, 1782, MiangDungeonAck(0, 2, slot), "miang-enter-ok1782");
        }
        _log.Write($"DIAG miang-enter-ok char={s.Selected!.Id} dungeon={def.DungeonId} floor={def.Floor} party={def.Party} members={members.Length} special={def.Special} damaged={def.Damaged}");
    }

    private async Task<bool> HandleMiangRoomMoveAsync(Stream stream, GameSession s, byte[] body)
    {
        if(s.MiangRun==null)return false;
        if(body.Length<2 || !CurrentPlayer(s) || !s.MiangRun.Move(s,body[0],body[1]))
        {
            await SendAsync(stream,s,1,45,Packets.Fail(20),"miang-move-rejected45");
            return true;
        }
        uint mapId=s.MapId;
        var killed=s.KilledByMap[mapId];
        await SendAsync(stream, s, 1, 45, new byte[] { 1 }, "miang-move-ack45");
        await SendAsync(stream, s, 0, 29, StartMapFor(s, mapId, killed), "miang-move-map29");
        return true;
    }

    private async Task<bool> HandleMiangMonsterDropsAsync(Stream stream, GameSession s, ushort actor,bool modEnemy)
    {
        var run = s.MiangRun;
        if (run == null || s.Selected == null) return false;
        if(run.FragmentAward is { } award && run.EndsWith(s,actor))
        {
            await SendAsync(stream,s,0,13,Packets.AradInventory(_store.AdventureMaterials(s.Selected.AccountId)),"miang-fragments13");
            await ActivityFeedbackAsync(stream,s,$"未央幻境 · 获得{award.Grade}品司南碎片 {award.Count} 个，已放入账号共用材料栏。");
        }
        var rolled=run.RollMiangLoot(s.Room,actor,Random.Shared);
        if (rolled.Count == 0) return false;

        var newDrops = new List<DungeonGroundDrop>(rolled.Count);
        foreach (int itemId in rolled)
        {
            byte[]? raw = null;
            if (JadeInventory.IsJade(itemId)) raw = JadeInventory.Create(itemId, run.Compass.Floor);
            else if (JadeInventory.IsCompass(itemId)) raw = JadeInventory.CreateCompass(itemId);
            uint key = run.NextDropKey++;
            ushort scene = run.NextDropScene++;
            var drop = new DungeonGroundDrop(key, scene, itemId, 1, s.MapId, false, -1, raw);
            run.DropRoom[key]=s.Room;
            s.GroundDrops[key] = drop;
            newDrops.Add(drop);
        }
        await SendAsync(stream, s, 0, 38, EnemyGround(s,modEnemy,actor, (ushort)s.Selected.Id, newDrops), "miang-ground38");
        return true;
    }

    private void OnMiangDungeonCleared(GameSession s)
    {
        if (s.MiangRun != null) s.MiangRun.Cleared = true;
    }
}
