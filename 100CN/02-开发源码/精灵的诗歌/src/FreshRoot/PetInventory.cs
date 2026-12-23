using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace FreshRoot;

public sealed record PetItem(int Slot, uint Item, uint Serial, string Name = "", byte Level = 1, uint Exp = 0, byte Satiety = 100, uint EnchantCard = 0, byte EnchantStage = 0)
{
    // Personal carry in hundredths of one point. Old saves start at zero.
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault)]
    public byte ExpHundredths { get; init; }
}

public static class PetInventory
{
    public static List<PetItem> Read(CharRow row)
    {
        using var doc = JsonDocument.Parse(row.StateJson);
        return doc.RootElement.TryGetProperty("pet_inventory", out var pets)
            ? JsonSerializer.Deserialize<List<PetItem>>(pets.GetRawText()) ?? new() : new();
    }
    public static bool IsCreatureSlot(int slot) => (slot >= 0 && slot <= 159) || slot == 1000 || slot == 1001;
    public static bool IsArtifactSlot(int slot) => slot >= 160 && slot <= 215;
    public static bool IsFoodSlot(int slot) => slot >= 216 && slot <= 271;
    public static string Write(string state, IReadOnlyList<PetItem> pets)
    {
        var creatures = pets.Where(p => IsCreatureSlot(p.Slot)).ToArray();
        if(pets.Count > 277 || pets.Any(p=>p.Serial==0 || p.Item==0 ||
            (p.Slot<0 || p.Slot>271) && p.Slot!=1000 && p.Slot!=1001 && !PetArtifacts.Worn(p.Slot))
            || pets.Select(p=>p.Slot).Distinct().Count()!=pets.Count || creatures.Select(p=>p.Serial).Distinct().Count()!=creatures.Length)
            throw new InvalidDataException("Invalid pet inventory");
        var json=JsonNode.Parse(state)!.AsObject();json["pet_inventory"]=JsonSerializer.SerializeToNode(pets);return json.ToJsonString();
    }
    public static byte[] Core(PetItem p, int? slot=null)
    {
        int s = slot ?? p.Slot;
        var b=new byte[153];BitConverter.GetBytes((ushort)s).CopyTo(b,0);
        BitConverter.GetBytes(p.Item).CopyTo(b,2);BitConverter.GetBytes(IsArtifactSlot(p.Slot) || PetArtifacts.Worn(p.Slot) ? 1u : p.Serial).CopyTo(b,6);
        if(IsCreatureSlot(p.Slot)) { BitConverter.GetBytes(-1).CopyTo(b,22); BitConverter.GetBytes(p.EnchantCard).CopyTo(b,14); b[18]=p.EnchantStage; }
        return b;
    }
    public static byte[] Actor(byte[] packet, CharRow row)
    {
        var pets=Read(row);var p=pets.SingleOrDefault(p=>p.Slot==1000);var skin=pets.SingleOrDefault(p=>p.Slot==1001);if(p==null&&skin==null)return packet;
        // DIAG fix-seal-actor: walk rows by content, not fixed lengths.
        // Avatar rows (actorSlot<=11: slots 0-10 + title 24->11) are 123B, no unseal segment.
        // Equipment rows (actorSlot>=12: weapon 11->12, armor 12-17->13-18) carry the
        // unseal segment: count byte at [offset+38]; row = 115 + (n>0 ? 3n+2 : 0).
        // Fixed-length walking put the 119B pet row inside the last equipment row
        // once any worn item was unsealed (test4: -17B with 5 unsealed items).
        int offset=134;
        for(int i=0;i<packet[133];i++)
        {
            int actorSlot=packet[offset];
            int rowLen;
            if(actorSlot<=11) rowLen=123;
            else if(actorSlot==26||actorSlot==33)rowLen=119;
            else {int extra=packet[offset+35]*4;int n=packet[offset+38+extra];rowLen=115+extra+(n>0?3*n+2:0);}
            offset+=rowLen;
        }
        var records=new List<byte>();if(p!=null)records.AddRange(ActorRow(p,26));if(skin!=null)records.AddRange(ActorRow(skin,33));
        var result=new byte[packet.Length+records.Count];packet.AsSpan(0,offset).CopyTo(result);records.ToArray().CopyTo(result,offset);packet.AsSpan(offset).CopyTo(result.AsSpan(offset+records.Count));result[133]+=(byte)(records.Count/119);return result;
    }
    public static byte[] ActorRow(PetItem pet,byte slot){
        // Native fields contain length-prefixed late blocks. Padding with 119 zero
        // bytes changes where the native reader finds the next equipment row.
        var row=Convert.FromHexString("1abba1e617020000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000040000000000000008000000000000000000000000050000000000000000010000000001000000000100000000000000000400000000000000050000000000000000");row[0]=slot;BitConverter.GetBytes(pet.EnchantCard).CopyTo(row,13);row[17]=pet.EnchantStage;BitConverter.GetBytes(pet.Item).CopyTo(row,1);BitConverter.GetBytes(pet.Serial).CopyTo(row,5);BitConverter.GetBytes(uint.MaxValue).CopyTo(row,30);return row;
    }

