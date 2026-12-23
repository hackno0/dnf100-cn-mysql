#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;

namespace FreshRoot;

internal static partial class EpicChoiceCN
{
    internal const long Siroco=490026070, Ozma=490026071;
    internal sealed record Product(string Name,int RandomGroup);

    // CraftState.Myth already stores the five native custom-ability bytes.
    // Type 8 uses the first byte only. Its group comes from the equipment
    // definition (or its imported original), and is not sent as the value.
    internal static string? OzmaOption(long item,bool perfect)
    {
        if (item is <=0 or >uint.MaxValue || !OzmaRewards.TryGetValue((uint)item,out var result) ||
            result.RandomGroup is <1 or >25) return null;
        // Every referenced list has IDs 1,2,3. Only the perfect tool has
        // [max random option enchant]. No roll weights found for normal drops.
        int tier=perfect ? 3 : System.Security.Cryptography.RandomNumberGenerator.GetInt32(1,4);
        return tier.ToString("X2")+"00000000";
    }

    internal static bool ReplaceableOption(long item,string? data) =>
        string.IsNullOrEmpty(data) || item is >0 and <=uint.MaxValue && OzmaMaterials.Contains((uint)item) &&
            data is "0000000000" or "0100000000" or "0200000000" or "0300000000";

    internal static Product? Resolve(long ticket,long input,uint output)
    {
        if (input is <=0 or >uint.MaxValue || output==input) return null;
        if (ticket==Siroco && SirocoMaterials.Contains((uint)input) &&
            SirocoRewards.TryGetValue(output,out var siroco)) return siroco;
        if (ticket==Ozma && OzmaMaterials.Contains((uint)input) &&
            OzmaRewards.TryGetValue(output,out var ozma)) return ozma;
        return null;
    }
}

public sealed partial class CharStore
{
    internal CharRow? TransformDanjinEpic(CharRow before,ushort slot,ushort payment,long ticket,
        uint output,out string reason)
    {
        reason="请选背包中的一件对应团本装备，并选择另一件指定产物。";
        var inventory=GetInventory(before);
        var gear=inventory.FirstOrDefault(p=>p.Slot==slot);
        if (PostgresUp || slot==payment || gear.Count!=1 || before.Level<1 ||
            !AllowedBagPosition(before,gear.ItemId,slot) || !AllowedBagPosition(before,output,slot) ||
            !AllowedBagPosition(before,ticket,payment) ||
            EpicChoiceCN.Resolve(ticket,gear.ItemId,output)==null) return null;
        reason="装备带有不能随变换转移的属性，或不是普通永久装备。";
        var old=GetCraftState(before).GetValueOrDefault(slot) ?? new CraftState(gear.ItemId);
        // The source list includes alternate armor textures. Do not accept
        // a metamon, lease, or erase a socket or player-added enhancement.
        if (old.Item!=gear.ItemId || old.PurifiedSoul || old.PrivilegeLease!=0 || old.Fusion!=null ||
            old.GrowthUntil!=0 || old.Inherited || old.Type!=0 || old.Value!=0 || old.Upgrade!=0 ||
            old.Forge!=0 || old.EnchantCard!=0 || old.EnchantStage!=0 ||
            old.Emblems is { Length:>0 } || !string.IsNullOrEmpty(old.Gems) ||
            !EpicChoiceCN.ReplaceableOption(gear.ItemId,old.Myth) || old.Reinforce11!=0 || old.Reinforce12!=0 ||
            GetUnsealed(before).ContainsKey(slot) || GetChangeAbility(before).ContainsKey(slot))return null;
        var support=SkillSwitchCN.Read(before);
        reason="请先取消该装备的 BUFF 强化登记。";
        if (support==null || support.Parts.Any(p=>p.List==0 && p.Slot==slot)) return null;
        reason="装备或变换器已锁定，或格子已变化。";
        var root=PrepareBagRemoval(before,[(0u,slot,gear.ItemId,1L),(0u,payment,ticket,1L)],out var bag);
        if (root==null) return null;
        bag.Add((slot,output,1L));
        reason="新装备未能完整保存。";
        string? state=WriteReceivedItems(before,root.ToJsonString(),bag);
        if (state==null) return null;
        // The dark converter restriction and the metamon flag are distinct.
        // An Ozma raid drop can carry NoEpicExchange without being a metamon.
        var marks=GetCraftState(before with {StateJson=state});
        var option=ticket==EpicChoiceCN.Ozma ? EpicChoiceCN.OzmaOption(output,true) : "";
        if (option==null) return null;
        marks[slot]=old with {Item=output,Emblems=null,Myth=option};
        state=WithCraftState(state,marks);
        var candidate=before with {StateJson=state};
        if (GetCraftState(candidate).GetValueOrDefault(slot)!=marks[slot] ||
            !GetInventory(candidate).Any(i=>i.Slot==slot && i.ItemId==output && i.Count==1) ||
            inventory.Where(i=>i.ItemId==ticket).Sum(i=>i.Count)-
                bag.Where(i=>i.ItemId==ticket).Sum(i=>i.Count)!=1) return null;
        return CommitCharacterState(before,state);
    }
}

public sealed partial class GameServer
{
    // CN100 CHOICE_TRANSFORMATION_ITEM. Two native windows write the same
    // nine bytes. Output is restricted to the resource for the actual ticket.
    private async Task ChooseDanjinEpicAsync(Stream stream,GameSession s,byte[] body)
    {
        const ushort op=1937;
        string reason="请在土罐商店开放时回到普通城镇，选择背包中的装备和变换器。";
        var before=s.Selected;
        CharRow? saved=null;
        EpicChoiceCN.Product? product=null;
        ushort slot=0;
        if (body.Length==9 && body[0]==0 && before!=null && StandardEquipmentTown(s))
        {
            slot=BitConverter.ToUInt16(body,1);
            ushort payment=BitConverter.ToUInt16(body,3);
            uint output=BitConverter.ToUInt32(body,5);
            var bag=CharStore.GetInventory(before);
            long ticket=bag.FirstOrDefault(i=>i.Slot==payment).ItemId;
            if (ticket is EpicChoiceCN.Siroco or EpicChoiceCN.Ozma && PortableEquipmentReady(s,ticket,payment))
            {
                product=EpicChoiceCN.Resolve(ticket,bag.FirstOrDefault(i=>i.Slot==slot).ItemId,output);
                reason="请检查原装备和目标是否属于这张变换器的范围，且与原件不同。";
                if (product!=null)
                    saved=_store.TransformDanjinEpic(before,slot,payment,ticket,output,out reason);
            }
        }
        // A successful envelope contains status (i32), list (u8), slot (u16)
        // and a reserved u32. The result window immediately reads the new row.
        var ack=new byte[12];
        ack[0]=1;
        if (saved==null || product==null)
        {
            BitConverter.GetBytes(19).CopyTo(ack,1);
            await SendAsync(stream,s,1,op,ack,"danjin-choice-rejected1937");
            if (before!=null) await ActivityFeedbackAsync(stream,s,reason+" 原装备和变换器已保留。");
            return;
        }
        ApplyTicketRow(s,saved);
        await SendCraftChangesAsync(stream,s,before!);
        BitConverter.GetBytes(slot).CopyTo(ack,6);
        await SendAsync(stream,s,1,op,ack,"danjin-choice1937");
        string suffix=product.RandomGroup>0 ? "，随机属性为最高档" : "";
        await ActivityFeedbackAsync(stream,s,$"土罐商店 · 已消耗 1 个变换器，{product.Name} ×1 已放入装备栏原位置{suffix}。");
    }
}
