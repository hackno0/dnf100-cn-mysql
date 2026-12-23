#nullable enable annotations
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading.Tasks;

namespace FreshRoot;

public sealed partial class CharStore
{
    public sealed record ChangeAbilityState(uint Item, uint Packed)
    {
        public byte[] Bytes() => BitConverter.GetBytes(Packed);
    }

    public static Dictionary<int, ChangeAbilityState> GetChangeAbility(CharRow? row)
    {
        var result = new Dictionary<int, ChangeAbilityState>();
        if (row == null || string.IsNullOrWhiteSpace(row.StateJson)) return result;
        try
        {
            using var doc = JsonDocument.Parse(row.StateJson);
            if (!doc.RootElement.TryGetProperty("change_ability", out var obj) || obj.ValueKind != JsonValueKind.Object)
                return result;
            foreach (var prop in obj.EnumerateObject())
            {
                if (!int.TryParse(prop.Name, out int key)) continue;
                if (prop.Value.ValueKind == JsonValueKind.Array && prop.Value.GetArrayLength() >= 2)
                {
                    uint item = prop.Value[0].GetUInt32();
                    uint packed = prop.Value[1].GetUInt32();
                    if (item > 0 && packed != 0) result[key] = new ChangeAbilityState(item, packed);
                }
            }
        }
        catch { }
        return result;
    }

    public static string WithChangeAbility(string stateJson, int canonicalSlot, uint itemId, uint packed)
    {
        var root = JsonNode.Parse(stateJson)!.AsObject();
        if (root["change_ability"] is not JsonObject obj)
        {
            obj = new JsonObject();
            root["change_ability"] = obj;
        }
        if (packed == 0) obj.Remove(canonicalSlot.ToString());
        else obj[canonicalSlot.ToString()] = new JsonArray(itemId, packed);
        return root.ToJsonString();
    }

    public static string WithoutChangeAbility(string stateJson, int canonicalSlot)
    {
        var root = JsonNode.Parse(stateJson)!.AsObject();
        if (root["change_ability"] is JsonObject obj)
            obj.Remove(canonicalSlot.ToString());
        return root.ToJsonString();
    }

    internal sealed record PurgatoryTarget(byte List,ushort Slot,int Key,uint Item,
        PurgatoryOptions.Rule Rule,uint Current);

    // The preview window requires a full set of level 100 equipment,
    // excluding the title. The max-value voucher has its own rules.
    internal static bool HasPurgatorySet(CharRow row)
    {
        var worn=GetEquipment(row);
        for (int part=11;part<=23;part++)
        {
            if (part==17) continue;
            var pieces=worn.Where(x=>x.EquipSlot==part).ToArray();
            if (pieces.Length!=1 || EquipmentMetadata.Level(pieces[0].ItemId)!=100 ||
                EquipmentMetadata.Rarity(pieces[0].ItemId) is not (4 or 6 or 7))
                return false;
        }
        return true;
    }

    internal static PurgatoryTarget? PurgatoryItem(CharRow row,byte list,ushort slot)
    {
        var root=JsonNode.Parse(row.StateJson)!.AsObject();
        int key=slot;
        uint item;
        if (list==3)
        {
            int part=InternalSlotForActorSlot(slot);
            if (part is <11 or 17 or >23 || ActorSlotForEquipSlot(part)!=slot) return null;
            key=65536+part;
            var worn=GetEquipment(row).Where(x=>x.EquipSlot==part).ToArray();
            if (worn.Length!=1 || LockedForCraft(root,key)) return null;
            item=worn[0].ItemId;
            if (WornSlotForEquipment(item)!=part) return null;
        }
        else if (list==0)
        {
            var inv=GetInventory(row);
            var bag=inv.FirstOrDefault(x=>x.Slot==slot);
            if (bag.ItemId is <=0 or >uint.MaxValue || bag.Count!=1 ||
                !CraftBagRow(row,root,inv,slot,bag.ItemId)) return null;
            item=(uint)bag.ItemId;
        }
        else return null;

        if (PurgatoryOptions.Find(item) is not {} rule ||
            PcRoomRental.IsRental(item) || GetCraftState(row).TryGetValue(key,out var craft) &&
                (craft.Item!=item || craft.GrowthUntil!=0)) return null;
        var old=GetChangeAbility(row).GetValueOrDefault(key);
        if (old!=null && (old.Item!=item || !rule.Valid(old.Packed))) return null;
        return new(list,slot,key,item,rule,old?.Packed??0);
    }