    public static byte[] Scene(byte[] packet,CharRow row)
    {
        var p=Read(row).SingleOrDefault(p=>p.Slot==1000);if(p==null)return packet;
        int rows=151+BitConverter.ToInt32(packet,147)+6;
        int tail=rows+14*25+(BitConverter.ToUInt32(packet,rows+9*25+12)>0?4:0);
        int at=tail+34;if(at+9>packet.Length||BitConverter.ToUInt32(packet,at+4)!=0)throw new InvalidDataException("Unexpected scene pet layout");
        var visual=Read(row).SingleOrDefault(p=>p.Slot==1001)??p;
        BitConverter.GetBytes(visual.Item).CopyTo(packet,at);
        packet[at+8]=1;
        if (string.IsNullOrEmpty(p.Name)) return packet;
        byte[] name=System.Text.Encoding.GetEncoding(54936).GetBytes(p.Name);
        if (name.Length>30) return packet;
        byte[] named=new byte[packet.Length+name.Length];
        packet.AsSpan(0,at+4).CopyTo(named);
        BitConverter.GetBytes(name.Length).CopyTo(named,at+4);
        name.CopyTo(named,at+8);
        packet.AsSpan(at+8).CopyTo(named.AsSpan(at+8+name.Length));
        return named;
    }
    public static byte[] Bag(IReadOnlyList<PetItem> pets)
    {
        using var ms=new MemoryStream();using var w=new BinaryWriter(ms);var rows=pets.Where(p=>p.Slot<1000&&p.Slot!=1001).ToArray();
        w.Write((byte)7);w.Write((ushort)rows.Length);foreach(var p in rows)w.Write(Core(p));return ms.ToArray();
    }
    public static byte[] Details(IReadOnlyList<PetItem> pets)
    {
        var creatures = pets.Where(p => IsCreatureSlot(p.Slot)).ToArray();
        using var ms=new MemoryStream();using var w=new BinaryWriter(ms);w.Write((byte)creatures.Length);
        foreach(var p in creatures){w.Write(p.Serial);w.Write(p.Satiety);w.Write((byte)0);w.Write(p.Exp);w.Write(p.Level);var name=System.Text.Encoding.GetEncoding(54936).GetBytes(p.Name);w.Write(name.Length);w.Write(name);w.Write((byte)0);}return ms.ToArray();
    }
    public static byte[] Worn(IReadOnlyList<PetItem> pets,bool skinUnlocked=false)
    {
        using var ms=new MemoryStream();
        using var w=new BinaryWriter(ms);
        var artifacts=pets.Where(p=>PetArtifacts.Worn(p.Slot)).OrderBy(p=>p.Slot).ToArray();
        w.Write((byte)3);
        w.Write((ushort)((skinUnlocked?2:1)+artifacts.Length));
        void WritePet(int key,ushort position)
        {
            var item=pets.SingleOrDefault(p=>p.Slot==key);
            if (item!=null) w.Write(Core(item,position));
            else
            {
                var empty=new byte[153];
                BitConverter.GetBytes(position).CopyTo(empty,0);
                BitConverter.GetBytes(uint.MaxValue).CopyTo(empty,2);
                w.Write(empty);
            }
        }
        WritePet(1000,26);
        foreach (var item in artifacts) w.Write(Core(item,item.Slot-1000));
        if (skinUnlocked) WritePet(1001,33);
        return ms.ToArray();
    }
}

public sealed partial class GameServer
{
    private async System.Threading.Tasks.Task SendPetsAsync(Stream stream, GameSession s)
    {
        if(s.Selected==null)return;var pets=PetInventory.Read(s.Selected);
        await SendAsync(stream,s,0,105,PetInventory.Details(pets),"pet-details");
        await SendAsync(stream,s,0,13,PetInventory.Bag(pets),"pet-bag");
        await SendAsync(stream,s,0,13,Packets.WornSnapshot13(s.Selected),"equipment-pet-worn13");
        // Reconcile the native item cache through its equipment update path too.
        // Actor appearance alone does not establish the equipped inventory item.
        var weapon=CharStore.GetEquipment(s.Selected).FirstOrDefault(e=>e.EquipSlot==11);
        await SendAsync(stream,s,0,14,Packets.WornUpdate14(12,11,weapon.ItemId,
            CharStore.GetUnsealed(s.Selected),CharStore.GetDurability(s.Selected)),"weapon-worn14-reconcile");
    }
    private async System.Threading.Tasks.Task SendPetQuestsAsync(Stream stream, GameSession s)
    {
        await SendAsync(stream,s,0,561,Packets.ActiveQuestList(
            QuestCatalog.EffectiveAccepted(s.Selected,s.AcceptedQuests),s.Selected),"pet-current561");
        await SendAsync(stream,s,0,21,Packets.QuestList(s.Selected.Level,
            QuestCatalog.Available(s.Selected,Activities)),"pet-available21");
    }

    private async System.Threading.Tasks.Task SendPetGrowthAsync(Stream stream, GameSession s, PetItem before)
    {
        var pet = PetProgress.Equipped(s.Selected);
        if (before == null || before == pet || pet == null || before.Serial != pet.Serial) return;
        var exp = new List<byte> { pet.Level, 0 };
        Wire.PutU32(exp,pet.Exp);
        await SendAsync(stream,s,0,102,exp.ToArray(),"pet-growth102");
        if (pet.Item != before.Item)
        {
            await SendPetsAsync(stream,s);
            await SendAsync(stream,s,0,2,DungeonUserInfo637For(s),"pet-auto-scene2");
            await SendAsync(stream,s,0,2,DungeonUserInfo549For(s),"pet-auto-actor2");
        }
        if (pet.Level != before.Level || pet.Item != before.Item)
            await SendAsync(stream,s,0,21,Packets.QuestList(s.Selected.Level,
                QuestCatalog.Available(s.Selected,Activities)),"pet-growth21");
    }

}