    // Both the fee and the new attribute are planned on the same original
    // row. For a normal roll only the fee is saved until C1855 accepts it.
    internal CharRow? SavePurgatory(CharRow expected,PurgatoryTarget target,
        uint option,int gold,long material=0,int count=0,int exactSlot=-1,
        PurgatoryTarget? source=null)
    {
        int balance=GetGold(expected);
        if (gold<0 || balance<gold || option!=0 && !target.Rule.Valid(option) ||
            PurgatoryItem(expected,target.List,target.Slot)!=target) return null;
        if (source!=null && (source.Key==target.Key || source.Rule!=target.Rule ||
            source.Current==0 || source.Current!=option ||
            PurgatoryItem(expected,source.List,source.Slot)!=source)) return null;
        string state=expected.StateJson;
        if (count>0)
        {
            if (material<=0) return null;
            var root=JsonNode.Parse(state)!.AsObject();
            var inv=GetInventory(expected);
            int need=count;
            foreach (var stack in inv.Where(x=>x.ItemId==material &&
                         (exactSlot<0 || x.Slot==exactSlot)).OrderBy(x=>x.Slot).ToArray())
            {
                if (!CraftBagRow(expected,root,inv,stack.Slot,material)) continue;
                int take=(int)Math.Min(need,stack.Count);
                if (take<=0 || !ConsumeCraft(inv,stack.Slot,material,take) ||
                    take==stack.Count && !ClearBagPosition(root,expected,stack.Slot,false)) return null;
                need-=take;
                if (need==0) break;
            }
            if (need!=0) return null;
            state=WriteReceivedItems(expected,root.ToJsonString(),inv);
            if (state==null) return null;
        }
        if (gold!=0) state=WithGold(state,balance-gold);
        if (source!=null) state=WithoutChangeAbility(state,source.Key);
        if (option!=0) state=WithChangeAbility(state,target.Key,target.Item,option);
        return CommitCharacterState(expected,state);
    }
}

public sealed partial class GameServer
{
    private bool PurgatoryTown(GameSession s) =>
        CurrentPlayer(s) && s.Phase=="Town" && s.Selected!=null && s.Account!=null &&
        s.SpecialRunKind==0 && s.SpecialRunPartyId==0 && !IsAnyRaidChannel(s);

    // The native select and transfer windows both read a 32-bit result.
    private Task SendPurgatoryError(Stream stream,GameSession s,ushort op) =>
        SendAsync(stream,s,1,op,op is 1923 or 1924 ? new byte[]{1,19,0,0,0} :
            Packets.Fail(19),"purgatory-denied");

    private async Task PublishPurgatoryAsync(Stream stream,GameSession s,CharRow before,
        params CharStore.PurgatoryTarget[] changed)
    {
        var row=s.Selected;
        await SendCraftChangesAsync(stream,s,before);
        if (CharStore.GetGold(row)!=CharStore.GetGold(before))
            await SendAsync(stream,s,0,14,Packets.GoldWallet14((uint)CharStore.GetGold(row)),
                "purgatory-gold14");
        var unsealed=CharStore.GetUnsealed(row);
        var durability=CharStore.GetDurability(row);
        foreach (var part in changed)
        {
            var data=part.List==3
                ? Packets.WornUpdate14(part.Slot,part.Key-65536,part.Item,unsealed,durability)
                : Packets.UpdateItem14(part.Slot,part.Item,1,unsealed,durability);
            await SendAsync(stream,s,0,14,data,"purgatory-slot14");
        }
        if (changed.Any(x=>x.List==3))
            await SendAsync(stream,s,0,2,TownUserInfo549For(s),"purgatory-worn2");
    }

    // C1854 from the ordinary altar reports 0 for a preview or 1 for
    // max value. Mode 2 belongs to the distinct remodel UI.
    private async Task HandleRandomChangeAbilityAsync(Stream stream,GameSession s,byte[] body)
    {
        if (body.Length==11 && BitConverter.ToUInt32(body,7)==2)
        {
            await HandleLightRollAsync(stream,s,body);
            return;
        }
        if (!PurgatoryTown(s) || body.Length!=11 || body[0]!=3 ||
            BitConverter.ToUInt32(body,7)>1 ||
            CharStore.PurgatoryItem(s.Selected,body[0],BitConverter.ToUInt16(body,1)) is not {} target ||
            target.Item!=BitConverter.ToUInt32(body,3) || !CharStore.HasPurgatorySet(s.Selected))
        {
            await SendPurgatoryError(stream,s,1854);
            return;
        }
        var before=s.Selected;
        bool master=body[7]==1;
        byte option=master ? target.Rule.Master(target.Current) : target.Rule.Roll();
        var saved=option==0 ? null : master
            ? _store.SavePurgatory(before,target,option,300000,10319635,13)
            : _store.SavePurgatory(before,target,0,20000,10319615,165);
        if (saved==null)
        {
            await SendPurgatoryError(stream,s,1854);
            return;
        }
        ApplyTicketRow(s,saved);
        s.PendingChangeAbility=master ? null : (saved,target,option);
        var ack=new List<byte>{1};
        Wire.PutU32(ack,option);
        Wire.PutU32(ack,master?1u:0u);
        await SendAsync(stream,s,1,1854,ack.ToArray(),"purgatory-roll1854");
        await PublishPurgatoryAsync(stream,s,before,master ? new[]{target} :
            Array.Empty<CharStore.PurgatoryTarget>());
    }