public sealed partial class CharStore
{
    internal sealed record PetMove(CharRow Row, uint Item, ushort Destination);
    internal PetMove MovePet(CharRow row, byte src, ushort from, uint srcCode,
        byte dst, ushort to, uint dstCode, uint count)
    {
        if (src==3 && PetArtifacts.Wire(from) || dst==3 &&
            (PetArtifacts.Wire(to) || to==ushort.MaxValue && src==7 && PetInventory.IsArtifactSlot(from)))
            return MovePetArtifact(row,src,from,srcCode,dst,to,dstCode,count);
        if (src is not (3 or 7) || dst is not (3 or 7) || src == 3 && dst == 3 ||
            src == 7 && from > 271 || dst == 7 && to > 271 && to != ushort.MaxValue ||
            src == 3 && from is not (26 or 33) || dst == 3 && to is not (26 or 33 or ushort.MaxValue))
            return null;
        if ((src == 3 && from == 33 || dst == 3 && to == 33) && (GetEquipSlotStat(row) & 32) == 0)
            return null;
        var pets = PetInventory.Read(row);
        if (pets.Select(p => p.Slot).Distinct().Count() != pets.Count) return null;
        int origin = src == 3 ? (from == 33 ? 1001 : 1000) : from;
        int target = dst == 3 ? (to == 33 ? 1001 : 1000) : to;
        bool food = PetInventory.IsFoodSlot(origin);
        bool artifact = PetInventory.IsArtifactSlot(origin);
        if (target == ushort.MaxValue)
        {
            var used = pets.Select(p => p.Slot).ToHashSet();
            target = food ? FirstFreeSlot(used,216,271) : artifact ? FirstFreeSlot(used,160,215)
                : FirstFreeSlot(used,0,159);
        }
        if (target < 0 || origin == target || food != PetInventory.IsFoodSlot(target) ||
            artifact != PetInventory.IsArtifactSlot(target) || !food && count > 1) return null;
        var pet = pets.FirstOrDefault(p => p.Slot == origin);
        var other = pets.FirstOrDefault(p => p.Slot == target);
        static bool Matches(uint code, PetItem item) =>
            item == null ? code is 0 or uint.MaxValue : code == item.Item;
        if (pet == null && other == null || !Matches(srcCode, pet) ||
            to != ushort.MaxValue && !Matches(dstCode, other)) return null;
        // Either drag direction can place a bag item in a worn slot. Allow a
        // previously misplaced egg to come back out, never to be worn again.
        if (dst == 3 && pet != null && PetProgress.Definition(pet.Item) is { Egg:true } ||
            src == 3 && other != null && PetProgress.Definition(other.Item) is { Egg:true }) return null;
        if (food && count > 0 && pet != null && (other == null || pet.Item == other.Item))
        {
            // In the food tab the wire serial is the stack count. Pet and
            // artifact instances, including two of the same kind, never merge.
            uint previous = other?.Serial ?? 0;
            if (count > pet.Serial || (long)previous + count > int.MaxValue) return null;
            pets.Remove(pet);
            if (other != null) pets.Remove(other);
            if (pet.Serial != count) pets.Add(pet with { Serial = pet.Serial - count });
            pets.Add((other ?? pet) with { Slot = target, Serial = previous + count });
        }
        else
        {
            if (food && count != 0 && count != (pet ?? other).Serial) return null;
            if (pet != null) pets.Remove(pet);
            if (other != null)
            {
                pets.Remove(other);
                pets.Add(other with { Slot = origin });
            }
            if (pet != null) pets.Add(pet with { Slot = target });
        }
        var updated = CommitPets(row, pets,origin,target);
        return updated == null ? null : new PetMove(updated,(pet ?? other).Item,
            (ushort)(dst == 3 ? (target == 1001 ? 33 : 26) : target));
    }

    internal CharRow HatchPet(CharRow expected, ushort slot, uint item)
    {
        var pets = PetInventory.Read(expected);
        int i = pets.FindIndex(p => p.Slot == slot && p.Item == item);
        if (i < 0 || PetProgress.Hatch(pets[i]) is not { } creature) return null;
        pets[i] = creature;
        return CommitPets(expected,pets);
    }

    public CharRow CommitPets(CharRow expected, IReadOnlyList<PetItem> pets,int origin=-1,int target=-1)
    {
        // Hatch and move operations never rewrite the main or avatar bag.
        string state;
        try { state = PetInventory.Write(expected.StateJson, pets); }
        catch (InvalidDataException) { return null; }
        if (origin>=0 && target>=0 && PetInventory.IsCreatureSlot(origin) && PetInventory.IsCreatureSlot(target))
        {
            static int WireSlot(int p)=>p==1000 ? 26 : p==1001 ? 33 : p;
            state=SkillSwitchCN.Move(state,origin>=1000 ? (byte)3 : (byte)7,WireSlot(origin),
                target>=1000 ? (byte)3 : (byte)7,WireSlot(target));
        }
        return CommitCharacterState(expected, state);
    }
}