    // C1855 echoes the selected equipment slot and item, not the rolled
    // option. Keep the latter on this connection and reject a stale preview.
    private async Task HandleSetChangeAbilityAsync(Stream stream,GameSession s,byte[] body)
    {
        var held=s.PendingChangeAbility;
        s.PendingChangeAbility=null;
        if (!PurgatoryTown(s) || body.Length!=6 || held is not {} pending ||
            pending.Row!=s.Selected || pending.Target.Slot!=BitConverter.ToUInt16(body,0) ||
            pending.Target.Item!=BitConverter.ToUInt32(body,2))
        {
            await SendPurgatoryError(stream,s,1855);
            return;
        }
        var saved=_store.SavePurgatory(pending.Row,pending.Target,pending.Rolled,0);
        if(saved==null)
        {
            // C1854 already committed this roll's original fee. If the
            // actual character is still that exact paid snapshot, retain
            // its original result across a transient persistence failure.
            // Invalid forms, retired connections and changed rows above
            // still discard the preview instead of restoring stale gear.
            if(CurrentPlayer(s) && s.Selected==pending.Row &&
                _store.FindCharacter(pending.Row.Id)==pending.Row)
                s.PendingChangeAbility=pending;
            await SendPurgatoryError(stream,s,1855);
            return;
        }
        ApplyTicketRow(s,saved);
        await SendAsync(stream,s,1,1855,new byte[]{1},"purgatory-accept1855");
        await PublishPurgatoryAsync(stream,s,pending.Row,pending.Target);
    }

    private async Task HandleSelectChangeAbilityAsync(Stream stream,GameSession s,byte[] body)
    {
        if (!PurgatoryTown(s) || body.Length!=6 ||
            CharStore.PurgatoryItem(s.Selected,body[0],BitConverter.ToUInt16(body,1)) is not {} target ||
            target.Current==0)
        {
            await SendPurgatoryError(stream,s,1923);
            return;
        }
        var before=s.Selected;
        int slot=BitConverter.ToUInt16(body,3);
        long item=CharStore.GetInventory(before).FirstOrDefault(m=>m.Slot==slot).ItemId;
        var option=body[5];
        CharRow? saved=null;
        if (PurgatoryOptions.Blessing(item) && option==byte.MaxValue &&
            SupplySlotAvailable(s,slot) && target.Rule.Master(target.Current) is >0 and var max)
            saved=_store.SavePurgatory(before,target,max,0,item,1,slot);
        else if (item==10319635 && target.Rule.CanReplace(target.Current,option))
            saved=_store.SavePurgatory(before,target,option,100000,item,2,slot);
        if (saved==null)
        {
            await SendPurgatoryError(stream,s,1923);
            return;
        }
        s.PendingChangeAbility=null;
        ApplyTicketRow(s,saved);
        await SendAsync(stream,s,1,1923,new byte[]{1,0,0,0,0},"purgatory-select1923");
        await PublishPurgatoryAsync(stream,s,before,target);
    }

    private async Task HandleTransferChangeAbilityAsync(Stream stream,GameSession s,byte[] body)
    {
        var before=s.Selected;
        if (!PurgatoryTown(s) || body.Length!=6 ||
            CharStore.PurgatoryItem(before,body[0],BitConverter.ToUInt16(body,1)) is not {} src ||
            CharStore.PurgatoryItem(before,body[3],BitConverter.ToUInt16(body,4)) is not {} dst ||
            _store.SavePurgatory(before,dst,src.Current,100000,source:src) is not {} saved)
        {
            await SendPurgatoryError(stream,s,1924);
            return;
        }
        s.PendingChangeAbility=null;
        ApplyTicketRow(s,saved);
        await SendAsync(stream,s,1,1924,new byte[]{1,0,0,0,0},"purgatory-transfer1924");
        await PublishPurgatoryAsync(stream,s,before,src,dst);
    }
}
